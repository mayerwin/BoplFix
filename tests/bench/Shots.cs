using System;
using System.Collections;
using System.IO;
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
