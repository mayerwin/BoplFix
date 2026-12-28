using System;
using System.Collections.Generic;
using System.IO;
using BoplFixedMath;
using HarmonyLib;
using UnityEngine;

namespace BoplLanFix
{
    /// <summary>
    /// Writes down what matters of a match at one moment (scores, who is alive, where everybody is and how they
    /// move, cooldowns, platforms, the random number generator), and puts another PC's version of it in place.
    ///
    /// Two PCs in sync write exactly the same bytes at the same moment: the numbers are the game's own
    /// fixed-point values, untouched. So comparing bytes is all it takes to know whether they agree.
    /// </summary>
    internal static class GameSnapshot
    {
        private const byte InProgress = 1, Paused = 2;

        // ---------------------------------------------------------------- access to the game's private parts

        private static readonly AccessTools.FieldRef<GameSessionHandler> Session =
            AccessTools.StaticFieldRefAccess<GameSessionHandler>(AccessTools.Field(typeof(GameSessionHandler), "selfRef"));
        private static readonly AccessTools.FieldRef<GameSessionHandler, bool> GameInProgress = AccessTools.FieldRefAccess<GameSessionHandler, bool>("gameInProgress");
        private static readonly AccessTools.FieldRef<GameSessionHandler, bool> GameOver = AccessTools.FieldRefAccess<GameSessionHandler, bool>("gameOver");
        private static readonly AccessTools.FieldRef<GameSessionHandler, RoutineQueue> PlayerRoutine = AccessTools.FieldRefAccess<GameSessionHandler, RoutineQueue>("playerInitRoutine");
        private static readonly AccessTools.FieldRef<GameSessionHandler, StickyRoundedRectangle[]> Grounds = AccessTools.FieldRefAccess<GameSessionHandler, StickyRoundedRectangle[]>("grounds");
        private static readonly AccessTools.FieldRef<GameSessionHandler, SlimeController[]> Slimes = AccessTools.FieldRefAccess<GameSessionHandler, SlimeController[]>("slimeControllers");
        private static readonly Action<GameSessionHandler> PrepareWinnerTriangle =
            AccessTools.MethodDelegate<Action<GameSessionHandler>>(AccessTools.Method(typeof(GameSessionHandler), "prepareWinnerTriangle"));

        private static readonly AccessTools.FieldRef<Unity.Mathematics.Random> Rng =
            AccessTools.StaticFieldRefAccess<Unity.Mathematics.Random>(AccessTools.Field(typeof(Updater), "random"));
        private static readonly AccessTools.FieldRef<List<MonoUpdatable>> ToBeAdded =
            AccessTools.StaticFieldRefAccess<List<MonoUpdatable>>(AccessTools.Field(typeof(Updater), "toBeAddedUpdatables"));

        private static readonly Action<Player, int> SetGamesWon =
            AccessTools.MethodDelegate<Action<Player, int>>(AccessTools.PropertySetter(typeof(Player), "GamesWon"));

        private static readonly AccessTools.FieldRef<SlimeController, Fix[]> Timers = AccessTools.FieldRefAccess<SlimeController, Fix[]>("abilityCooldownTimers");
        private static readonly AccessTools.FieldRef<SlimeController, Vec2> RagdollSpeed = AccessTools.FieldRefAccess<SlimeController, Vec2>("ragDollSpeed");
        private static readonly AccessTools.FieldRef<SlimeController, Fix> RagdollFor = AccessTools.FieldRefAccess<SlimeController, Fix>("ragdollDuration");
        private static readonly AccessTools.FieldRef<SlimeController, Fix> RagdollSince = AccessTools.FieldRefAccess<SlimeController, Fix>("timeInRagdoll");
        private static readonly AccessTools.FieldRef<SlimeController, FlippingTransform> Flip = AccessTools.FieldRefAccess<SlimeController, FlippingTransform>("flipTrans");
        private static readonly Action<SlimeController, Sprite> EnterFall =
            AccessTools.MethodDelegate<Action<SlimeController, Sprite>>(AccessTools.Method(typeof(SlimeController), "EnterFall"));
        private static readonly Action<SlimeController, StickyRoundedRectangle> Land =
            AccessTools.MethodDelegate<Action<SlimeController, StickyRoundedRectangle>>(AccessTools.Method(typeof(SlimeController), "attachToGround", new[] { typeof(StickyRoundedRectangle) }));
        private static readonly Action<SlimeController, int, bool> EnterAbility =
            AccessTools.MethodDelegate<Action<SlimeController, int, bool>>(AccessTools.Method(typeof(SlimeController), "EnterAbility"));

