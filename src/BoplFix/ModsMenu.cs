using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace BoplLanFix
{
    /// <summary>Puts "mods" into the main menu, between "settings" and "credits", and the list of mods into its corner.</summary>
    [HarmonyPatch(typeof(MainMenu), "Awake")]
    internal static class ModsMenu
    {
        internal static bool EntryEnabled = true, CornerEnabled = true;

        private static void Postfix(MainMenu __instance)
        {
            // The settings, credits and language screens are MainMenus too.
            var items = __instance.ConfiguredMenuItems;
            if (items == null || !items.Any(i => i != null && i.GetComponent<PlayButton>() != null)) return;
            try
            {
                Ui.Font = items.SelectMany(i => i.GetComponentsInChildren<TMP_Text>(true)).First(t => t.font != null).font;
                ModList.Read();
                if (EntryEnabled) AddEntry(__instance, items);
                if (CornerEnabled) ModsCorner.Build(__instance);
            }
            catch (Exception e) { Plugin.Log.LogError("Mods menu: " + e); }
        }

        // How far the game's buttons move to make room, in the units of the menu (0.43 pixels at 1080p).
        private static readonly Dictionary<string, float> Shift = new Dictionary<string, float>
        {
            ["Play"] = 90f, ["Online"] = 90f, ["invite friend"] = 90f, ["Tutorial"] = 172f, ["Settings"] = 172f,
            ["Credits"] = -32f, ["LanguageSelector"] = -32f, ["Exit"] = -32f,
        };
        private const float Pitch = 208f;

        private static void AddEntry(MainMenu menu, List<GameObject> items)
        {
            int at = items.FindIndex(i => i.name == "Settings") + 1;
            if (at == 0 || items.Count != Shift.Count || items.Any(i => !Shift.ContainsKey(i.name)))
            {
                Plugin.Log.LogWarning("Mods menu: this main menu isn't the one of version 2.5.1, so no entry in it. The list in the corner opens the mods.");
                return;
            }
            foreach (var i in items) i.GetComponent<RectTransform>().anchoredPosition += Vector2.up * Shift[i.name];

            // A copy of "settings", made while it is off so that none of the original's code runs in it.
            var settings = items[at - 1];
            settings.SetActive(false);
            var go = UnityEngine.Object.Instantiate(settings, settings.transform.parent);
            settings.SetActive(true);
            go.name = "Mods";
            go.transform.SetSiblingIndex(settings.transform.GetSiblingIndex() + 1);
            UnityEngine.Object.DestroyImmediate(go.GetComponent<OptionsButton>());
            foreach (var l in go.GetComponentsInChildren<LocalizedText>(true)) UnityEngine.Object.DestroyImmediate(l);
            go.GetComponent<RectTransform>().anchoredPosition += Vector2.down * Pitch;
            go.GetComponentInChildren<TMP_Text>(true).text = "mods";
            // A short word: the shorter one of the game's button shapes (they keep their proportions).
            var border = go.GetComponentInChildren<SelectionBorder>(true).GetComponent<Image>();
            var shape = items.FirstOrDefault(i => i.name == "LanguageSelector")?.GetComponentInChildren<SelectionBorder>(true)?.GetComponent<Image>();
            if (shape != null && shape.sprite != null)
            {
                border.sprite = shape.sprite;
                border.rectTransform.sizeDelta = new Vector2(border.rectTransform.sizeDelta.x * 0.74f, border.rectTransform.sizeDelta.y);
                border.rectTransform.anchoredPosition += Vector2.up * 12f;
            }
            var entry = go.AddComponent<ModsEntry>();
            entry.Menu = menu;
            var hover = go.GetComponent<CallOnHover>();
            hover.onHover = new UnityEvent();
            hover.onExitHover = new UnityEvent();
            hover.onClick = new UnityEvent();
            hover.onClick.AddListener(entry.Click);
            go.SetActive(true);
            items.Insert(at, go);

            // Pointing at a button selects it by its number, and those below have a new one.
            for (int i = at; i < items.Count; i++)
            {
                var e = items[i].GetComponent<CallOnHover>()?.onHover;
                if (e == null) continue;
                for (int k = 0; k < e.GetPersistentEventCount(); k++)
                    if (e.GetPersistentMethodName(k) == nameof(MainMenu.Select)) e.SetPersistentListenerState(k, UnityEventCallState.Off);
                int number = i;
                e.AddListener(() => menu.Select(number));
            }
        }
    }

    internal class ModsEntry : MonoBehaviour, IMenuItem
    {
        internal MainMenu Menu;
        private bool _open;

        public bool InputActive { get; set; }
        public void Init() { }

        private void Awake() => MenuInputHandler.Instance.MenuMap.Accept.performed += OnAccept;
        private void OnDestroy() => MenuInputHandler.Instance.MenuMap.Accept.performed -= OnAccept;
        private void OnAccept(InputAction.CallbackContext c) => Click();
        internal void Click() { if (InputActive && isActiveAndEnabled) _open = true; }

        // A frame later, when everybody who listens to that key has heard it.
        private void Update()
        {
            if (!_open) return;
            _open = false;
            ModsScreen.Open(Menu);
        }
    }
}
