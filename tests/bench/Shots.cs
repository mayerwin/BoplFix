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

        internal static IEnumerator Take(string where)
        {
            if (Array.IndexOf(Env.Shots.Split(','), where) < 0) yield break;
            float t = Time.realtimeSinceStartup + 3f;
            while (Time.realtimeSinceStartup < t) yield return null;
            Snap(where + "-" + Env.Index + "-" + _n++);
        }

        internal static void Snap(string name)
        {
            const int W = 1920, H = 1080;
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