        private static readonly Action<PlayerPhysics, Fix> SetLocalPlatformPos =
            AccessTools.MethodDelegate<Action<PlayerPhysics, Fix>>(AccessTools.PropertySetter(typeof(PlayerPhysics), "LocalPlatformPos"));

        // ---------------------------------------------------------------- what is written

        private class PlayerData
        {
            public int Id, Kills, Deaths, Won, Alive;
            public bool WonThisRound, RecentWinner;
            public Fix Scale;
            public List<BodyData> Bodies = new List<BodyData>();
        }

        /// <summary>A slime (a player has several after using Revival). In = the ability it is inside of, or -1.</summary>
        private struct BodyData
        {
            public bool Spawned, FacingRight, HasBody, HasPhysics, Grounded;
            public sbyte In;
            public byte Mood;
            public Fix[] Timers;
            public Vec2 Position, Self, External, RagdollSpeed;
            public Fix Rotation, Radius, GroundSpeed, GroundPos, RagdollFor, RagdollSince;
            public int Ground;
        }

        private struct PlatformData
        {
            public int Id;
            public bool HasHome;
            public Vec2 Position, Velocity, Home;
            public Fix Rotation, Spin, HomeRotation;
        }

        private class Data
        {
            public byte Phase;
            public uint Rng;
            public List<PlayerData> Players = new List<PlayerData>();
            public List<PlatformData> Platforms = new List<PlatformData>();
        }

        private static byte MoodOf(SlimeController s)
        {
            switch (s.getCurrentState())
            {
                case SlimeController.State.ragdoll: return 1;
                case SlimeController.State.biting: return 2;
                case SlimeController.State.nothing: return 3;
                default: return 0;   // running, landing, turning...: only the animation
            }
        }

        private static void Write(BinaryWriter w, Vec2 v) { w.Write(v.x.m_rawValue); w.Write(v.y.m_rawValue); }
        private static void Write(BinaryWriter w, Fix f) => w.Write(f.m_rawValue);
        private static Vec2 ReadVec2(BinaryReader r) => new Vec2(ReadFix(r), ReadFix(r));
        private static Fix ReadFix(BinaryReader r) => Fix.FromRaw(r.ReadInt64());

        private static readonly List<SlimeController> SlimeList = new List<SlimeController>();
        private static readonly List<StickyRoundedRectangle> PlatformList = new List<StickyRoundedRectangle>();

