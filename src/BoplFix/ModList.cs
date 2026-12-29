using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using Mono.Cecil;

namespace BoplLanFix
{
    /// <summary>One mod file in BepInEx\plugins, switched on or off.</summary>
    internal sealed class ModFile
    {
        internal string Path;           // always as "X.dll", also while it is off
        internal string Name, Version;
        internal List<PluginInfo> Plugins;
        internal bool On;               // starts with the game next time
        internal bool WasOn;            // was on when the game started
        internal bool Loaded;           // runs now
        internal bool Locked;           // this mod itself
        internal string Problem;        // why it isn't running, or won't be

        internal bool Changed => On != WasOn;
    }

    /// <summary>
    /// The mods in the plugins folder. BepInEx loads every *.dll it finds there, so a mod is switched off by
    /// calling its file "X.dll.disabled", and on again by taking that away. Both count from the next start of the
    /// game: a running mod can't be taken out safely.
    /// </summary>
    internal static class ModList
    {
        private const string OffSuffix = ".disabled";
        private static HashSet<string> _onAtStart = new HashSet<string>();

        internal static List<ModFile> All { get; private set; } = new List<ModFile>();
        internal static bool RestartNeeded => All.Any(m => m.Changed);

        /// <summary>Before anything can be switched: what this session started with.</summary>
        internal static void RememberStart() => _onAtStart = new HashSet<string>(Files().Where(IsDll), StringComparer.OrdinalIgnoreCase);

        /// <summary>Where the file of a running mod is now: it may have been switched off since the start.</summary>
        internal static string FileOf(string dll) => File.Exists(dll) ? dll : dll + OffSuffix;

        private static bool IsDll(string f) => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<string> Files() => Directory.GetFiles(Paths.PluginPath, "*", SearchOption.AllDirectories);

        internal static void Read()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var mods = new List<ModFile>();
            try
            {
                foreach (string f in Files())
                {
                    bool on = IsDll(f);
                    if (!on && !f.EndsWith(".dll" + OffSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                    string dll = on ? f : f.Substring(0, f.Length - OffSuffix.Length);
                    if (!on && File.Exists(dll)) continue;      // a new copy was installed next to the one switched off
                    var plugins = PluginsIn(f);
                    if (plugins.Count == 0) continue;           // a library
                    var first = plugins[0].Metadata;
                    mods.Add(new ModFile
                    {
                        Path = dll,
                        Name = plugins.Count == 1 ? first.Name : first.Name + " +" + (plugins.Count - 1),
                        Version = first.Version.ToString(),
                        Plugins = plugins,
                        On = on,
                        WasOn = _onAtStart.Contains(dll),
                        Loaded = plugins.Any(p => Chainloader.PluginInfos.TryGetValue(p.Metadata.GUID, out var i) && SamePath(i.Location, dll)),
                        Locked = plugins.Any(p => p.Metadata.GUID == Plugin.Guid),
                    });
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Mods: " + e.Message); }
            All = mods.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
            FindProblems();
            Plugin.Log.LogDebug($"Mods: {All.Count} read in {clock.ElapsedMilliseconds} ms");
        }

        private static bool SamePath(string a, string b) =>
            !string.IsNullOrEmpty(a) && string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        /// <summary>Reads the names from the file, without loading any of its code.</summary>
        private static List<PluginInfo> PluginsIn(string file)
        {
            try
            {
                using (var a = AssemblyDefinition.ReadAssembly(file, TypeLoader.ReaderParameters))
                {
                    if (a.MainModule.AssemblyReferences.All(r => r.Name != "BepInEx")) return new List<PluginInfo>();
                    return a.MainModule.Types.Select(Chainloader.ToPluginInfo).Where(p => p != null).ToList();
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"Mods: {file}: {e.Message}");
                return new List<PluginInfo>();
            }
        }

        private static void FindProblems()
        {
            var next = new HashSet<string>(All.Where(m => m.On).SelectMany(m => m.Plugins).Select(p => p.Metadata.GUID));
            foreach (var m in All)
            {
                m.Problem = null;
                if (!m.On) continue;
                foreach (var d in m.Plugins.SelectMany(p => p.Dependencies))
                {
                    if ((d.Flags & BepInDependency.DependencyFlags.HardDependency) == 0 || next.Contains(d.DependencyGUID)) continue;
                    var other = All.FirstOrDefault(o => o.Plugins.Any(p => p.Metadata.GUID == d.DependencyGUID));
                    m.Problem = other != null ? $"needs {other.Name}, which is off" : $"needs {d.DependencyGUID}, which is not installed";
                    break;
                }
                if (m.Problem != null || m.Loaded || !m.WasOn) continue;
                var twin = All.FirstOrDefault(o => o != m && o.Loaded && o.Plugins.Any(p => m.Plugins.Any(q => q.Metadata.GUID == p.Metadata.GUID)));
                m.Problem = twin != null ? "there is another copy of it: " + Relative(twin.Path) : "did not start, BepInEx\\LogOutput.log says why";
            }
        }

        internal static string Relative(string path) =>
            path.StartsWith(Paths.PluginPath, StringComparison.OrdinalIgnoreCase) ? path.Substring(Paths.PluginPath.Length).TrimStart('\\', '/') : path;

        /// <returns>null, or what went wrong</returns>
        internal static string Toggle(ModFile m)
        {
            if (m.Locked) return null;
            string off = m.Path + OffSuffix;
            try
            {
                if (m.On)
                {
                    if (File.Exists(off)) File.Delete(off);     // an older copy of the same mod
                    File.Move(m.Path, off);
                }
                else File.Move(off, m.Path);
                m.On = !m.On;
                Plugin.Log.LogInfo($"Mods: {m.Name} {m.Version} is {(m.On ? "on" : "off")} from the next start.");
                FindProblems();
                return null;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Mods: could not switch {m.Name}: {e.Message}");
                return m.Name + (e is UnauthorizedAccessException ? ": Windows does not allow changes in the game folder" : ": its file is in use, or could not be renamed");
            }
        }
    }
}
