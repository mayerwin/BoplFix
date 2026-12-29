using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using BepInEx.Bootstrap;
using HarmonyLib;
using Steamworks;
using Steamworks.Data;

namespace BoplLanFix
{
    /// <summary>
    /// Messages between two copies of BoplFix, sent over the game's own Steam connections.
    ///
    /// The game tells its messages apart by their size alone (2 to 119 bytes) and ignores a size it doesn't
    /// know, so a player without this mod never notices the one message they may get (the greeting, padded to
    /// stay clear of those sizes). Everything else only goes to players whose greeting came in.
    ///
    /// The greeting lists the installed mods. That is how we can warn that two players don't have the same
    /// ones, which is what makes online games fall apart: every PC simulates the whole match.
    /// </summary>
    internal static class PeerLink
    {
        private const byte Protocol = 1;
        private const int GreetingMin = 200, GreetingMax = 1900;   // the game copies what it gets into 2048 bytes
        private static readonly byte[] Magic = { (byte)'B', (byte)'F', (byte)'X' };

        internal enum Kind : byte { Greeting = 1, Hash = 2, Snapshot = 3, NeedSnapshots = 4 }

        private struct Mod { public string Id, Name, Version; public uint Hash; }

        private class Peer { public byte Protocol; public List<Mod> Mods; }

        private static readonly Dictionary<ulong, Peer> Peers = new Dictionary<ulong, Peer>();
        private static readonly HashSet<SteamConnection> Greeted = new HashSet<SteamConnection>();
        private static List<Mod> _myMods;
        private static int _knownConnections = -1;

        /// <summary>One line per player whose mods differ from ours, for the lobby. Empty when all is well.</summary>
        internal static string[] Differences = Array.Empty<string>();

        internal static bool Understands(ulong steamId) => Peers.TryGetValue(steamId, out var p) && p.Protocol == Protocol;

        // ---------------------------------------------------------------- sending

        internal static BinaryWriter Begin(Kind kind, out MemoryStream stream)
        {
            stream = new MemoryStream(256);
            var w = new BinaryWriter(stream);
            w.Write(Magic);
            w.Write((byte)kind);
            return w;
        }

        internal static void Send(SteamConnection to, MemoryStream message, SendType how) =>
            to.Connection.SendMessage(message.ToArray(), how);

        /// <summary>Greets each player once, as soon as we are connected to them.</summary>
        internal static void Tick()
        {
            var mgr = SteamManager.instance;
            if (mgr == null || mgr.connectedPlayers == null) return;
            var connected = mgr.connectedPlayers;

            bool changed = connected.Count != _knownConnections;
            _knownConnections = connected.Count;
            for (int i = 0; i < connected.Count; i++)
            {
                var c = connected[i];
                if (c == null || !c.Connected || !Greeted.Add(c)) continue;
                Send(c, Greeting(), SendType.Reliable);
                changed = true;
            }
            if (!changed) return;
            Greeted.RemoveWhere(c => !connected.Contains(c));
            UpdateDifferences();
        }

        private static MemoryStream Greeting()
        {
            var w = Begin(Kind.Greeting, out var stream);
            w.Write(Protocol);
            var mods = MyMods();
            long countAt = stream.Position;
            w.Write((byte)0);
            byte count = 0;
            foreach (var m in mods)
            {
                long before = stream.Position;
                w.Write(Cut(m.Id, 60)); w.Write(Cut(m.Name, 40)); w.Write(Cut(m.Version, 20)); w.Write(m.Hash);
                if (stream.Position > GreetingMax) { stream.SetLength(before); break; }
                count++;
            }
            stream.Position = countAt;
            w.Write(count);
            if (stream.Length < GreetingMin) stream.SetLength(GreetingMin);
            return stream;
        }

        private static string Cut(string s, int max) => s == null ? "" : s.Length <= max ? s : s.Substring(0, max);

        // ---------------------------------------------------------------- receiving

