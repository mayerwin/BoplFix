using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Emit;
using HarmonyLib;
using Steamworks.Data;
using UnityEngine;

namespace BoplLanFix
{
    /// <summary>
    /// Keeps the players of an online match in the same match.
    ///
    /// The game only sends button presses; every PC works out the rest by itself. When one PC works it out
    /// differently once (a badly written mod, two builds of the same mod), nothing ever brings them back
    /// together: slimes stand elsewhere, people die on one screen only, and the scores part ways.
    ///
    /// So, with the lobby's owner ("host") as the reference:
    ///  1. Four times a second the host sends a fingerprint of the match (24 bytes). Each PC compares it with its
    ///     own fingerprint of the same tick. If they match, that is all there is: nothing is changed or delayed.
    ///  2. If they don't, that PC asks for the full picture, which the host then sends along for a few seconds.
    ///  3. It is put in place at exactly the tick it was taken, so the two are really the same again, down to the
    ///     last digit. The host is a little ahead, so the PC holds its simulation until the picture is in, the way
    ///     the game itself holds it when a player's button presses are late. That is milliseconds, a few times.
    ///
    /// Only players with BoplFix take part, and the host must have it.
    /// </summary>
    internal static class DesyncGuard
    {
        private const int Every = 15;              // ticks between two checks (60 ticks a second)
        private const float MaxHold = 0.35f;       // seconds; then play on, and try at the next check
        private const float SendFor = 3f;          // seconds the host keeps sending pictures after a request
        private const int GoodInARow = 4;          // matches before a PC trusts itself again
        private const int Remembered = 64;         // checks (16 seconds)

        internal static bool Enabled = true;

        private static uint _round;                // the round's random seed, which every PC knows
        private static readonly Dictionary<int, byte[]> Mine = new Dictionary<int, byte[]>();
        private static readonly Dictionary<int, ulong> HostHash = new Dictionary<int, ulong>();
        private static readonly Dictionary<int, byte[]> HostPicture = new Dictionary<int, byte[]>();
        private static readonly MemoryStream Buffer = new MemoryStream(4096);
        private static readonly BinaryWriter Writer = new BinaryWriter(Buffer);

        // Host: until when each player gets full pictures
        private static readonly Dictionary<ulong, float> SendPicturesUntil = new Dictionary<ulong, float>();

        // Other players
        private static bool _correcting;
        private static int _good, _heldInVain, _holdingAt = -1, _skip;
        private static float _holdingSince, _askedAt = -10f;
        private static bool _failed;

        // For the F8 overlay
        internal static int Checks, Corrections;
        private static float _lastCorrection = -100f;

        internal static string Status()
        {
            if (!Enabled || Checks == 0) return null;
            if (_correcting || Time.unscaledTime - _lastCorrection < 3f) return $"sync: correcting ({Corrections} so far)";
            return Corrections == 0 ? "sync: OK" : $"sync: OK, corrected {Corrections} times";
        }

        private static bool Active => Enabled && !_failed && GameLobby.isOnlineGame && !GameLobby.isPlayingAReplay && SteamManager.instance != null;

        // ---------------------------------------------------------------- hooks

        /// <summary>A round begins: the tick count is back at 0.</summary>
        internal static void OnNewRound()
        {
            _round = SteamManager.startParameters.seed;
            Mine.Clear(); HostHash.Clear(); HostPicture.Clear();
            _holdingAt = -1; _skip = 0;
        }

        /// <summary>After each tick of the simulation.</summary>
        internal static void OnTick()
        {
            int tick = Updater.SimulationTicks;
            if (tick % Every != 0 || tick == 0 || !Active) return;
            try
            {
                if (SteamManager.LocalPlayerIsLobbyOwner) Publish(tick);
                else Check(tick);
            }
            catch (Exception e)
            {
                // Never let this feature break a game that would have gone on without it.
                _failed = true;
                _holdingAt = -1;
                Plugin.Log.LogError("Desync correction switched off until the game restarts: " + e);
            }
        }

        private static byte[] Picture()
        {
            Buffer.SetLength(0);
            GameSnapshot.Write(Writer);
            Writer.Flush();
            return Buffer.ToArray();
        }

