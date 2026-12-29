using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BoplFixedMath;
using HarmonyLib;
using Steamworks.Data;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace BoplBench
{
    /// <summary>Takes the game from its main menu into an online match and through the rounds, with bot input.</summary>
    internal class Driver : MonoBehaviour
    {
        internal static Driver Instance;
        internal static volatile bool LinkLost;
        internal static int Errors;
        internal static int Round;
        private static readonly System.Random PickRandom = new System.Random(Env.Seed * 977);
        private float _started;
        private bool _quitting;

        private void Awake()
        {
            _started = Time.realtimeSinceStartup;
            // Batch mode has no devices, and the menus assume a keyboard.
            if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>();
            if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
            Application.logMessageReceived += (msg, stack, type) =>
            {
                if (type != LogType.Exception && !(type == LogType.Error && msg.Contains("simulation"))) return;
                Errors++;
                if (Errors < 40) StateLog.Line("E " + Round + " " + Updater.SimulationTicks + " " + (msg + " @ " + stack).Replace('\n', ' ').Replace('\r', ' '));
            };
            StartCoroutine(Script());
        }

        private void Update()
        {
            AudioListener.volume = 0f;
            AudioListener.pause = true;
            if (Env.Fast) Time.captureDeltaTime = 1f / 60f;
            Application.runInBackground = true;
            if ((LinkLost || Round > Env.Rounds) && !_quitting) { _quitting = true; StartCoroutine(Quit()); }
        }

        private IEnumerator Quit()
        {
            StateLog.Line($"DONE rounds {Round - 1} errors {Errors} sent {Net.MessagesSent} msgs {Net.BytesSent} bytes seconds {Time.realtimeSinceStartup - _started:0.0}");
            StateLog.Close();
            for (int i = 0; i < 20; i++) yield return null;
            TerminateProcess(new IntPtr(-1), 0);
        }

        [System.Runtime.InteropServices.DllImport("kernel32")]
        private static extern bool TerminateProcess(IntPtr process, uint code);

        private static IEnumerator RealWait(float s)
        {
            float t = Time.realtimeSinceStartup + s;
            while (Time.realtimeSinceStartup < t) yield return null;
        }

        private IEnumerator Script()
        {
            while (SteamManager.instance == null || !Net.Ready || Settings.Get() == null) yield return null;
            yield return RealWait(2f);
            Shots.HideBench(BenchPlugin.H);
            var mgr = SteamManager.instance;
            for (int i = 0; i < Env.Peers; i++)
            {
                if (i == Env.Index) continue;
                var c = new SteamConnection { Connection = (uint)(i + 1), steamName = Env.NameOf(i), id = Env.SteamIdOf(i) };
                mgr.connectedPlayers.Add(c);
            }
            foreach (var c in mgr.connectedPlayers.ToArray()) c.OnConnected(default(ConnectionInfo));

            if (Env.Shots.Contains("menu")) yield return Shots.Take("menu");
            yield return Clicks.Do("menu");
            if (Env.Shots == "menu") { _quitting = true; StartCoroutine(Quit()); yield break; }   // nothing but the main menu
            if (Env.Shots.Contains("local"))
            {
                SceneManager.LoadScene("CharacterSelect");
                yield return RealWait(2f);
                yield return Shots.Take("local");
            }
            GameLobby.isOnlineGame = true;
            SceneManager.LoadScene("ChSelect_online");
            yield return RealWait(2f);
            SetStatics();
            yield return Shots.Take("lobby");
            CharacterSelectHandler_online.localPlayerInit = MakeInit(Env.Index);
            StartCoroutine(Watch());
            StartCoroutine(Shots.Match(() => Round));
            yield return Clicks.Do("lobby");
            if (Env.Index != 0) { StartCoroutine(GuestClicks()); yield break; }
            if (Clicks.Any) yield return RealWait(2f);

            for (int i = 0; i < mgr.connectedPlayers.Count; i++) Pick(mgr.connectedPlayers[i], i + 1);
            mgr.HostGame(CharacterSelectHandler_online.localPlayerInit);
            CharacterSelectHandler_online.ForceStartGame();

            while (true)
            {
                yield return null;
                var tri = WinnerTriangleCanvas.instance;
                if (Updater.SimulationTicks < 200 || !GameSessionHandler.GameIsPaused || tri == null || !tri.charStatsList.isActiveAndEnabled) continue;
                yield return Env.Fast ? null : RealWait(0.5f);
                yield return Clicks.Do("results");
                if (Clicks.Any) yield return RealWait(1.5f);
                yield return Shots.Take("results");
                var host = PlayerHandler.Get().GetPlayer(1);
                var icons = mgr.abilityIcons;
                for (int a = 0; a < host.Abilities.Count; a++)
                {
                    int k = RandomAbilityIndex();
                    host.Abilities[a] = icons.sprites[k].associatedGameObject;
                    host.AbilityIcons[a] = icons.sprites[k].sprite;
                }
                for (int i = 0; i < mgr.connectedPlayers.Count; i++) Pick(mgr.connectedPlayers[i], i + 1);
                int round = Round;
                AccessTools.Method(typeof(CharacterStatsList), "TryStartNextLevel_online").Invoke(tri.charStatsList, new object[] { true, 1 });
                while (Round == round) yield return null;
            }
        }

        /// <summary>A game that doesn't move for 4 seconds: write down what it waits for.</summary>
        private IEnumerator Watch()
        {
            for (long last = -1; ; last = Updater.SimulationTicks)
            {
                yield return RealWait(4f);
                if (GameSessionHandler.GameIsPaused || Updater.SimulationTicks != last) continue;
                var host = SteamManager.instance.networkClient;
                if (host == null || Round == 0) continue;     // still in the lobby
                var t = Traverse.Create(host);
                StateLog.Line($"H stuck at tick {last}: scene {SceneManager.GetActiveScene().name}, level {Host.level}, me {t.Field("localPlayerId").GetValue()}, initialized {t.Field("hasBeenInitialized").GetValue()}, synced {t.Field("allClientsSynced").GetValue()}, buffer {t.Field("InputBuffer").Property("Count").GetValue()}, sent {host.inputPacketsSent}");
                foreach (var c in t.Field("clients").GetValue<System.Collections.Generic.List<Client>>())
                    StateLog.Line($"H   player {c.PlayerId}: ack in {c.HasReceivedSyncAck} out {c.HasSentSyncAck}, inputs {c.InputPacketsReceived}, waiting {c.inputHistory.Count}");
                StateLog.Close();
            }
        }

        private IEnumerator GuestClicks()
        {
            for (int round = 0; Clicks.Any; )
            {
                yield return null;
                var tri = WinnerTriangleCanvas.instance;
                if (Round == round || Updater.SimulationTicks < 200 || !GameSessionHandler.GameIsPaused || tri == null || !tri.charStatsList.isActiveAndEnabled) continue;
                round = Round;
                yield return RealWait(0.5f);
                yield return Clicks.Do("results");
            }
        }

        /// <summary>BENCH_STATIC: "Type:Member=value;..." sets static fields or properties of the mods under test.</summary>
        private static void SetStatics()
        {
            foreach (string item in (Environment.GetEnvironmentVariable("BENCH_STATIC") ?? "").Split(';'))
            {
                if (item == "") continue;
                string[] kv = item.Split('='), tm = kv[0].Split(':');
                Type type = AccessTools.TypeByName(tm[0]);
                var prop = AccessTools.Property(type, tm[1]);
                var field = prop == null ? AccessTools.Field(type, tm[1]) : null;
                object v = Convert.ChangeType(kv[1], prop?.PropertyType ?? field.FieldType, CultureInfo.InvariantCulture);
                if (prop != null) prop.SetValue(null, v); else field.SetValue(null, v);
                BenchPlugin.Log.LogInfo("BENCH set " + item);
            }
        }

        private static int RandomAbilityIndex()
        {
            var s = SteamManager.instance.abilityIcons.sprites;
            string only = Environment.GetEnvironmentVariable("BENCH_ABILITIES");
            if (!string.IsNullOrEmpty(only))
            {
                string[] names = only.Split(',');
                int k = s.FindIndex(x => x.name == names[PickRandom.Next(names.Length)]);
                if (k > 0) return k;
            }
            for (int tries = 0; tries < 1000; tries++)
            {
                int i = PickRandom.Next(1, s.Count);
                if (s[i].associatedGameObject != null) return i;
            }
            return 1;
        }

        private static void Pick(SteamConnection c, int i)
        {
            c.lobby_color = i;
            c.lobby_team = (byte)i;
            c.lobby_ability1 = (byte)RandomAbilityIndex();
            c.lobby_ability2 = (byte)RandomAbilityIndex();
            c.lobby_ability3 = (byte)RandomAbilityIndex();
            c.lobby_isReady = true;
            c.ownsFullGame = true;
            c.lobby_usesKeyboardAndMouse = true;
        }

        private static PlayerInit MakeInit(int i) => new PlayerInit
        {
            team = i, color = i, usesKeyboardMouse = true,
            ability0 = RandomAbilityIndex(), ability1 = RandomAbilityIndex(), ability2 = RandomAbilityIndex(),
        };
    }

    /// <summary>
    /// BENCH_CLICKS="lobby:name of a UI object*times;results:...": the mouse goes there and clicks, as a player would ("_" stands for a space).
    /// Also "menu:over_name" (only point at it), "menu:key_downArrow*2" (press a key), "menu:shot" (take a picture), "menu:wait*2" (seconds).
    /// </summary>
    internal static class Clicks
    {
        private static readonly string Env = Environment.GetEnvironmentVariable("BENCH_CLICKS") ?? "";
        internal static bool Any => Env != "";

        internal static IEnumerator Do(string where)
        {
            // Once: a game that was started again by a click in this one only takes its pictures.
            string done = System.IO.Path.Combine(Environment.GetEnvironmentVariable("BENCH_OUT") ?? ".", "clicked");
            if (where == "menu" && Any)
            {
                if (System.IO.File.Exists(done)) yield break;
                System.IO.File.WriteAllText(done, "");
            }
            foreach (string item in Env.Split(';'))
            {
                if (!item.StartsWith(where + ":")) continue;
                string[] w = item.Substring(where.Length + 1).Replace('_', ' ').Split('*');
                for (int n = w.Length > 1 ? int.Parse(w[1]) : 1; n > 0; n--)
                {
                    if (w[0] == "shot") { yield return Shots.Take(where, 0.7f); continue; }
                    if (w[0] == "wait") { float t = Time.realtimeSinceStartup + 1f; while (Time.realtimeSinceStartup < t) yield return null; continue; }
                    if (w[0].StartsWith("key "))
                    {
                        var key = (Key)Enum.Parse(typeof(Key), w[0].Substring(4), true);
                        InputSystem.QueueStateEvent(Keyboard.current, new UnityEngine.InputSystem.LowLevel.KeyboardState(key));
                        yield return null; yield return null;
                        InputSystem.QueueStateEvent(Keyboard.current, new UnityEngine.InputSystem.LowLevel.KeyboardState());
                        yield return null; yield return null;
                        continue;
                    }
                    bool over = w[0].StartsWith("over ");
                    if (over) w[0] = w[0].Substring(5);
                    var go = GameObject.Find(w[0]);
                    if (go == null) { StateLog.Line("G no UI object " + w[0]); yield break; }
                    var corners = new Vector3[4];
                    ((RectTransform)go.transform).GetWorldCorners(corners);
                    Vector2 at = (corners[0] + corners[2]) / 2f;
                    var canvas = go.GetComponentInParent<Canvas>().rootCanvas;
                    if (canvas.renderMode == RenderMode.ScreenSpaceCamera) at = canvas.worldCamera.WorldToScreenPoint((corners[0] + corners[2]) / 2f);
                    StateLog.Line($"G {(over ? "over" : "click")} {w[0]} at {at} of {Screen.width}x{Screen.height}");
                    foreach (bool down in over ? new[] { false } : new[] { false, true, false })
                    {
                        var state = new UnityEngine.InputSystem.LowLevel.MouseState { position = at };
                        InputSystem.QueueStateEvent(Mouse.current, state.WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Left, down));
                        yield return null;
                        yield return null;
                    }
                }
            }
        }
    }

    [HarmonyPatch(typeof(Host), nameof(Host.Init))]
    internal static class RoundCounter
    {
        private static void Postfix(List<Client> clients)
        {
            if (clients == null || clients.Count == 0) return;
            Driver.Round++;
            StateLog.NewRound();
        }
    }

    [HarmonyPatch(typeof(SlimeController), "AddAdditionalAbility")]
    internal static class PickupLog
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(SlimeController __instance, AbilityMonoBehaviour ability) =>
            StateLog.Line($"G pickup round {Driver.Round} tick {Updater.SimulationTicks} player {__instance.playerNumber} {(ability == null ? "null" : ability.name + (ability.gameObject.activeSelf ? " LEFT ACTIVE" : ""))}");
    }

    /// <summary>BENCH_PICKUPS=any, or names: every 3 seconds a dropped ability appears on a player (the game's own come after 40 s, far away).</summary>
    [HarmonyPatch(typeof(Updater), nameof(Updater.TickSimulation))]
    internal static class QuickPickups
    {
        private static readonly string Only = Environment.GetEnvironmentVariable("BENCH_PICKUPS") ?? "";
        private static bool Prepare() => Only != "";
        private static DynamicAbilityPickup _prefab;

        private static void Prefix()
        {
            int tick = (int)Updater.SimulationTicks;
            if (tick < 180 || tick % 180 != 0 || GameSessionHandler.GameIsPaused) return;
            if (_prefab == null)
                _prefab = Resources.FindObjectsOfTypeAll<AbilitySpawner>().Select(x => x.pickupPrefab).FirstOrDefault(x => x != null)
                          ?? Resources.FindObjectsOfTypeAll<DynamicAbilityPickup>().FirstOrDefault(x => !x.gameObject.scene.IsValid());
            if (_prefab == null) { StateLog.Line("G no pickup prefab"); return; }
            foreach (var u in Updater.updatables.ToArray())
                if (u is SlimeController s && !s.IsDestroyed && s.gameObject.activeInHierarchy && s.playerNumber == 1 + tick / 180 % Env.Peers)
                {
                    var p = FixTransform.InstantiateFixed(_prefab, s.body.position);
                    p.InitPickup(null, null, Vec2.up);
                    for (int i = 0; i < 300; i++)   // the simulation's own random numbers: the same on every peer
                    {
                        p.SwapToRandomAbility();
                        var ability = (GameObject)AccessTools.Field(typeof(DynamicAbilityPickup), "abilityPrefab").GetValue(p);
                        if (Only == "any" || Only.Split(',').Contains(ability.name.Replace("(Clone)", ""))) break;
                    }
                    return;
                }
        }
    }

    [HarmonyPatch(typeof(GameSessionHandler), "Awake")]
    internal static class QuickSuddenDeath
    {
        private static void Postfix(GameSessionHandler __instance) => __instance.TimeBeforeSuddenDeath = (Fix)25L;
    }

    /// <summary>Keys held for random times, aim drifting: enough to jump around, use every ability and die.</summary>
    [HarmonyPatch(typeof(Host), nameof(Host.CurrentInputAsPacket))]
    internal static class Bot
    {
        private static readonly System.Random R = new System.Random(Env.Seed * 7919 + Env.Index);
        private static readonly int[] Held = new int[8];
        private static int _aim = 1;

        private static bool Hold(int k, double startChance, int min, int max)
        {
            if (Held[k] > 0) { Held[k]--; return true; }
            if (Held[k] < 0) { Held[k]++; return false; }
            if (R.NextDouble() < startChance) { Held[k] = R.Next(min, max); return true; }
            return false;
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ref InputPacket __result)
        {
            _aim = (_aim + R.Next(-6, 7) + 255) % 255;
            __result.joystickAngle = (byte)(_aim + 1);
            __result.a = Hold(0, 0.03, 10, 50);
            __result.d = !__result.a && Hold(1, 0.03, 10, 50);
            __result.w = Hold(2, 0.01, 5, 20);
            __result.s = Hold(3, 0.01, 5, 20);
            __result.jump = Hold(4, 0.03, 2, 20);
            __result.ab1 = Hold(5, 0.015, 3, 45);
            __result.ab2 = Hold(6, 0.015, 3, 45);
            __result.ab3 = Hold(7, 0.015, 3, 45);
        }
    }

    /// <summary>Writes a fingerprint of the whole simulation, independent of the code under test.</summary>
    [HarmonyPatch(typeof(Updater), nameof(Updater.TickSimulation))]
    internal static class StateLog
    {
        private static StreamWriter _w;
        private static int _lines;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static long _lastTick, _maxGap;
        private static double _simMs;
        private static int _simTicks;
        private static long _t0;
        internal static readonly int Every = int.TryParse(Environment.GetEnvironmentVariable("BENCH_EVERY"), out int e) ? e : 15;

        internal static void Line(string s)
        {
            lock (Clock)
            {
                if (_w == null) _w = new StreamWriter(Path.Combine(Env.OutDir, "state-" + Env.Index + ".log")) { NewLine = "\n" };
                _w.WriteLine(s);
                if (++_lines % 40 == 0) _w.Flush();   // a run that hangs still tells where
            }
        }

        internal static void Close() { lock (Clock) _w?.Flush(); }

        internal static void NewRound()
        {
            if (_simTicks > 0) Line($"T {Driver.Round - 1} ticks {_simTicks} simms {(_simMs / _simTicks).ToString("0.000", CultureInfo.InvariantCulture)} maxgap {_maxGap}");
            _simTicks = 0; _simMs = 0; _maxGap = 0; _lastTick = 0;
            Line($"N {Driver.Round} seed {SteamManager.startParameters.seed} level {GameSession.CurrentLevel()}");
        }

        [HarmonyPriority(Priority.First)]
        private static void Prefix() => _t0 = Clock.ElapsedTicks;

        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            if (!GameLobby.isOnlineGame || GameSession.inMenus && Driver.Round == 0) return;
            _simMs += (Clock.ElapsedTicks - _t0) * 1000.0 / Stopwatch.Frequency;
            _simTicks++;
            long now = Clock.ElapsedMilliseconds;
            if (_lastTick != 0 && _simTicks > 60 && now - _lastTick > _maxGap) _maxGap = now - _lastTick;
            _lastTick = now;
            DumpObjects();
            if (Updater.SimulationTicks % Every != 0) return;
            Write();
            _lastTick = Clock.ElapsedMilliseconds;
        }

        private const ulong Prime = 1099511628211UL;
        private static void Mix(ref ulong h, long v) { h = (h ^ (ulong)v) * Prime; h ^= h >> 29; }

        /// <summary>BENCH_DUMP=round:from:to (round 0 = all) writes every object of those ticks (lines starting with O), to find what differs first.</summary>
        private static readonly int[] Dump = Array.ConvertAll((Environment.GetEnvironmentVariable("BENCH_DUMP") ?? "0:0:0").Split(':'), int.Parse);

        private static void DumpObjects()
        {
            if (Dump[2] == 0 || Dump[0] != 0 && Driver.Round != Dump[0] || (int)Updater.SimulationTicks < Dump[1] || (int)Updater.SimulationTicks > Dump[2]) return;
            foreach (var u in Updater.updatables)
            {
                if (u == null || u.IsDestroyed) continue;
                var t = u.GetComponent<FixTransform>();
                Line($"O {Driver.Round} {Updater.SimulationTicks} {u.HierarchyNumber} {u.GetType().Name} {u.name.Replace(' ', '_')} {u.IsEnabled()} " + (t == null ? "" : $"{t.position.x.m_rawValue} {t.position.y.m_rawValue} {t.rotation.m_rawValue}"));
            }
            // Q round tick player radius groundedSpeed grounded velocityY cooldown timers: what rules and physics mods change
            foreach (var u in Updater.updatables)
                if (u is SlimeController c && !c.IsDestroyed && c.IsEnabled())
                {
                    var ph = c.GetComponent<PlayerPhysics>();
                    var timers = (Fix[])AccessTools.Field(typeof(SlimeController), "abilityCooldownTimers").GetValue(c);
                    Line($"Q {Driver.Round} {Updater.SimulationTicks} {c.playerNumber} {(float)ph.radius} {(float)ph.groundedSpeed} {ph.IsGrounded()} {(float)ph.GetPlayerBody().selfImposedVelocity.y} {(timers == null ? "" : string.Join(" ", Array.ConvertAll(timers, x => ((float)x).ToString("0.000"))))}");
                }
            foreach (var p in PlayerHandler.Get().PlayerList())
                Line($"O {Driver.Round} {Updater.SimulationTicks} player {p.Id} alive {p.IsAlive} n {p.playersAndClonesStillAlive} k {p.Kills} d {p.Deaths} w {p.GamesWon} scale {p.Scale.m_rawValue} pts {GameTime.PlayerTimeScale} paused {GameSessionHandler.GameIsPaused}");
        }

        private static void Write()
        {
            ulong objects = 14695981039346656037UL, players = objects, rng = objects;
            int n = 0;
            foreach (var u in Updater.updatables)
            {
                if (u == null || u.IsDestroyed) continue;
                n++;
                Mix(ref objects, u.HierarchyNumber);
                Mix(ref objects, u.IsEnabled() ? 1 : 0);
                var t = u.GetComponent<FixTransform>();
                if (t == null) continue;
                Mix(ref objects, t.position.x.m_rawValue);
                Mix(ref objects, t.position.y.m_rawValue);
                Mix(ref objects, t.rotation.m_rawValue);
            }
            var random = (Unity.Mathematics.Random)AccessTools.Field(typeof(Updater), "random").GetValue(null);
            Mix(ref rng, random.state);
            var sb = new StringBuilder();
            foreach (var p in PlayerHandler.Get().PlayerList())
            {
                Vec2 pos = p.Position;
                int bodies = 0;
                foreach (var u in Updater.updatables)
                    if (u is SlimeController s && !s.IsDestroyed && s.playerNumber == p.Id)
                    {
                        bodies++;
                        var col = s.GetActivePlayerCollision();
                        if (col == null) continue;
                        var b = col.GetComponent<PlayerBody>();
                        if (bodies == 1) pos = b.position;
                        foreach (Vec2 v in new[] { b.position, b.selfImposedVelocity, b.externalVelocity }) { Mix(ref players, v.x.m_rawValue); Mix(ref players, v.y.m_rawValue); }
                    }
                foreach (int v in new[] { p.Id, p.Kills, p.Deaths, p.GamesWon, p.playersAndClonesStillAlive, bodies }) Mix(ref players, v);
                sb.Append(string.Format(CultureInfo.InvariantCulture, " {0}:{1},{2},{3},{4},{5:0.00},{6:0.00}",
                    p.Id, p.Kills, p.Deaths, p.GamesWon, p.playersAndClonesStillAlive, (float)pos.x, (float)pos.y));
            }
            // On the results screen the world stands still and the game feeds each player their own local input
            // instead of the exchanged one, so velocities differ there on every PC, mods or not. Compare scores only.
            if (GameSessionHandler.GameIsPaused)
            {
                objects = players = 0;
                foreach (var p in PlayerHandler.Get().PlayerList())
                    foreach (int v in new[] { p.Id, p.Kills, p.Deaths, p.GamesWon }) Mix(ref players, v);
            }
            Line($"S {Driver.Round} {Updater.SimulationTicks} {objects:x16} {players:x16} {rng:x16} {n}{sb}");
        }
    }
}
