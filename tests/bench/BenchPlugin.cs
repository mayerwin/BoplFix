using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace BoplBench
{
    /// <summary>Settings come from environment variables, set by run_bench.py.</summary>
    internal static class Env
    {
        public static readonly int Index = Int("BENCH_INDEX", 0);          // 0 = lobby owner
        public static readonly int Peers = Int("BENCH_PEERS", 2);
        public static readonly int Port = Int("BENCH_PORT", 47110);
        public static readonly int Seed = Int("BENCH_SEED", 1);
        public static readonly int Rounds = Int("BENCH_ROUNDS", 5);
        public static readonly int Fps = Int("BENCH_FPS", 60);
        public static readonly int LatencyMs = Int("BENCH_LATENCY", 15);
        public static readonly int JitterMs = Int("BENCH_JITTER", 0);
        public static readonly bool Fast = Int("BENCH_FAST", 0) == 1;       // one tick per frame, whatever the clock says
        public static readonly string Fault = Str("BENCH_FAULT", "");       // see Faults.cs
        public static readonly string OutDir = Str("BENCH_OUT", ".");
        public static readonly string Shots = Str("BENCH_SHOTS", "");       // "lobby,round,results"
        public static readonly int MaxTicksPerRound = Int("BENCH_MAXTICKS", 0);

        private static int Int(string n, int d) => int.TryParse(Environment.GetEnvironmentVariable(n), out int v) ? v : d;
        private static string Str(string n, string d) => Environment.GetEnvironmentVariable(n) ?? d;
        public static string NameOf(int i) { var n = Str("BENCH_NAMES", "").Split(','); return i < n.Length && n[i] != "" ? n[i] : "Peer" + i; }
        public static ulong SteamIdOf(int i) => 76561198000000001UL + (ulong)i;
        public const ulong LobbyId = 109775240000000001UL;
    }

    [BepInPlugin("bench.bopl", "BoplBench", "1.0.0")]
    public class BenchPlugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static Harmony H;

        private void Awake()
        {
            Log = Logger;
            H = new Harmony("bench.bopl");
            // One by one, so a failure names itself.
            foreach (Type t in typeof(BenchPlugin).Assembly.GetTypes())
            {
                if (t.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                try { H.CreateClassProcessor(t).Patch(); }
                catch (Exception e) { Log.LogError("BENCH PATCH FAILED " + t.Name + ": " + e); }
            }
            FakeSteam.PatchSimple(H);
            Log.LogInfo($"BENCH peer {Env.Index} of {Env.Peers}, fault '{Env.Fault}'");
        }
    }

    /// <summary>Stand-ins for everything the game asks of Steam. Steam itself is never touched.</summary>
    internal static class FakeSteam
    {
        internal static readonly Dictionary<string, string> LobbyData = new Dictionary<string, string>();

        internal static void PatchSimple(Harmony h)
        {
            void P(MethodBase m, string prefix)
            {
                if (m == null) { BenchPlugin.Log.LogError("BENCH: no target for " + prefix); return; }
                try { h.Patch(m, prefix: new HarmonyMethod(typeof(FakeSteam), prefix)); }
                catch (Exception e) { BenchPlugin.Log.LogError("BENCH: " + prefix + ": " + e.Message); }
            }
            Type client = typeof(SteamClient), lobby = typeof(Lobby), friend = typeof(Friend), conn = typeof(Connection);
            P(AccessTools.Method(client, "Init"), nameof(Init));
            P(AccessTools.Method(client, "Shutdown"), nameof(Skip));
            P(AccessTools.PropertyGetter(client, "SteamId"), nameof(MyId));
            P(AccessTools.PropertyGetter(client, "Name"), nameof(MyName));
            P(AccessTools.PropertyGetter(client, "IsLoggedOn"), nameof(True));
            P(AccessTools.PropertyGetter(typeof(SteamApps), "GameLanguage"), nameof(English));
            P(AccessTools.Method(typeof(SteamFriends), "GetMediumAvatarAsync"), nameof(NoAvatar));
            P(AccessTools.Method(typeof(AchievementHandler), "InitializeAchievements"), nameof(Skip));
            P(AccessTools.Method(typeof(AchievementHandler), "TryAwardAchievement"), nameof(Skip));
            P(AccessTools.Method(typeof(SteamManager), "createLobby"), nameof(CreateLobby));
            P(AccessTools.Method(typeof(SocketManager), "Receive"), nameof(Receive));
            P(AccessTools.Method(typeof(SocketManager), "Close"), nameof(True));

            P(AccessTools.PropertyGetter(lobby, "MemberCount"), nameof(MemberCount));
            P(AccessTools.PropertyGetter(lobby, "Members"), nameof(Members));
            P(AccessTools.PropertyGetter(lobby, "Owner"), nameof(Owner));
            P(AccessTools.Method(lobby, "IsOwnedBy"), nameof(IsOwnedBy));
            P(AccessTools.Method(lobby, "GetData"), nameof(GetData));
            P(AccessTools.Method(lobby, "SetData"), nameof(SetData));
            P(AccessTools.Method(lobby, "DeleteData"), nameof(True));
            P(AccessTools.Method(lobby, "GetMemberData"), nameof(Empty));
            foreach (string s in new[] { "SetMemberData", "Leave" }) P(AccessTools.Method(lobby, s), nameof(Skip));
            foreach (string s in new[] { "SetPublic", "SetPrivate", "SetInvisible", "SetFriendsOnly", "SetJoinable", "SendChatString", "Refresh" })
                P(AccessTools.Method(lobby, s), nameof(True));

            P(AccessTools.PropertyGetter(friend, "Name"), nameof(FriendName));
            P(AccessTools.PropertyGetter(friend, "Relationship"), nameof(Friendly));
            P(AccessTools.Method(friend, "IsIn"), nameof(True));

            P(AccessTools.Method(conn, "SendMessage", new[] { typeof(IntPtr), typeof(int), typeof(SendType) }), nameof(Send));
            P(AccessTools.Method(conn, "Close"), nameof(True));
            P(AccessTools.Method(conn, "DetailedStatus"), nameof(Status));
            P(AccessTools.Method(conn, "Flush"), nameof(ResultOk));
            P(AccessTools.PropertyGetter(conn, "ConnectionName"), nameof(Empty));

            // Saves of any kind stay out of the way (the bench copy also has its own company name, see README).
            foreach (string s in new[] { "SetInt", "SetFloat", "SetString", "DeleteKey", "DeleteAll", "Save" })
                P(AccessTools.Method(typeof(PlayerPrefs), s), nameof(Skip));
        }

        private static bool Skip() => false;
        private static bool True(ref bool __result) { __result = true; return false; }
        private static bool Empty(ref string __result) { __result = ""; return false; }
        private static bool English(ref string __result) { __result = "english"; return false; }
        private static bool ResultOk(ref Result __result) { __result = Result.OK; return false; }
        private static bool Status(ref string __result) { __result = "bench link, Ping: 1ms"; return false; }
        private static bool Friendly(ref Relationship __result) { __result = Relationship.Friend; return false; }

        private static bool Init()
        {
            AccessTools.Field(typeof(SteamClient), "initialized").SetValue(null, true);
            AccessTools.PropertySetter(typeof(SteamClient), "AppId").Invoke(null, new object[] { (AppId)1686940u });
            Net.Start();
            return false;
        }

        private static bool MyId(ref SteamId __result) { __result = Env.SteamIdOf(Env.Index); return false; }
        private static bool MyName(ref string __result) { __result = "Peer" + Env.Index; return false; }
        private static bool NoAvatar(ref Task<Image?> __result) { __result = Task.FromResult<Image?>(null); return false; }

        private static bool CreateLobby(SteamManager __instance)
        {
            __instance.currentLobby = new Lobby(Env.LobbyId);
            GameLobby.nrOfAbilities = 3;
            return false;
        }

        private static bool Receive(SocketManager __instance) { Net.Pump(__instance); return false; }

        private static bool Send(ref Connection __instance, IntPtr ptr, int size, SendType sendType, ref Result __result)
        {
            Net.Send((int)__instance.Id - 1, ptr, size);
            __result = Result.OK;
            return false;
        }

        private static bool MemberCount(ref int __result) { __result = Net.ConnectedCount + 1; return false; }
        private static bool Members(ref IEnumerable<Friend> __result)
        {
            var l = new List<Friend>();
            for (int i = 0; i < Env.Peers; i++) l.Add(new Friend(Env.SteamIdOf(i)));
            __result = l;
            return false;
        }
        private static bool Owner(ref Friend __result) { __result = new Friend(Env.SteamIdOf(0)); return false; }
        private static bool IsOwnedBy(SteamId k, ref bool __result) { __result = k.Value == Env.SteamIdOf(0); return false; }
        private static bool GetData(string key, ref string __result)
        {
            __result = LobbyData.TryGetValue(key, out string v) ? v : "";
            return false;
        }
        private static bool SetData(string key, string value, ref bool __result) { LobbyData[key] = value; __result = true; return false; }
        private static bool FriendName(ref Friend __instance, ref string __result)
        {
            __result = "Peer" + (long)(__instance.Id.Value - Env.SteamIdOf(0));
            return false;
        }
    }

    /// <summary>The two generic Steam calls can't be prefixed safely, so their call sites are swapped.</summary>
    [HarmonyPatch(typeof(SteamManager), "Awake")]
    internal static class Awake_Socket
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            foreach (var c in code)
            {
                if (c.opcode == OpCodes.Call && c.operand is MethodInfo m && m.Name == "CreateRelaySocket")
                {
                    var pop = new CodeInstruction(OpCodes.Pop);
                    c.MoveLabelsTo(pop);
                    yield return pop;
                    yield return new CodeInstruction(OpCodes.Newobj, AccessTools.Constructor(typeof(SteamSocket)));
                }
                else yield return c;
            }
        }

        private static void Postfix()
        {
            if (Driver.Instance != null) return;
            var go = new GameObject("BenchDriver");
            UnityEngine.Object.DontDestroyOnLoad(go);
            Driver.Instance = go.AddComponent<Driver>();
        }
    }

    [HarmonyPatch(typeof(Application), nameof(Application.targetFrameRate), MethodType.Setter)]
    internal static class FrameRate { private static void Prefix(ref int value) => value = Env.Fps; }

    [HarmonyPatch(typeof(Host), "SaveReplay")]
    internal static class NoReplay { private static void Prefix() => Host.recordReplay = false; }

    [HarmonyPatch(typeof(Host), "PrepareReplaySaving")]
    internal static class NoReplay2 { private static bool Prefix() { Host.recordReplay = false; return false; } }

    [HarmonyPatch(typeof(Screen), nameof(Screen.SetResolution), typeof(int), typeof(int), typeof(FullScreenMode))]
    internal static class NoResolution { private static bool Prefix() => false; }
}