        /// <returns>true if the message was one of ours</returns>
        internal static unsafe bool Receive(ulong sender, IntPtr data, int size)
        {
            if (size < 5) return false;
            byte* p = (byte*)data;
            if (p[0] != Magic[0] || p[1] != Magic[1] || p[2] != Magic[2]) return false;
            var kind = (Kind)p[3];
            if (kind < Kind.Greeting || kind > Kind.NeedSnapshots) return false;

            var bytes = new byte[size - 4];
            Marshal.Copy(data + 4, bytes, 0, bytes.Length);
            try
            {
                using (var r = new BinaryReader(new MemoryStream(bytes)))
                {
                    if (kind == Kind.Greeting) ReadGreeting(sender, r);
                    else if (Understands(sender)) DesyncGuard.Receive(kind, sender, r);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning($"Unreadable {kind} message: {e.Message}"); }
            return true;
        }

        private static void ReadGreeting(ulong sender, BinaryReader r)
        {
            var peer = new Peer { Protocol = r.ReadByte(), Mods = new List<Mod>() };
            for (int n = r.ReadByte(); n > 0; n--)
                peer.Mods.Add(new Mod { Id = r.ReadString(), Name = r.ReadString(), Version = r.ReadString(), Hash = r.ReadUInt32() });
            if (Peers.Count > 64) Peers.Clear();
            Peers[sender] = peer;
            UpdateDifferences();
        }

        // ---------------------------------------------------------------- who has which mods

        private static List<Mod> MyMods()
        {
            if (_myMods != null) return _myMods;
            _myMods = new List<Mod>();
            foreach (var info in Chainloader.PluginInfos.Values)
            {
                uint hash = 0;
                try
                {
                    using (var md5 = MD5.Create())
                    using (var f = File.OpenRead(ModList.FileOf(info.Location)))
                        hash = BitConverter.ToUInt32(md5.ComputeHash(f), 0);
                }
                catch { }
                _myMods.Add(new Mod { Id = info.Metadata.GUID, Name = info.Metadata.Name, Version = info.Metadata.Version.ToString(), Hash = hash });
            }
            _myMods.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            return _myMods;
        }

        private static void UpdateDifferences()
        {
            var lines = new List<string>();
            var mgr = SteamManager.instance;
            if (mgr != null && mgr.connectedPlayers != null)
                foreach (var c in mgr.connectedPlayers)
                    if (c != null && Peers.TryGetValue(c.id, out var peer))
                    {
                        string d = Compare(MyMods(), peer.Mods);
                        if (d != "") lines.Add($"Not the same mods as {c.steamName}: {d}");
                    }
            var now = lines.ToArray();
            foreach (string l in now.Except(Differences)) Plugin.Log.LogWarning(l + ". The game may drift apart.");
            Differences = now;
        }

        private static string Compare(List<Mod> mine, List<Mod> theirs)
        {
            var d = new List<string>();
            foreach (var m in mine)
            {
                // Two versions of this mod get along: their messages carry a protocol number.
                if (m.Id == Plugin.Guid) continue;
                int i = theirs.FindIndex(t => t.Id == m.Id);
                if (i < 0) d.Add($"{m.Name} (only you)");
                else if (theirs[i].Hash != m.Hash)
                    d.Add(theirs[i].Version != m.Version ? $"{m.Name} (yours {m.Version}, theirs {theirs[i].Version})" : $"{m.Name} (different build)");
            }
            foreach (var t in theirs)
                if (t.Id != Plugin.Guid && !mine.Exists(m => m.Id == t.Id)) d.Add($"{t.Name} (only them)");
            return string.Join(", ", d);
        }
    }

    [HarmonyPatch(typeof(SteamSocket), nameof(SteamSocket.OnMessage))]
    internal static class SteamSocket_OnMessage_Patch
    {
        private static bool Prefix(NetIdentity identity, IntPtr data, int size)
        {
            try { return !PeerLink.Receive(identity.SteamId, data, size); }
            catch (Exception e) { Plugin.Log.LogError("PeerLink: " + e); return true; }
        }
    }
}
