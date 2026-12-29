using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BoplLanFix
{
    /// <summary>Building blocks in the look of the game's menus: rounded boxes with a dark edge, and its font.</summary>
    internal static class Ui
    {
        internal static readonly Color Blue = new Color32(32, 153, 238, 255), DarkBlue = new Color32(20, 94, 146, 255), Row = new Color32(26, 127, 203, 255),
            Ink = new Color32(9, 56, 94, 255), Pale = new Color32(178, 222, 255, 255), Orange = new Color32(255, 154, 35, 255), DarkOrange = new Color32(148, 84, 12, 255),
            Yellow = new Color32(255, 230, 120, 255), White = Color.white, Fixed = new Color32(104, 172, 222, 255);

        internal static TMP_FontAsset Font;
        private static readonly Dictionary<int, Sprite> Sprites = new Dictionary<int, Sprite>();

        internal static Canvas Canvas(string name, int order)
        {
            var go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = order;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            return canvas;
        }

        internal static RectTransform Child(string name, Transform parent)
        {
            var rt = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            return rt;
        }

        /// <summary>Distances from the parent's top left corner.</summary>
        internal static RectTransform Place(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }

        internal static RectTransform Fill(RectTransform rt, float inset)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.one * inset;
            rt.offsetMax = Vector2.one * -inset;
            return rt;
        }

        internal static Image Box(RectTransform rt, int radius, Color color)
        {
            var image = rt.gameObject.AddComponent<Image>();
            image.sprite = Rounded(radius);
            image.type = Image.Type.Sliced;
            image.color = color;
            return image;
        }

        /// <summary>A box with an edge. Returns the edge; the inside is its child "inside".</summary>
        internal static Image Edged(RectTransform rt, int radius, int edge, Color inside, Color outside, out Image fill)
        {
            var image = Box(rt, radius, outside);
            fill = Box(Fill(Child("inside", rt), edge), radius - edge, inside);
            fill.raycastTarget = false;
            return image;
        }

        internal static TextMeshProUGUI Text(Transform parent, string name, string text, float size, Color color, TextAlignmentOptions align, float x, float y, float w, float h)
        {
            // The font's lines are high, and one that doesn't fit its box isn't drawn at all.
            float room = Mathf.Max(0f, size * 1.7f - h);
            var t = Place(Child(name, parent), x, y - room / 2f, w, h + room).gameObject.AddComponent<TextMeshProUGUI>();
            t.font = Font;
            t.fontSize = size;
            t.color = color;
            t.alignment = align;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.richText = false;
            t.raycastTarget = false;
            t.text = text;
            return t;
        }

        /// <summary>A white rounded square to stretch and tint, drawn at twice the size so that it stays sharp on large screens.</summary>
        private static Sprite Rounded(int radius)
        {
            if (Sprites.TryGetValue(radius, out var s) && s != null) return s;
            int r = radius * 2, n = r * 2 + 4;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            var pixels = new Color32[n * n];
            float mid = (n - 1) / 2f, flat = n / 2f - r;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = Mathf.Max(0f, Mathf.Abs(x - mid) - flat), dy = Mathf.Max(0f, Mathf.Abs(y - mid) - flat);
                    pixels[y * n + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(r - Mathf.Sqrt(dx * dx + dy * dy)));
                }
            tex.SetPixels32(pixels);
            tex.Apply();
            s = Sprite.Create(tex, new Rect(0, 0, n, n), Vector2.one / 2f, 200f, 0, SpriteMeshType.FullRect, Vector4.one * (r + 1));
            s.hideFlags = HideFlags.HideAndDontSave;
            return Sprites[radius] = s;
        }

        internal static void Play(string sound)
        {
            try { AudioManager.Get()?.Play(sound); }
            catch (Exception e) { Plugin.Log.LogDebug("Sound: " + e.Message); }
        }
    }

    /// <summary>Passes the mouse on.</summary>
    internal class Hit : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
    {
        internal Action Enter, Exit, Click;
        public void OnPointerEnter(PointerEventData e) => Enter?.Invoke();
        public void OnPointerExit(PointerEventData e) => Exit?.Invoke();
        public void OnPointerClick(PointerEventData e) { if (e.button == PointerEventData.InputButton.Left) Click?.Invoke(); }
    }
}
