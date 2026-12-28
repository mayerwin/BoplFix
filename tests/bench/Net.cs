using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using Steamworks;
using Steamworks.Data;

namespace BoplBench
{
    /// <summary>TCP on localhost between every pair of peers, with an adjustable delay. Order is kept.</summary>
    internal static class Net
    {
        private struct Msg { public byte[] Data; public long Due; public int From; }

        private static readonly NetworkStream[] Streams = new NetworkStream[16];
        private static readonly ConcurrentQueue<Msg>[] Inbox = new ConcurrentQueue<Msg>[16];
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static bool _started;
        internal static int ConnectedCount;
        internal static long BytesSent, MessagesSent;
        internal static bool Ready => ConnectedCount >= Env.Peers - 1;

        internal static void Start()
        {
            if (_started) return;
            _started = true;
            for (int i = 0; i < Inbox.Length; i++) Inbox[i] = new ConcurrentQueue<Msg>();
            var listener = new TcpListener(IPAddress.Loopback, Env.Port + Env.Index);
            listener.Start();
            Run(() =>
            {
                for (int i = Env.Index + 1; i < Env.Peers; i++)
                {
                    var c = listener.AcceptTcpClient();
                    var s = c.GetStream();
                    Attach(s.ReadByte(), c, s);
                }
            });
            for (int i = 0; i < Env.Index; i++)
            {
                int peer = i;
                Run(() =>
                {
                    while (true)
                    {
                        try
                        {
                            var c = new TcpClient();
                            c.Connect(IPAddress.Loopback, Env.Port + peer);
                            var s = c.GetStream();
                            s.WriteByte((byte)Env.Index);
                            Attach(peer, c, s);
                            return;
                        }
                        catch (SocketException) { Thread.Sleep(200); }
                    }
                });
            }
        }

        private static void Run(ThreadStart f) => new Thread(f) { IsBackground = true }.Start();

        private static void Attach(int peer, TcpClient c, NetworkStream s)
        {
            c.NoDelay = true;
            Streams[peer] = s;
            Interlocked.Increment(ref ConnectedCount);
            Run(() =>
            {
                var rnd = new System.Random(Env.Seed * 31 + peer);
                var head = new byte[4];
                long last = 0;
                try
                {
                    while (true)
                    {
                        Fill(s, head, 4);
                        var data = new byte[BitConverter.ToInt32(head, 0)];
                        Fill(s, data, data.Length);
                        long due = Clock.ElapsedMilliseconds + Env.LatencyMs + (Env.JitterMs > 0 ? rnd.Next(Env.JitterMs) : 0);
                        if (due < last) due = last;
                        last = due;
                        Inbox[peer].Enqueue(new Msg { Data = data, Due = due, From = peer });
                    }
                }
                catch (IOException) { BenchPlugin.Log.LogInfo("BENCH link to " + peer + " closed"); Driver.LinkLost = true; }
            });
        }

        private static void Fill(Stream s, byte[] b, int n)
        {
            int got = 0;
            while (got < n)
            {
                int r = s.Read(b, got, n - got);
                if (r <= 0) throw new IOException("closed");
                got += r;
            }
        }

        internal static void Send(int peer, IntPtr ptr, int size)
        {
            var s = peer >= 0 && peer < Streams.Length ? Streams[peer] : null;
            if (s == null) return;
            var b = new byte[size + 4];
            BitConverter.GetBytes(size).CopyTo(b, 0);
            Marshal.Copy(ptr, b, 4, size);
            // The game itself sends from worker threads (its artificial input delay).
            try { lock (s) s.Write(b, 0, b.Length); } catch (IOException) { }
            Interlocked.Add(ref BytesSent, size);
            Interlocked.Increment(ref MessagesSent);
        }

        internal static void Pump(SocketManager socket)
        {
            long now = Clock.ElapsedMilliseconds;
            for (int p = 0; p < Env.Peers; p++)
            {
                while (Inbox[p].TryPeek(out Msg m) && m.Due <= now && Inbox[p].TryDequeue(out m))
                {
                    NetIdentity id = (SteamId)Env.SteamIdOf(p);
                    var h = GCHandle.Alloc(m.Data, GCHandleType.Pinned);
                    try { socket.OnMessage((uint)(p + 1), id, h.AddrOfPinnedObject(), m.Data.Length, 0, 0, 0); }
                    catch (Exception e) { BenchPlugin.Log.LogError("BENCH OnMessage threw: " + e); Driver.Errors++; }
                    finally { h.Free(); }
                }
            }
        }
    }
}
