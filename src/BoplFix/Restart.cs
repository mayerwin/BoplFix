using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

namespace BoplLanFix
{
    /// <summary>
    /// Ends the game and starts it again. The new one is started by the old one as it quits, so that it inherits what Steam
    /// gave the game (Steam keeps counting it as the same running game), and it waits for the old one to be gone before it
    /// goes near Steam.
    /// </summary>
    internal static class Restart
    {
        private const string WaitFor = "BOPLFIX_WAIT_FOR";
        private static bool _asked;

        internal static void Now()
        {
            if (_asked) return;
            _asked = true;
            Application.quitting += StartAgain;
            Application.Quit();
        }

        private static void StartAgain()
        {
            try
            {
                var me = Process.GetCurrentProcess();
                var start = new ProcessStartInfo(me.MainModule.FileName)
                {
                    UseShellExecute = false,
                    WorkingDirectory = BepInEx.Paths.GameRootPath,
                    Arguments = string.Join(" ", Environment.GetCommandLineArgs().Skip(1).Select(a => a.Contains(" ") ? "\"" + a + "\"" : a)),
                };
                // The mod loader marks its process, and stays out of one that carries the mark.
                foreach (string key in start.EnvironmentVariables.Keys.Cast<string>().Where(k => k.StartsWith("DOORSTOP", StringComparison.OrdinalIgnoreCase)).ToArray())
                    start.EnvironmentVariables.Remove(key);
                start.EnvironmentVariables[WaitFor] = me.Id.ToString();
                Process.Start(start);
            }
            catch (Exception e) { Plugin.Log.LogError("Could not start the game again: " + e); }
        }

        /// <summary>First thing in a game started this way.</summary>
        internal static void WaitForTheOldOne()
        {
            string id = Environment.GetEnvironmentVariable(WaitFor);
            if (string.IsNullOrEmpty(id)) return;
            Environment.SetEnvironmentVariable(WaitFor, null);
            try { Process.GetProcessById(int.Parse(id)).WaitForExit(10000); }
            catch (ArgumentException) { }     // already gone
            catch (Exception e) { Plugin.Log.LogDebug("Restart: " + e.Message); }
        }
    }
}
