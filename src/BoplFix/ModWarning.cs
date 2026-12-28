using System;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace BoplLanFix
{
    /// <summary>
    /// Says in the online lobby when somebody has other mods than we do, while there is still time to do
    /// something about it. On the left edge, where the game shows nothing, in the game's own font.
    /// </summary>
    [HarmonyPatch(typeof(CharacterSelectHandler_online), "Update")]
    internal static class ModWarning
    {
        private static TextMeshProUGUI _text;
        private static string[] _shown;

        private static void Postfix(CharacterSelectHandler_online __instance)
        {
            try
            {
                var lines = PeerLink.Differences;
                if (_text == null)
                {
                    if (lines.Length == 0) return;
                    _text = Build(__instance.findPlayersText);
                    _shown = null;
                }
                if (ReferenceEquals(_shown, lines)) return;
                _shown = lines;
                _text.text = lines.Length == 0 ? "" : string.Join("\n", lines) + "\n\ninstall the same version everywhere, or the game may drift apart";
            }
            catch (Exception e) { Plugin.Log.LogDebug("ModWarning: " + e.Message); }
        }

        private static TextMeshProUGUI Build(TextMeshProUGUI like)
        {
            var canvas = (RectTransform)like.canvas.rootCanvas.transform;
            var go = new GameObject("BoplFix_ModWarning", typeof(RectTransform));
            go.layer = like.gameObject.layer;
            go.transform.SetParent(canvas, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            t.font = like.font;
            t.fontStyle = like.fontStyle;
            t.fontSize = canvas.rect.height * 0.019f;
            t.color = new Color(0.62f, 0.1f, 0.08f);
            t.alignment = TextAlignmentOptions.TopLeft;
            t.enableWordWrapping = true;
            t.raycastTarget = false;
            var rt = t.rectTransform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(canvas.rect.width * 0.01f, canvas.rect.height * -0.38f);
            rt.sizeDelta = new Vector2(canvas.rect.width * 0.165f, canvas.rect.height * 0.28f);
            return t;
        }
    }
}