        /// <summary>In the order the game simulates them, which is the same on every PC.</summary>
        private static void Collect()
        {
            SlimeList.Clear();
            PlatformList.Clear();
            var all = Updater.updatables;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] is SlimeController s) { if (s != null && !s.IsDestroyed) SlimeList.Add(s); }
                else if (all[i] is StickyRoundedRectangle g && g != null && !g.IsDestroyed) PlatformList.Add(g);
            }
        }

        private static int InAbility(SlimeController s)
        {
            if (s.gameObject.activeInHierarchy) return -1;
            for (int i = 0; i < s.abilities.Count; i++)
            {
                var a = s.abilities[i];
                if (a != null && !a.IsDestroyed && a.gameObject.activeInHierarchy && a.GetPlayerCollision() != null) return i;
            }
            return -1;
        }

        /// <summary>Platforms of the level count from 0; those made by an ability go by the game's own number.</summary>
        private static int PlatformId(StickyRoundedRectangle g)
        {
            if (g == null) return -1;
            var grounds = Session() != null ? Grounds(Session()) : null;
            int i = grounds == null ? -1 : Array.IndexOf(grounds, g);
            return i >= 0 ? i : g.HierarchyNumber;
        }

        /// <summary>
        /// While the results are shown the world stands still, and the game moves your own player by what you
        /// press rather than by what was exchanged. Nothing but the scores is comparable then.
        /// </summary>
        internal static void Write(BinaryWriter w)
        {
            var session = Session();
            bool paused = GameSessionHandler.GameIsPaused;
            w.Write((byte)((session != null && GameInProgress(session) ? InProgress : 0) | (paused ? Paused : 0)));

            var players = PlayerHandler.Get().PlayerList();
            w.Write((byte)players.Count);
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                w.Write((byte)p.Id);
                w.Write(p.Kills);
                w.Write(p.Deaths);
                w.Write(p.GamesWon);
                w.Write(p.WonThisRound);
                w.Write(p.IsMostRecentWinner);
            }
            if (paused) return;

            Collect();
            w.Write(Rng().state);
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                w.Write((byte)p.playersAndClonesStillAlive);
                Write(w, p.Scale);
                long countAt = w.BaseStream.Position;
                w.Write((byte)0);
                byte n = 0;
                for (int k = 0; k < SlimeList.Count && n < 32; k++)
                {
                    if (SlimeList[k].playerNumber != p.Id) continue;
                    WriteBody(w, SlimeList[k]);
                    n++;
                }
                long end = w.BaseStream.Position;
                w.BaseStream.Position = countAt;
                w.Write(n);
                w.BaseStream.Position = end;
            }

            w.Write((byte)Math.Min(PlatformList.Count, 60));
            for (int i = 0; i < PlatformList.Count && i < 60; i++)
            {
                var g = PlatformList[i];
                var body = g.GetComponent<BoplBody>();
                var home = g.GetComponent<AnimateVelocity>();
                var t = g.GetComponent<FixTransform>();
                bool physical = body != null && body.HasBeenInitialized;
                w.Write(PlatformId(g));
                Write(w, t.position);
                Write(w, t.rotation);
                Write(w, physical ? body.velocity : Vec2.zero);
                Write(w, physical ? body.angularVelocity : Fix.Zero);
                w.Write(home != null);
                if (home == null) continue;
                Write(w, home.HomePosition);
                Write(w, home.homeRotation);
            }
        }

        private static void WriteBody(BinaryWriter w, SlimeController s)
        {
            byte mood = MoodOf(s);
            w.Write(s.HasSpawned);
            w.Write(Flip(s).facingRight());
            w.Write((sbyte)InAbility(s));
            w.Write(mood);
            var timers = Timers(s);
            for (int i = 0; i < 3; i++) Write(w, timers != null && i < timers.Length ? timers[i] : Fix.Zero);
            if (mood == 1) { Write(w, RagdollSpeed(s)); Write(w, RagdollFor(s)); Write(w, RagdollSince(s)); }

            var col = s.GetActivePlayerCollision();
            var body = col != null ? col.GetComponent<PlayerBody>() : null;
            w.Write(body != null);
            if (body == null) return;
            Write(w, body.position);
            Write(w, body.rotation);
            Write(w, body.selfImposedVelocity);
            Write(w, body.externalVelocity);
            var phys = col.GetComponent<PlayerPhysics>();
            w.Write(phys != null);
            if (phys == null) return;
            Write(w, phys.radius);
            w.Write(phys.IsGrounded());
            if (!phys.IsGrounded()) return;
            w.Write(PlatformId(phys.getAttachedGround()));
            Write(w, phys.LocalPlatformPos);
            Write(w, phys.groundedSpeed);
        }

        private static Data Read(BinaryReader r)
        {
            var d = new Data { Phase = r.ReadByte() };
            for (int n = r.ReadByte(); n > 0; n--)
                d.Players.Add(new PlayerData
                {
                    Id = r.ReadByte(), Kills = r.ReadInt32(), Deaths = r.ReadInt32(), Won = r.ReadInt32(),
                    WonThisRound = r.ReadBoolean(), RecentWinner = r.ReadBoolean(),
                });
            if ((d.Phase & Paused) != 0) return d;

            d.Rng = r.ReadUInt32();
            foreach (var p in d.Players)
            {
                p.Alive = r.ReadByte();
                p.Scale = ReadFix(r);
                for (int n = r.ReadByte(); n > 0; n--) p.Bodies.Add(ReadBody(r));
            }
            for (int n = r.ReadByte(); n > 0; n--)
            {
                var g = new PlatformData { Id = r.ReadInt32(), Position = ReadVec2(r), Rotation = ReadFix(r), Velocity = ReadVec2(r), Spin = ReadFix(r), HasHome = r.ReadBoolean() };
                if (g.HasHome) { g.Home = ReadVec2(r); g.HomeRotation = ReadFix(r); }
                d.Platforms.Add(g);
            }
            return d;
        }

        private static BodyData ReadBody(BinaryReader r)
        {
            var b = new BodyData { Spawned = r.ReadBoolean(), FacingRight = r.ReadBoolean(), In = r.ReadSByte(), Mood = r.ReadByte(), Timers = new[] { ReadFix(r), ReadFix(r), ReadFix(r) } };
            if (b.Mood == 1) { b.RagdollSpeed = ReadVec2(r); b.RagdollFor = ReadFix(r); b.RagdollSince = ReadFix(r); }
            b.HasBody = r.ReadBoolean();
            if (!b.HasBody) return b;
            b.Position = ReadVec2(r); b.Rotation = ReadFix(r); b.Self = ReadVec2(r); b.External = ReadVec2(r);
            b.HasPhysics = r.ReadBoolean();
            if (!b.HasPhysics) return b;
            b.Radius = ReadFix(r);
            b.Grounded = r.ReadBoolean();
            if (b.Grounded) { b.Ground = r.ReadInt32(); b.GroundPos = ReadFix(r); b.GroundSpeed = ReadFix(r); }
            return b;
        }

        /// <summary>In words, for the log.</summary>
        internal static string Differences(byte[] mine, byte[] host)
        {
            Data a = Read(new BinaryReader(new MemoryStream(mine))), b = Read(new BinaryReader(new MemoryStream(host)));
            var d = new List<string>();
            void Add(bool differs, string what) { if (differs) d.Add(what); }
            Add(a.Phase != b.Phase, $"phase {a.Phase}/{b.Phase}");
            Add(a.Rng != b.Rng, "random numbers");
            for (int i = 0; i < a.Players.Count && i < b.Players.Count; i++)
            {
                PlayerData p = a.Players[i], q = b.Players[i];
                string who = "player " + p.Id + " ";
                Add(p.Kills != q.Kills || p.Deaths != q.Deaths || p.Won != q.Won, $"{who}score {p.Kills},{p.Deaths},{p.Won}/{q.Kills},{q.Deaths},{q.Won}");
                Add(p.WonThisRound != q.WonThisRound || p.RecentWinner != q.RecentWinner, who + "winner");
                Add(p.Alive != q.Alive, $"{who}alive {p.Alive}/{q.Alive}");
                Add(p.Scale != q.Scale, who + "size");
                Add(p.Bodies.Count != q.Bodies.Count, $"{who}bodies {p.Bodies.Count}/{q.Bodies.Count}");
                for (int k = 0; k < p.Bodies.Count && k < q.Bodies.Count; k++)
                {
                    BodyData x = p.Bodies[k], y = q.Bodies[k];
                    Add(x.Spawned != y.Spawned, who + "spawned");
                    Add(x.In != y.In, $"{who}ability in use {x.In}/{y.In}");
                    Add(x.Mood != y.Mood, $"{who}state {x.Mood}/{y.Mood}");
                    Add(x.FacingRight != y.FacingRight, who + "facing");
                    Add(x.Timers[0] != y.Timers[0] || x.Timers[1] != y.Timers[1] || x.Timers[2] != y.Timers[2], who + "cooldowns");
                    Add(x.Position != y.Position, $"{who}position {(float)Vec2.Magnitude(x.Position - y.Position):0.00} apart");
                    Add(x.Self != y.Self || x.External != y.External || x.GroundSpeed != y.GroundSpeed, who + "speed");
                    Add(x.Rotation != y.Rotation, who + "rotation");
                    Add(x.Radius != y.Radius, who + "radius");
                    Add(x.Grounded != y.Grounded || x.Ground != y.Ground || x.GroundPos != y.GroundPos, who + "ground");
                }
            }
            Add(a.Platforms.Count != b.Platforms.Count, $"platforms {a.Platforms.Count}/{b.Platforms.Count}");
            for (int i = 0; i < a.Platforms.Count && i < b.Platforms.Count; i++)
                if (!a.Platforms[i].Equals(b.Platforms[i])) { d.Add("platform positions"); break; }
            return string.Join(", ", d);
        }

        // ---------------------------------------------------------------- putting it in place

        /// <summary>Only the scores, for a snapshot of a moment that has passed.</summary>
        internal static void ApplyScores(byte[] snapshot) => ApplyScores(Read(new BinaryReader(new MemoryStream(snapshot))));

        private static void ApplyScores(Data host)
        {
            foreach (var h in host.Players)
            {
                var p = PlayerHandler.Get().GetPlayer(h.Id);
                if (p == null) continue;
                p.Kills = h.Kills;
                p.Deaths = h.Deaths;
                if (p.GamesWon != h.Won) SetGamesWon(p, h.Won);
                p.WonThisRound = h.WonThisRound;
                p.IsMostRecentWinner = h.RecentWinner;
            }
        }

        /// <summary>Makes this PC agree with the host. Both must be at the same tick.</summary>
        internal static void Apply(byte[] snapshot)
        {
            var host = Read(new BinaryReader(new MemoryStream(snapshot)));
            var session = Session();
            bool comparable = session != null && (host.Phase & Paused) == 0 && !GameSessionHandler.GameIsPaused;
            if (comparable)
            {
                Collect();
                bool hostPlays = (host.Phase & InProgress) != 0;
                if (hostPlays && !GameInProgress(session) && GameOver(session)) ResumeRound(session);

                ApplyPlatforms(host);
                foreach (var h in host.Players)
                {
                    var p = PlayerHandler.Get().GetPlayer(h.Id);
                    if (p == null) continue;
                    p.Scale = h.Scale;
                    ApplyLife(session, p, h);
                    int n = 0;
                    foreach (var s in SlimeList)
                    {
                        if (s.playerNumber != h.Id || s.IsDestroyed) continue;
                        if (n >= h.Bodies.Count) break;
                        ApplyBody(p, s, h.Bodies[n++]);
                    }
                }

                if (!hostPlays && GameInProgress(session) && PlayerHandler.Get().TeamsLeft() > 1) GameSessionHandler.EndGameImmediately();
            }
            ApplyScores(host);
            if (comparable) Rng().state = host.Rng;   // last: some of the above draws random numbers
        }

        /// <summary>The round ended here, but not for the host.</summary>
        private static void ResumeRound(GameSessionHandler session)
        {
            GameInProgress(session) = true;
            GameOver(session) = false;
            PlayerRoutine(session) = new RoutineQueue();   // forget the results screen that was on its way
            PrepareWinnerTriangle(session);
            foreach (var p in PlayerHandler.Get().PlayerList()) p.WonThisRound = false;
        }

        private static void ApplyPlatforms(Data host)
        {
            foreach (var h in host.Platforms)
            {
                var g = PlatformList.Find(x => PlatformId(x) == h.Id);
                if (g == null) continue;
                var t = g.GetComponent<FixTransform>();
                t.position = h.Position;
                if (t.rotation != h.Rotation) t.rotation = h.Rotation;
                var body = g.GetComponent<BoplBody>();
                if (body != null && body.HasBeenInitialized) { body.velocity = h.Velocity; body.angularVelocity = h.Spin; }
                var home = g.GetComponent<AnimateVelocity>();
                if (home == null || !h.HasHome) continue;
                HomePosition(home) = h.Home;
                home.homeRotation = h.HomeRotation;
            }
        }

        private static readonly AccessTools.FieldRef<AnimateVelocity, Vec2> HomePosition = AccessTools.FieldRefAccess<AnimateVelocity, Vec2>("homePosition");

        private static void ApplyLife(GameSessionHandler session, Player p, PlayerData h)
        {
            if (h.Alive == 0 && p.playersAndClonesStillAlive > 0)
            {
                p.RespawnPositions.Clear();   // the host has already been through any second life
                p.ExtraLife = ReviveStatus.NoRevive;
                foreach (var s in SlimeList.ToArray())
                {
                    if (s.playerNumber != p.Id || s.IsDestroyed) continue;
                    var col = s.GetActivePlayerCollision();
                    if (col != null && col.killPlayer(p.Id, spawnEffect: true, ignoreInvulnerability: true, CauseOfDeath.Other)) continue;
                    Updater.DestroyFix(s.gameObject);
                }
                p.playersAndClonesStillAlive = 0;
                p.stillAliveThisRound = false;
            }
            else if (h.Alive > 0 && p.playersAndClonesStillAlive == 0 && h.Bodies.Count > 0 && GameInProgress(session))
            {
                Respawn(session, p, h.Bodies[0].Position);
                p.playersAndClonesStillAlive = 1;
                p.stillAliveThisRound = true;
                p.CauseOfDeath = CauseOfDeath.NotDeadYet;
            }
            else if (h.Alive > 0 && SlimeList.FindAll(s => s.playerNumber == p.Id && !s.IsDestroyed).Count == h.Bodies.Count)
                p.playersAndClonesStillAlive = h.Alive;
        }

        /// <summary>Someone died here, but not for the host. Brings them back the way the game starts a round.</summary>
        private static void Respawn(GameSessionHandler session, Player p, Vec2 at)
        {
            var s = FixTransform.InstantiateFixed(session.PlayerPrefab, at);
            s.playerNumber = p.Id;
            s.transform.SetParent(session.playerSpawnsRoot.transform);
            s.GetPlayerSprite().sprite = null;
            s.GetPlayerSprite().material = p.Color;

            var abilities = new List<AbilityMonoBehaviour>();
            p.CurrentAbilities = new List<GameObject>();
            for (int i = 0; i < p.Abilities.Count && i < 3; i++)
            {
                var prefab = p.Abilities[i];
                if (prefab.GetComponent<RandomAbility>() != null && i < p.AbilityIcons.Count)
                {
                    int drawn = s.abilityIcons.IndexOf(p.AbilityIcons[i]);   // the one drawn at the start of the round
                    if (drawn >= 0) prefab = s.abilityIcons.sprites[drawn].associatedGameObject;
                }
                var go = FixTransform.InstantiateFixed(prefab, Vec2.zero);
                go.SetActive(false);
                p.CurrentAbilities.Add(go);
                abilities.Add(go.GetComponent<AbilityMonoBehaviour>());
            }
            s.abilities = abilities;

            var indicators = new AbilityReadyIndicator[3];
            for (int i = 0; i < 3; i++)
            {
                indicators[i] = UnityEngine.Object.Instantiate(session.AbilityReadyIndicators[i], session.playerSpawnsRoot.transform).GetComponent<AbilityReadyIndicator>();
                indicators[i].Init();
                indicators[i].SetColor(session.teamColors.teamColors[p.Team].fill);
                indicators[i].GetComponent<FollowTransform>().Leader = s.transform;
                indicators[i].gameObject.SetActive(false);
                if (i < p.AbilityIcons.Count) indicators[i].SetSprite(p.AbilityIcons[i]);
            }
            s.AbilityReadyIndicators = indicators;

            int index = PlayerHandler.Get().PlayerList().IndexOf(p);
            var slimes = Slimes(session);
            if (slimes != null && index >= 0 && index < slimes.Length) slimes[index] = s;
        }

        private static void ApplyBody(Player p, SlimeController s, BodyData h)
        {
            byte mood = MoodOf(s);
            if (h.Mood >= 2 || mood >= 2) return;   // eating somebody, or between two lives: the game places them itself
            if (h.Spawned && !s.HasSpawned) s.Spawn();
            else if (!h.Spawned) return;

            // Out of an ability the host's player isn't in (or no longer), into the one it is in
            int inside = InAbility(s);
            if (inside >= 0 && inside != h.In)
            {
                s.abilities[inside].ExitAbility(new AbilityExitInfo
                {
                    position = h.Position, selfImposedVelocity = h.Self, externalVelocity = h.External, isFacingRight = h.FacingRight,
                });
                inside = InAbility(s);
            }
            if (inside < 0 && h.In >= 0 && h.In < s.abilities.Count && s.gameObject.activeInHierarchy
                && s.abilities[h.In] != null && !s.abilities[h.In].IsDestroyed && !s.abilities[h.In].IsInstant())
            {
                s.body.position = h.Position;
                EnterAbility(s, h.In, false);
                inside = InAbility(s);
            }

            var col = s.GetActivePlayerCollision();
            var body = col != null ? col.GetComponent<PlayerBody>() : null;
            if (body != null && h.HasBody)
            {
                var phys = col.GetComponent<PlayerPhysics>();
                if (inside < 0) ApplyMood(s, mood, h);
                if (phys != null && h.HasPhysics)
                {
                    var collider = col.GetComponent<IPhysicsCollider>();
                    if (inside < 0 && collider != null && body.fixtrans.Scale != p.Scale) { collider.Scale = p.Scale; phys.UpdateScale(); }
                    if (inside == h.In) phys.radius = h.Radius;

                    var ground = h.Grounded ? PlatformList.Find(g => PlatformId(g) == h.Ground) : null;
                    if (ground != null)
                    {
                        if (!phys.IsGrounded() || phys.getAttachedGround() != ground)
                        {
                            phys.AttachToGround(ground, h.Position);
                            if (inside < 0) Land(s, ground);
                        }
                        SetLocalPlatformPos(phys, h.GroundPos);
                        phys.groundedSpeed = h.GroundSpeed;
                    }
                    else if (!h.Grounded && phys.IsGrounded()) phys.UnGround(true, false);
                }
                body.position = h.Position;
                if (body.rotation != h.Rotation) body.rotation = h.Rotation;
                body.selfImposedVelocity = h.Self;
                body.externalVelocity = h.External;
                p.Position = h.Position;
            }

            if (Flip(s).facingRight() != h.FacingRight) Flip(s).alignTransform(h.FacingRight);
            var timers = Timers(s);
            for (int i = 0; timers != null && i < timers.Length && i < 3; i++) timers[i] = h.Timers[i];
        }

        private static void ApplyMood(SlimeController s, byte mood, BodyData h)
        {
            if (h.Mood == 1)
            {
                if (mood != 1) s.ApplyRagDoll(h.RagdollFor, h.RagdollSpeed, true);
                RagdollSpeed(s) = h.RagdollSpeed;
                RagdollFor(s) = h.RagdollFor;
                RagdollSince(s) = h.RagdollSince;
            }
            else if (mood == 1) EnterFall(s, s.GetPlayerSprite().sprite);
        }
    }
}