        private static ulong Hash(byte[] b)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < b.Length; i++) h = (h ^ b[i]) * 1099511628211UL;
            return h;
        }

        // ---------------------------------------------------------------- the host

        private static void Publish(int tick)
        {
            byte[] picture = null;
            MemoryStream hash = null, full = null;
            foreach (var c in SteamManager.instance.connectedPlayers)
            {
                if (c == null || !c.Connected || !PeerLink.Understands(c.id)) continue;
                if (picture == null) { picture = Picture(); Checks++; }
                if (SendPicturesUntil.TryGetValue(c.id, out float until) && Time.unscaledTime < until)
                {
                    if (full == null)
                    {
                        var w = PeerLink.Begin(PeerLink.Kind.Snapshot, out full);
                        w.Write(_round); w.Write(tick); w.Write(picture);
                    }
                    PeerLink.Send(c, full, SendType.Reliable | SendType.NoNagle);
                }
                else
                {
                    if (hash == null)
                    {
                        var w = PeerLink.Begin(PeerLink.Kind.Hash, out hash);
                        w.Write(_round); w.Write(tick); w.Write(Hash(picture));
                    }
                    PeerLink.Send(c, hash, SendType.Unreliable);
                }
            }
        }

        // ---------------------------------------------------------------- everybody else

        internal static void Receive(PeerLink.Kind kind, ulong sender, BinaryReader r)
        {
            if (!Enabled || _failed) return;
            uint round = r.ReadUInt32();
            if (kind == PeerLink.Kind.NeedSnapshots)
            {
                if (SteamManager.LocalPlayerIsLobbyOwner) SendPicturesUntil[sender] = Time.unscaledTime + SendFor;
                return;
            }
            if (SteamManager.LocalPlayerIsLobbyOwner || !SteamManager.instance.currentLobby.IsOwnedBy(sender)) return;

            // A round older or newer than ours: we load each level a moment before or after the host.
            if (round != _round) return;
            int tick = r.ReadInt32();
            Mine.TryGetValue(tick, out byte[] mine);
            if (kind == PeerLink.Kind.Hash)
            {
                ulong hash = r.ReadUInt64();
                HostHash[tick] = hash;
                if (mine == null) return;
                Judge(tick, Hash(mine) == hash);
            }
            else
            {
                byte[] picture = r.ReadBytes((int)(r.BaseStream.Length - r.BaseStream.Position));
                HostPicture[tick] = picture;
                if (mine == null || tick == Updater.SimulationTicks) return;   // Check() or the hold takes it from here
                bool same = Same(mine, picture);
                Judge(tick, same);
                if (!same) ApplyLateScores(mine, picture);
            }
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static void Check(int tick)
        {
            byte[] mine = Picture();
            Mine[tick] = mine;
            Mine.Remove(tick - Remembered * Every);
            HostHash.Remove(tick - Remembered * Every);
            HostPicture.Remove(tick - Remembered * Every);

            if (HostPicture.TryGetValue(tick, out byte[] picture)) Settle(tick, mine, picture);
            else if (HostHash.TryGetValue(tick, out ulong hash)) Judge(tick, Hash(mine) == hash);
            else if (_correcting)
            {
                // After many holds that brought nothing, hold more rarely: playing on beats stuttering.
                if (_skip > 0) { _skip--; return; }
                _holdingAt = tick;
                _holdingSince = Time.unscaledTime;
            }
        }

        private static void Judge(int tick, bool same)
        {
            Checks++;
            if (same)
            {
                if (_correcting && ++_good >= GoodInARow)
                {
                    _correcting = false;
                    _heldInVain = 0;
                    Plugin.Log.LogInfo($"In sync with the host again (tick {tick}).");
                }
                return;
            }
            if (!_correcting) Plugin.Log.LogWarning($"This PC no longer agrees with the host (round {_round}, tick {tick}). Correcting.");
            _correcting = true;
            _good = 0;
            Ask();
        }

        private static void Ask()
        {
            if (Time.unscaledTime - _askedAt < 1f) return;
            foreach (var c in SteamManager.instance.connectedPlayers)
            {
                if (c == null || !c.Connected || !SteamManager.instance.currentLobby.IsOwnedBy(c.id)) continue;
                var w = PeerLink.Begin(PeerLink.Kind.NeedSnapshots, out var message);
                w.Write(_round);
                PeerLink.Send(c, message, SendType.Reliable | SendType.NoNagle);
                _askedAt = Time.unscaledTime;
            }
        }

        /// <summary>We are at the very tick the host's picture was taken.</summary>
        private static void Settle(int tick, byte[] mine, byte[] picture)
        {
            bool same = Same(mine, picture);
            Judge(tick, same);
            if (same) return;
            GameSnapshot.Apply(picture);
            Corrections++;
            _lastCorrection = Time.unscaledTime;
            _heldInVain = 0;
            Mine[tick] = Picture();
            if (Plugin.VerboseLogging) Plugin.Log.LogInfo($"[Sync] tick {tick}: corrected{(Same(Mine[tick], picture) ? "" : ", except " + GameSnapshot.Differences(Mine[tick], picture))}. Was: {GameSnapshot.Differences(mine, picture)}");
        }

        /// <summary>The picture came too late to be put in place, but if nobody scored since, the scores still hold.</summary>
        private static void ApplyLateScores(byte[] mine, byte[] picture)
        {
            int scores = 2 + mine[1] * 15;   // what GameSnapshot.Write starts with
            byte[] now = Picture();
            for (int i = 1; i < scores; i++) if (i >= now.Length || now[i] != mine[i]) return;
            for (int i = 1; i < scores; i++)
                if (mine[i] != picture[i]) { GameSnapshot.ApplyScores(picture); Corrections++; return; }
        }

        /// <summary>
        /// Stands in for "how many ticks of button presses are ready" in Host.Update. Answering 0 makes the game
        /// wait a frame in its own way: it keeps receiving, and re-sending our button presses, meanwhile.
        /// </summary>
        internal static int ReadyInputs(Queue<InputPacketQuad> inputs)
        {
            if (_holdingAt < 0) return inputs.Count;
            int tick = _holdingAt;
            try
            {
                if (!Active || tick != Updater.SimulationTicks) { _holdingAt = -1; return inputs.Count; }
                if (HostPicture.TryGetValue(tick, out byte[] picture)) { _holdingAt = -1; Settle(tick, Mine[tick], picture); }
                else if (HostHash.ContainsKey(tick)) { _holdingAt = -1; Ask(); }   // the host isn't sending pictures (yet)
                else if (Time.unscaledTime - _holdingSince > MaxHold)
                {
                    _holdingAt = -1;
                    _heldInVain++;
                    _skip = Math.Min(_heldInVain * 2, 20);
                    Ask();
                }
                else return 0;
            }
            catch (Exception e)
            {
                _failed = true;
                _holdingAt = -1;
                Plugin.Log.LogError("Desync correction switched off until the game restarts: " + e);
            }
            return inputs.Count;
        }
    }

    [HarmonyPatch(typeof(Updater), nameof(Updater.ReInit))]
    internal static class Updater_ReInit_Patch { private static void Postfix() => DesyncGuard.OnNewRound(); }

    [HarmonyPatch(typeof(Updater), nameof(Updater.TickSimulation))]
    internal static class Updater_TickSimulation_Patch
    {
        [HarmonyPriority(Priority.Last)]   // after whatever other mods do to this tick
        private static void Postfix() => DesyncGuard.OnTick();
    }

    [HarmonyPatch(typeof(Host), "Update")]
    internal static class Host_Update_Patch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var count = AccessTools.PropertyGetter(typeof(Queue<InputPacketQuad>), "Count");
            int found = 0;
            foreach (var c in code)
            {
                if (c.Calls(count))
                {
                    found++;
                    c.opcode = OpCodes.Call;
                    c.operand = AccessTools.Method(typeof(DesyncGuard), nameof(DesyncGuard.ReadyInputs));
                }
                yield return c;
            }
            if (found != 1) throw new InvalidOperationException($"expected one InputBuffer.Count in Host.Update, found {found}");
        }
    }
}
