using System;
using BoplFixedMath;
using HarmonyLib;

namespace BoplBench
{
    /// <summary>
    /// What a badly written mod does: changes the game on one PC only. Peers other than the lobby owner
    /// misbehave as named in BENCH_FAULT (comma separated).
    /// </summary>
    [HarmonyPatch(typeof(Updater), nameof(Updater.TickSimulation))]
    internal static class Faults
    {
        private static readonly string[] On = Env.Fault.Split(',');
        private static bool Has(string f) => Array.IndexOf(On, f) >= 0;

        private static SlimeController Slime(int id)
        {
            foreach (var u in Updater.updatables)
                if (u is SlimeController s && !s.IsDestroyed && s.playerNumber == id && s.HasSpawned) return s;
            return null;
        }

        [HarmonyPriority(Priority.First)]
        private static void Postfix()
        {
            if (Env.Fault == "" || Env.Index == 0 || !GameLobby.isOnlineGame || Driver.Round == 0) return;
            int t = Updater.SimulationTicks;
            var players = PlayerHandler.Get().PlayerList();

            // Once per round
            if (Has("move") && t == 331)
                foreach (var p in players)
                {
                    var s = Slime(p.Id);
                    if (s == null || !s.gameObject.activeInHierarchy) continue;
                    if (s.playerPhysics.IsGrounded()) s.playerPhysics.UnGround(true, false);
                    s.body.position += new Vec2((Fix)4L, (Fix)3L);
                }
            if (Has("score") && t == 283) { players[0].Kills += 2; AccessTools.PropertySetter(typeof(Player), "GamesWon").Invoke(players[1], new object[] { players[1].GamesWon + 1 }); }
            if (Has("rng") && t == 247) Updater.RandomInt(0, 10);
            if (Has("kill") && t == 353) Slime(1)?.GetActivePlayerCollision()?.killPlayer(2, true, true, CauseOfDeath.Other);
            if (Has("platform") && t == 317)
            {
                var g = (StickyRoundedRectangle[])AccessTools.Field(typeof(GameSessionHandler), "grounds").GetValue(AccessTools.Field(typeof(GameSessionHandler), "selfRef").GetValue(null));
                if (g.Length > 0 && g[0] != null && !g[0].IsDestroyed) g[0].GetComponent<BoplBody>().position += new Vec2((Fix)5L, (Fix)0L);
            }

            // All the time
            if (Has("drift") && t > 240 && t % 40 == 0)
            {
                var s = Slime(players[0].Id);
                if (s != null && s.gameObject.activeInHierarchy && !s.playerPhysics.IsGrounded()) s.body.position += new Vec2((Fix)1L, (Fix)0L);
            }
            if (Has("speed")) foreach (var p in players) { var s = Slime(p.Id); if (s != null) s.playerPhysics.Speed = (Fix)26L; }
        }
    }
}
