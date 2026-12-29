using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace BoplLanFix
{
    /// <summary>The mods in the bottom right corner of the main menu, above the game's version. A click opens the mods screen.</summary>
    internal class ModsCorner : MonoBehaviour
    {
        private const int MaxRows = 12;
        private const float Pad = 20f, Head = 46f, RowHeight = 31f, Gap = 26f;

        private static ModsCorner _corner;
        private MainMenu _menu;
        private CanvasGroup _group;
        private RectTransform _box;
        private Image _edge;
        private bool _over;

        internal static void Build(MainMenu menu)
        {
            var c = Ui.Canvas("BoplFixModsCorner", 40).gameObject.AddComponent<ModsCorner>();   // goes with the scene
            _corner = c;
            c._menu = menu;
            c._group = c.gameObject.AddComponent<CanvasGroup>();
            c._group.alpha = 0f;
            c.Draw();
        }

        internal static void Refresh() { if (_corner != null) _corner.Draw(); }

        private void Draw()
        {
            if (_box != null) Destroy(_box.gameObject);
            _box = Ui.Child("ModsCornerBox", transform);
            _edge = Ui.Edged(_box, 22, 4, Ui.Blue, Ui.DarkBlue, out _);
            var hit = _box.gameObject.AddComponent<Hit>();
            hit.Enter = () => { _over = true; };
            hit.Exit = () => { _over = false; };
            hit.Click = () => { if (_menu.IsEnabled) ModsScreen.Open(_menu); };

            // One that should run and doesn't must not be hidden by the end of a long list.
            var mods = ModList.All.OrderBy(m => m.Problem != null ? 0 : m.Loaded ? 1 : 2).ToList();
            int running = mods.Count(m => m.Loaded);
            var shown = mods.Count > MaxRows ? mods.Take(MaxRows - 1).ToList() : mods;
            var names = new List<TextMeshProUGUI>();
            var values = new List<TextMeshProUGUI>();
            for (int i = 0; i < shown.Count; i++)
            {
                var m = shown[i];
                float y = Head + i * RowHeight;
                var color = m.Loaded ? Ui.White : m.Problem != null ? Ui.Yellow : Ui.Ink;
                names.Add(Ui.Text(_box, m.Name, m.Name, 23f, color, TextAlignmentOptions.Left, Pad, y, 300f, RowHeight));
                values.Add(Ui.Text(_box, "value", m.Loaded ? m.Version : m.Problem != null ? "not running" : "off", 21f, m.Loaded ? Ui.Pale : color, TextAlignmentOptions.Right, 0f, y, 140f, RowHeight));
            }
            float y2 = Head + shown.Count * RowHeight;
            if (shown.Count < mods.Count)
            {
                Ui.Text(_box, "more", $"and {mods.Count - shown.Count} more", 21f, Ui.Pale, TextAlignmentOptions.Left, Pad, y2, 300f, RowHeight);
                y2 += RowHeight;
            }
            if (ModList.RestartNeeded)
            {
                Ui.Text(_box, "restart", "restart the game to apply", 20f, Ui.Yellow, TextAlignmentOptions.Left, Pad, y2 + 2f, 300f, RowHeight);
                y2 += RowHeight + 2f;
            }

            float nameWidth = names.Count == 0 ? 0f : Mathf.Min(300f, names.Max(t => t.preferredWidth) + 2f);
            float valueWidth = values.Count == 0 ? 0f : Mathf.Min(140f, values.Max(t => t.preferredWidth) + 2f);
            float width = Mathf.Max(nameWidth + Gap + valueWidth, 264f) + 2 * Pad;
            foreach (var t in names) t.rectTransform.sizeDelta = new Vector2(width - 2 * Pad - Gap - valueWidth, t.rectTransform.sizeDelta.y);
            foreach (var t in values) { t.rectTransform.sizeDelta = new Vector2(valueWidth, t.rectTransform.sizeDelta.y); t.rectTransform.anchoredPosition += Vector2.right * (width - Pad - valueWidth); }
            Ui.Text(_box, "title", "mods", 27f, Ui.Ink, TextAlignmentOptions.Left, Pad, 9f, 120f, 34f);
            Ui.Text(_box, "count", running + " running", 20f, Ui.Ink, TextAlignmentOptions.Right, width - Pad - 160f, 11f, 160f, 34f);

            _box.anchorMin = _box.anchorMax = _box.pivot = new Vector2(1f, 0f);
            _box.sizeDelta = new Vector2(width, y2 + 14f);
            _box.anchoredPosition = new Vector2(-20f, 62f);
            _over = false;
        }

        private void Start()
        {
            // Just above the version number, wherever the shape of the screen puts it.
            var version = FindObjectOfType<printText>()?.GetComponent<TMP_Text>();
            var cam = version != null && version.canvas != null ? version.canvas.worldCamera : null;
            if (cam == null) return;
            version.ForceMeshUpdate();
            var top = cam.WorldToScreenPoint(version.transform.TransformPoint(version.textBounds.max));
            float scale = GetComponent<Canvas>().scaleFactor;
            if (scale > 0f && top.y > 0f && top.y < cam.pixelHeight * 0.3f) _top = top.y / scale + 8f;
        }
        private float _top = 62f;

        private void Update()
        {
            _box.anchoredPosition = new Vector2(-20f, _top);
            float want = _menu != null && _menu.IsEnabled && !ModsScreen.IsOpen ? 1f : 0f;
            _group.alpha = Mathf.MoveTowards(_group.alpha, want, Time.unscaledDeltaTime * 5f);
            _group.blocksRaycasts = want > 0f;
            _edge.color = Color.Lerp(_edge.color, _over && want > 0f ? Ui.Orange : Ui.DarkBlue, Time.unscaledDeltaTime * 14f);
        }
    }

    /// <summary>BoplUnbound's own badge would say the same thing twice. It doesn't draw one where there already is one.</summary>
    [HarmonyPatch(typeof(printText), "Awake")]
    internal static class NoSecondBadge
    {
        private static void Postfix(printText __instance)
        {
            var parent = __instance.transform.parent;
            if (parent != null && parent.Find("BoplUnboundBadge") == null) Ui.Child("BoplUnboundBadge", parent);
        }
    }
}
