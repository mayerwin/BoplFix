using System;
using System.Collections;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace BoplBench
{
    /// <summary>Pictures of what the game would show, taken in batch mode (no window ever opens).</summary>
    internal static class Shots
    {
        private static int _n;

        internal static IEnumerator Take(string where, float wait = 3f)
        {
            if (Array.IndexOf(Env.Shots.Split(','), where) < 0) yield break;
            float t = Time.realtimeSinceStartup + wait;
            while (Time.realtimeSinceStartup < t) yield return null;
            string name = where + "-" + Env.Index + "-" + _n++;
            if (Environment.GetEnvironmentVariable("BENCH_UI") == "1") File.WriteAllText(Path.Combine(Env.OutDir, name + ".log"), Tree());
            Snap(name);
        }

        /// <summary>"match": during the rounds, at the ticks in BENCH_TICKS ("120,300").</summary>
        internal static IEnumerator Match(Func<int> round)
        {
            if (Env.Index != 0 || Array.IndexOf(Env.Shots.Split(','), "match") < 0) yield break;
            int[] at = Array.ConvertAll((Environment.GetEnvironmentVariable("BENCH_TICKS") ?? "120,300").Split(','), int.Parse);
            for (long last = 0; ; )
            {
                yield return null;
                long now = Updater.SimulationTicks;
                foreach (int t in at) if (last < t && now >= t) Snap($"match-{round()}-{t}");
                last = now;
            }
        }

        /// <summary>For pictures of the mods as players have them: no trace of this bench in BoplFix's list, and in a room the number of peers.</summary>
        internal static void HideBench(Harmony h)
        {
            if (Env.Shots == "") return;
            var read = AccessTools.Method("BoplLanFix.ModList:Read");
            if (read != null) h.Patch(read, postfix: new HarmonyMethod(typeof(Shots), nameof(NotInList)));
            var count = AccessTools.Method("BoplLanFix.RoomManager:MemberCount");
            if (count != null) h.Patch(count, prefix: new HarmonyMethod(typeof(Shots), nameof(PeersInRoom)));
            if (read == null) return;
            read.Invoke(null, null);
            AccessTools.Method("BoplLanFix.ModsCorner:Refresh")?.Invoke(null, null);
        }

        private static void NotInList()
        {
            var all = (IList)AccessTools.Property(AccessTools.TypeByName("BoplLanFix.ModList"), "All").GetValue(null);
            for (int i = all.Count - 1; i >= 0; i--)
                if (((string)AccessTools.Field(all[i].GetType(), "Path").GetValue(all[i])).EndsWith("BoplBench.dll")) all.RemoveAt(i);
        }

        private static bool PeersInRoom(ref int __result) { __result = Env.Peers; return false; }

        /// <summary>BENCH_UI=1: every UI object on the screen, with its place in screen pixels, next to the picture.</summary>
        private static string Tree()
        {
            var sb = new System.Text.StringBuilder();
            void Walk(Transform t, int depth)
            {
                if (t is RectTransform rt)
                {
                    var c = new Vector3[4];
                    rt.GetWorldCorners(c);
                    var text = t.GetComponent<TMPro.TMP_Text>();
                    var image = t.GetComponent<UnityEngine.UI.Image>();
                    sb.Append(' ', depth * 2).Append(t.gameObject.activeInHierarchy ? "" : "(off) ").Append(t.name)
                      .Append($"  pos {rt.anchoredPosition} size {rt.sizeDelta} anchors {rt.anchorMin}{rt.anchorMax} pivot {rt.pivot} scale {rt.localScale.x:0.##} world {c[0].x:0.##},{c[0].y:0.##}..{c[2].x:0.##},{c[2].y:0.##}");
                    if (text != null) sb.Append($" text '{text.text.Replace("\n", "|")}' {text.fontSize:0.#} {text.font?.name} #{ColorUtility.ToHtmlStringRGBA(text.color)}");
                    if (image != null) sb.Append($" image {image.sprite?.name} {image.type} #{ColorUtility.ToHtmlStringRGBA(image.color)}");
                    foreach (var m in t.GetComponents<MonoBehaviour>()) sb.Append(" [" + m.GetType().Name + "]");
                    sb.Append('\n');
                }
                foreach (Transform child in t) Walk(child, depth + 1);
            }
            foreach (var canvas in UnityEngine.Object.FindObjectsOfType<Canvas>())
                if (canvas.isRootCanvas)
                {
                    sb.Append($"CANVAS {canvas.name} {canvas.renderMode} order {canvas.sortingOrder} layer {canvas.gameObject.layer} pixels {canvas.pixelRect} scale {canvas.scaleFactor} {string.Join(",", Array.ConvertAll(canvas.GetComponents<Component>(), x => x.GetType().Name))}\n");
                    Walk(canvas.transform, 1);
                }
            return sb.ToString();
        }

        internal static void Snap(string name)
        {
            int W = Screen.width, H = Screen.height;
            var rt = new RenderTexture(W, H, 24);
            var cam = Camera.main;
            if (cam == null) { BenchPlugin.Log.LogWarning("BENCH: no camera for " + name); return; }
            // Without Steam there are no avatars, only white squares.
            foreach (var b in UnityEngine.Object.FindObjectsOfType<SteamFrameButton>())
                (b.GetComponent<CanvasGroup>() ?? b.gameObject.AddComponent<CanvasGroup>()).alpha = 0f;
            var canvases = UnityEngine.Object.FindObjectsOfType<Canvas>();
            var saved = new (Canvas c, RenderMode m, Camera w, float d)[canvases.Length];
            for (int i = 0; i < canvases.Length; i++)
            {
                var c = canvases[i];
                saved[i] = (c, c.renderMode, c.worldCamera, c.planeDistance);
                if (!c.isRootCanvas || c.renderMode != RenderMode.ScreenSpaceOverlay) continue;
                c.renderMode = RenderMode.ScreenSpaceCamera;
                c.worldCamera = cam;
                c.planeDistance = cam.nearClipPlane + 1f;
            }
            cam.targetTexture = rt;
            Canvas.ForceUpdateCanvases();
            cam.Render();
            cam.targetTexture = null;
            foreach (var s in saved) { if (s.c == null) continue; s.c.renderMode = s.m; s.c.worldCamera = s.w; s.c.planeDistance = s.d; }
            Save(rt, name);
        }

        private static void Save(RenderTexture picture, string name)
        {
            var before = RenderTexture.active;
            RenderTexture.active = picture;
            var tex = new Texture2D(picture.width, picture.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
            tex.Apply();
            RenderTexture.active = before;
            File.WriteAllBytes(Path.Combine(Env.OutDir, name + ".png"), tex.EncodeToPNG());
        }
    }
}
