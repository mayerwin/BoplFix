using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace BoplLanFix
{
    /// <summary>
    /// The table of mods: a switch, name, version and state for each. Works like the game's own menus, with the mouse, the
    /// keyboard and a gamepad: whatever is pointed at or moved to is selected, and accept or a click uses it.
    /// </summary>
    internal class ModsScreen : MonoBehaviour
    {
        private const float Width = 1240f, Pad = 40f, HeadHeight = 142f, RowHeight = 80f, RowGap = 10f, FootHeight = 168f;
        private const int VisibleRows = 7;
        private const float SwitchX = 24f, NameX = 140f, VersionX = 710f, StateX = 846f;

        private static ModsScreen _screen;
        internal static bool IsOpen => _screen != null && !_screen._closing;

        /// <summary>Something that can be selected: a mod's row or a button.</summary>
        private class Item
        {
            internal RectTransform Rt;
            internal Image Edge, Inside;
            internal TextMeshProUGUI Label;
            internal Action Use;
            internal float Glow;
            // rows only
            internal ModFile Mod;
            internal Image Track;
            internal RectTransform Knob;
            internal TextMeshProUGUI Version, State, Detail;
            internal float On;
        }

        private MainMenu _menu;
        private CanvasGroup _group;
        private RectTransform _box, _view, _content, _bar;
        private TextMeshProUGUI _note;
        private readonly List<Item> _rows = new List<Item>(), _buttons = new List<Item>(), _items = new List<Item>();
        private Item _back, _folder, _restart, _selected;
        private float _slide, _scroll, _scrollTo, _maxScroll;
        private bool _closing, _use, _leave;
        private Vector2 _mouseAtOpen;
        private string _error;

        private static Vector2 MousePosition => Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
        private bool MouseMoved => MousePosition != _mouseAtOpen;

        internal static void Open(MainMenu menu)
        {
            if (_screen != null) return;
            ModList.Read();
            _screen = Ui.Canvas("BoplFixMods", 60).gameObject.AddComponent<ModsScreen>();       // goes with the scene
            _screen._menu = menu;
            _screen.Build();
            menu.DisableAll();
            Ui.Play("return3");
        }

        // ---------------------------------------------------------------- building it

        private void Build()
        {
            _group = gameObject.AddComponent<CanvasGroup>();
            _mouseAtOpen = MousePosition;
            int shown = Mathf.Clamp(ModList.All.Count, 3, VisibleRows);
            float tableHeight = shown * (RowHeight + RowGap) - RowGap, height = HeadHeight + tableHeight + FootHeight;
            _box = Ui.Child("ModsBox", transform);
            _box.anchorMin = _box.anchorMax = _box.pivot = Vector2.one / 2f;
            _box.sizeDelta = new Vector2(Width, height);
            Ui.Edged(_box, 44, 8, Ui.Blue, Ui.DarkBlue, out _);

            Ui.Text(_box, "title", "mods", 62f, Ui.White, TextAlignmentOptions.Left, Pad + 6f, 24f, 500f, 72f);
            Head("on", Pad + SwitchX, 88f, TextAlignmentOptions.Center);
            Head("mod", Pad + NameX, 400f, TextAlignmentOptions.Left);
            Head("version", Pad + VersionX, 140f, TextAlignmentOptions.Left);
            Head("state", Pad + StateX, 320f, TextAlignmentOptions.Left);

            _view = Ui.Place(Ui.Child("view", _box), Pad, HeadHeight, Width - 2 * Pad, tableHeight);
            _view.gameObject.AddComponent<RectMask2D>();
            _content = Ui.Place(Ui.Child("content", _view), 0f, 0f, Width - 2 * Pad, ModList.All.Count * (RowHeight + RowGap));
            for (int i = 0; i < ModList.All.Count; i++) _rows.Add(BuildRow(ModList.All[i], i));
            _maxScroll = Mathf.Max(0f, ModList.All.Count * (RowHeight + RowGap) - RowGap - tableHeight);
            _bar = Ui.Place(Ui.Child("bar", _box), Width - Pad + 11f, HeadHeight, 10f, tableHeight * tableHeight / (tableHeight + _maxScroll));
            Ui.Box(_bar, 5, Ui.DarkBlue).raycastTarget = false;
            _bar.gameObject.SetActive(_maxScroll > 0f);

            float foot = HeadHeight + tableHeight;
            _note = Ui.Text(_box, "note", "", 24f, Ui.Ink, TextAlignmentOptions.Left, Pad + 8f, foot + 12f, Width - 2 * Pad - 16f, 40f);
            _back = Button("mods back", "back", Pad, foot + 62f, 200f, Leave);
            _folder = Button("mods folder", "open folder", Pad + 220f, foot + 62f, 290f, () => { Ui.Play("accept"); Application.OpenURL("file:///" + BepInEx.Paths.PluginPath.Replace('\\', '/')); });
            _restart = Button("mods restart", "restart the game", Width - Pad - 400f, foot + 62f, 400f, () => { Ui.Play("startGame"); Restart.Now(); });
            _buttons.AddRange(new[] { _back, _folder, _restart });
            ShowState();
            Select(_rows.Count > 0 ? _rows[0] : _back, silent: true);
            foreach (var r in _rows) r.On = r.Mod.On ? 1f : 0f;
            Move();
            Paint(1f);
        }

        private void Head(string text, float x, float w, TextAlignmentOptions align) => Ui.Text(_box, "head " + text, text, 23f, Ui.Ink, align, x, 102f, w, 34f);

        private Item BuildRow(ModFile m, int i)
        {
            var item = new Item { Mod = m, Rt = Ui.Place(Ui.Child("mod " + m.Name, _content), 0f, i * (RowHeight + RowGap), Width - 2 * Pad, RowHeight) };
            item.Edge = Ui.Edged(item.Rt, 24, 5, Ui.Row, Ui.Row, out item.Inside);
            var track = Ui.Place(Ui.Child("switch", item.Rt), SwitchX, 20f, 88f, 40f);
            item.Track = Ui.Box(track, 20, Ui.DarkBlue);
            item.Track.raycastTarget = false;
            item.Knob = Ui.Place(Ui.Child("knob", track), 5f, 5f, 30f, 30f);
            Ui.Box(item.Knob, 15, Ui.White).raycastTarget = false;
            item.Label = Ui.Text(item.Rt, "name", m.Name, 34f, Ui.White, TextAlignmentOptions.Left, NameX, 9f, VersionX - NameX - 20f, 40f);
            item.Detail = Ui.Text(item.Rt, "detail", "", 20f, Ui.Pale, TextAlignmentOptions.Left, NameX, 46f, VersionX - NameX - 20f, 26f);
            item.Version = Ui.Text(item.Rt, "version", m.Version, 30f, Ui.White, TextAlignmentOptions.Left, VersionX, 0f, StateX - VersionX - 16f, RowHeight);
            item.State = Ui.Text(item.Rt, "state", "", 28f, Ui.White, TextAlignmentOptions.Left, StateX, 0f, Width - 2 * Pad - StateX - 20f, RowHeight);
            item.Use = () => Toggle(item);
            Listen(item);
            return item;
        }

        private Item Button(string name, string text, float x, float y, float w, Action use)
        {
            var item = new Item { Rt = Ui.Place(Ui.Child(name, _box), x, y, w, 72f), Use = use };
            item.Edge = Ui.Edged(item.Rt, 32, 6, Ui.Blue, Ui.DarkBlue, out item.Inside);
            item.Label = Ui.Text(item.Rt, "label", text, 34f, Ui.DarkBlue, TextAlignmentOptions.Center, 0f, 0f, w, 70f);
            Listen(item);
            return item;
        }

        private void Listen(Item item)
        {
            var hit = item.Rt.gameObject.AddComponent<Hit>();
            // Where the pointer happens to be when the screen opens selects nothing.
            hit.Enter = () => { if (MouseMoved) Select(item, silent: false, scroll: false); };
            hit.Click = () => { Select(item, silent: true, scroll: false); _use = true; };
        }

        // ---------------------------------------------------------------- using it

        private void Toggle(Item row)
        {
            if (row.Mod.Locked) { Ui.Play("return"); return; }
            _error = ModList.Toggle(row.Mod);
            Ui.Play(_error == null ? "accept" : "return");
            ShowState();
        }

        private void Leave() => _leave = true;

        /// <summary>Everything that depends on what is switched on.</summary>
        private void ShowState()
        {
            foreach (var r in _rows)
            {
                var m = r.Mod;
                r.Detail.text = m.Problem ?? (m.Locked ? "always on: this screen is part of it" : ModList.Relative(m.Path));
                r.State.text = m.Loaded ? (m.On ? "running" : "off after restart") : !m.On ? "off" : m.WasOn ? "not running" : "on after restart";
                bool note = m.Changed || m.On && m.Problem != null;
                r.State.color = note ? Ui.Yellow : m.On ? Ui.White : Ui.Pale;
                r.Detail.color = m.Problem != null ? Ui.Yellow : Ui.Pale;
                r.Label.color = r.Version.color = m.On ? Ui.White : Ui.Pale;
            }
            bool restart = ModList.RestartNeeded;
            _note.text = _error ?? (restart ? "changes count from the next start of the game" : "online, every player needs the same mods");
            _note.color = _error != null || restart ? Ui.Yellow : Ui.Ink;
            if (_restart.Rt.gameObject.activeSelf != restart) _restart.Rt.gameObject.SetActive(restart);
            if (!restart && _selected == _restart) Select(_back, silent: true);
            _items.Clear();
            _items.AddRange(_rows);
            foreach (var b in _buttons) if (b.Rt.gameObject.activeSelf) _items.Add(b);
        }

        private void Select(Item item, bool silent, bool scroll = true)
        {
            if (_selected != item && !silent) Ui.Play("navigateMenu");
            _selected = item;
            int row = _rows.IndexOf(item);
            if (!scroll || row < 0) return;
            float top = row * (RowHeight + RowGap), bottom = top + RowHeight - _view.sizeDelta.y;
            _scrollTo = Mathf.Clamp(_scrollTo, bottom, top);
        }

        private void OnEnable()
        {
            var map = MenuInputHandler.Instance.MenuMap;
            foreach (var move in new[] { map.Move0, map.Move1, map.Move2, map.Move3, map.Move4 }) move.performed += OnMove;
            map.Accept.performed += OnAccept;
            map.Back.performed += OnBack;
        }

        private void OnDisable()
        {
            var map = MenuInputHandler.Instance.MenuMap;
            foreach (var move in new[] { map.Move0, map.Move1, map.Move2, map.Move3, map.Move4 }) move.performed -= OnMove;
            map.Accept.performed -= OnAccept;
            map.Back.performed -= OnBack;
        }

        private void OnMove(InputAction.CallbackContext c)
        {
            if (_closing) return;
            Vector2 v = c.ReadValue<Vector2>();
            float dead = (float)Constants.DEADZONE;
            bool vertical = Mathf.Abs(v.y) >= Mathf.Abs(v.x), onButton = _selected.Mod == null;
            if ((vertical ? Mathf.Abs(v.y) : Mathf.Abs(v.x)) <= dead) return;
            int at = _items.IndexOf(_selected), to = at;
            if (vertical)
            {
                bool down = v.y < 0f;
                if (onButton) to = down ? 0 : _rows.Count - 1;              // the buttons are one line
                else to = (at + (down ? 1 : -1) + _items.Count) % _items.Count;
                if (!onButton && to >= _rows.Count) to = _rows.Count;
            }
            else if (onButton) to = Mathf.Clamp(at + (v.x > 0f ? 1 : -1), _rows.Count, _items.Count - 1);
            if (to >= 0 && to != at) Select(_items[to], silent: false);
        }

        // Done in Update, when everybody who listens to that key has heard it: the main menu would take it for its own.
        private void OnAccept(InputAction.CallbackContext c) => _use = true;
        private void OnBack(InputAction.CallbackContext c) => _leave = true;

        // ---------------------------------------------------------------- every frame

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (!_closing)
            {
                if (_use) _selected.Use();
                if (_leave)
                {
                    _closing = true;
                    ModsCorner.Refresh();
                    _menu.EnableAll();
                    Ui.Play("return");
                }
                _use = false;
                float wheel = Mouse.current != null ? Mouse.current.scroll.ReadValue().y : 0f;
                if (wheel != 0f) _scrollTo -= Mathf.Sign(wheel) * (RowHeight + RowGap);
            }
            _slide = Mathf.MoveTowards(_slide, _closing ? 0f : 1f, dt * (_closing ? 5f : 2.8f));
            if (_closing && _slide <= 0f) { Destroy(gameObject); _screen = null; return; }
            _scrollTo = Mathf.Clamp(_scrollTo, 0f, _maxScroll);
            _scroll = Mathf.Lerp(_scroll, _scrollTo, 1f - Mathf.Exp(-dt * 18f));
            Move();
            Paint(dt);
        }

        private void Move()
        {
            float t = 1f - Mathf.Pow(1f - _slide, 3f);
            _box.anchoredPosition = new Vector2(0f, Mathf.Lerp(-900f, 0f, t));
            _group.alpha = Mathf.Clamp01(_slide * 3f);
            _content.anchoredPosition = new Vector2(0f, _scroll);
            if (_maxScroll > 0f) _bar.anchoredPosition = new Vector2(_bar.anchoredPosition.x, -HeadHeight - (_view.sizeDelta.y - _bar.sizeDelta.y) * _scroll / _maxScroll);
        }

        private void Paint(float dt)
        {
            foreach (var i in _items)
            {
                i.Glow = Mathf.MoveTowards(i.Glow, i == _selected ? 1f : 0f, dt * 9f);
                if (i.Mod == null)
                {
                    // The game's own buttons: orange with white letters when selected.
                    bool go = i == _restart;
                    i.Inside.color = Color.Lerp(go ? Ui.DarkBlue : Ui.Blue, Ui.Orange, i.Glow);
                    i.Edge.color = Color.Lerp(go ? Ui.Yellow : Ui.DarkBlue, Ui.DarkOrange, i.Glow);
                    i.Label.color = Color.Lerp(go ? Ui.Yellow : Ui.DarkBlue, Ui.White, i.Glow);
                    continue;
                }
                i.Edge.color = Color.Lerp(Ui.Row, Ui.White, i.Glow);
                i.On = Mathf.MoveTowards(i.On, i.Mod.On ? 1f : 0f, dt * 7f);
                i.Knob.anchoredPosition = new Vector2(Mathf.Lerp(5f, 53f, Mathf.SmoothStep(0f, 1f, i.On)), -5f);
                var track = Color.Lerp(Ui.DarkBlue, Ui.Orange, i.On);
                i.Track.color = i.Mod.Locked ? Ui.Fixed : track;
            }
        }
    }
}
