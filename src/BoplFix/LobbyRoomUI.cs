using System;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace BoplLanFix
{
    /// <summary>
    /// The room controls in the online character-select screen, built from the game's own
    /// "Find Players" banner so they look native.
    ///
    ///   idle:      [ FIND PLAYERS ]  [ START! ]          entering:  [ CODE  AB3-___ ]  [ START! ]
    ///              [CREATE ROOM][JOIN ROOM]                          [ CANCEL ]
    ///
    ///   in a room: [ ROOM  AB3-K9P ]  [ START! ]         (the room banner replaces Find Players;
    ///              [ EXIT ROOM ]                          clicking it copies the code)
    ///
    /// Every phase is a different set of visible buttons; nothing is relabelled in place. The code
    /// entry deliberately uses no Enter, Backspace or Escape: in this scene those keys back out of
    /// the menu or drive a keyboard player's character box. Typing the sixth character joins, Delete
    /// clears, and W/S never appear in a code because they move the character box.
    /// </summary>
    internal static class LobbyRoomUI
    {
        private const float RowGap = 26f;
        private const float SmallScale = 0.6f;
        private const float HintFontScale = 0.5f;

        private static CharacterSelectHandler_online _handler;
        private static GameObject _original;
        private static RectTransform _originalRt;
        private static Vector2 _originalPos;
        private static float _startHeight, _endHeight;
        private static AnimationCurve _curve;

        private static RoomButton _create, _join, _exit, _cancel, _banner;
        private static RoomButton[] _buttons = Array.Empty<RoomButton>();
        private static TextMeshProUGUI _hint;
        private static RectTransform _hintRt;
        private static Vector2 _hintPos;

        /// <summary>
        /// True while the player is typing a code. Read by the patch that stops the character box
        /// from grabbing those keystrokes.
        /// </summary>
        internal static bool EntryOpen { get { return _entering; } }

        private static bool _fontsCopied;
        private static bool _entering;
        private static bool _awaitingJoin;
        private static string _entry = "";
        private static char _placeholder = '_';
        private static float _slideTime;
        private static float _slideDuration = 1f;
        private static bool _leaving;
        private static float _copiedFlash;
        private static bool _wasHosting;

        // ---------------------------------------------------------------- build

        /// <summary>Called from the postfix on CharacterSelectHandler_online.Start.</summary>
        internal static void Build(CharacterSelectHandler_online handler)
        {
            try
            {
                _handler = handler;
                _original = handler.findPlayersButton.gameObject;
                _originalRt = _original.GetComponent<RectTransform>();
                _originalPos = _originalRt.anchoredPosition;
                var anim = _original.GetComponent<AnimateInOutUI>();
                _startHeight = anim != null ? anim.startHeight : 1000f;
                _endHeight = anim != null ? anim.endHeight : -1000f;
                _curve = anim != null ? anim.animate01 : AnimationCurve.Linear(0f, 0f, 1f, 1f);

                _slideDuration = _curve != null && _curve.length > 0 ? _curve[_curve.length - 1].time : 1f;
                if (_slideDuration <= 0f) _slideDuration = 1f;

                // The banner's Awake may have parked it at startHeight for its slide-in; recover the
                // resting position from the serialized value the animator remembers.
                float resting = ReadOriginalHeight(anim);
                if (!float.IsNaN(resting)) _originalPos.y = resting;

                float bannerH = _originalRt.sizeDelta.y;          // 258
                float bannerW = _originalRt.sizeDelta.x;          // 1187
                float row2Y = _originalPos.y - bannerH - RowGap;
                float smallW = bannerW * SmallScale;
                float halfGap = 14f;

                _create = CloneBanner("BoplFix_CreateRoom", "create room",
                    new Vector2(_originalPos.x - smallW / 2f - halfGap, row2Y), SmallScale, OnCreateClicked);
                _join = CloneBanner("BoplFix_JoinRoom", "join room",
                    new Vector2(_originalPos.x + smallW / 2f + halfGap, row2Y), SmallScale, OnJoinClicked);
                _exit = CloneBanner("BoplFix_ExitRoom", "exit room",
                    new Vector2(_originalPos.x, row2Y), SmallScale, OnExitClicked);
                _cancel = CloneBanner("BoplFix_CancelEntry", "cancel",
                    new Vector2(_originalPos.x, row2Y), SmallScale, OnCancelClicked);
                _banner = CloneBanner("BoplFix_RoomBanner", "", _originalPos, 1f, OnBannerClicked);
                _banner.Label.enableWordWrapping = true;
                _buttons = new[] { _create, _join, _exit, _cancel, _banner };

                _hint = CloneHint(handler);
                _hintPos = new Vector2(_originalPos.x, row2Y - bannerH * SmallScale - 18f);
                _hintRt.anchoredPosition = _hintPos;

                _placeholder = PickPlaceholder(_banner.Label.font);

                _entering = false;
                _awaitingJoin = false;
                _entry = "";
                _fontsCopied = false;
                _leaving = false;
                _slideTime = 0f;
                _copiedFlash = 0f;
                _wasHosting = RoomManager.Active && RoomManager.IsHost;

                ApplyPhase();
                Plugin.Log.LogInfo("[Rooms] lobby buttons built.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Rooms] could not build the lobby buttons: " + e);
                _handler = null;
            }
        }

        private static RoomButton CloneBanner(string name, string label, Vector2 pos, float scale, Action onClick)
        {
            var go = UnityEngine.Object.Instantiate(_original, _original.transform.parent);
            go.name = name;
            go.SetActive(true);

            // The clone must not drive the game's Find Players logic, slide on its own, or get its
            // text rewritten by the localizer.
            foreach (var c in go.GetComponents<CallOnHover>()) UnityEngine.Object.DestroyImmediate(c);
            foreach (var a in go.GetComponents<AnimateInOutUI>()) UnityEngine.Object.DestroyImmediate(a);
            foreach (var lt in go.GetComponentsInChildren<LocalizedText>(true)) UnityEngine.Object.DestroyImmediate(lt);

            TextMeshProUGUI text = null;
            foreach (var t in go.GetComponentsInChildren<TextMeshProUGUI>(true))
            {
                if (text == null && t.gameObject.activeSelf) { text = t; continue; }
                t.gameObject.SetActive(false);
            }
            if (text != null)
            {
                text.text = label;
                text.richText = true;
                // The original's text box is narrower than the banner (it wraps "find players" on
                // purpose). The small buttons carry a single short phrase, so give them the room to
                // keep it on one line; the pivot is centred, so widening keeps it centred.
                if (scale < 1f)
                {
                    // The game's label auto-sizes to fill its box, so a wider box would only make it
                    // bigger. Pin the size instead: one line, inside the rounded ends.
                    var trt = text.rectTransform;
                    trt.sizeDelta = new Vector2(trt.sizeDelta.x * 1.7f, trt.sizeDelta.y);
                    text.enableAutoSizing = false;
                    text.fontSize = 72f;
                }
            }

            var rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.localScale = new Vector3(scale, scale, 1f);

            var btn = go.AddComponent<RoomButton>();
            btn.Border = go.GetComponent<Image>();
            btn.Label = text;
            btn.Target = pos;
            btn.OnClick = onClick;
            btn.Blue = _handler.blue;
            btn.DarkBlue = _handler.darkBlue;
            btn.Orange = _handler.orange;
            btn.FadeSpeed = _handler.fadeSpeed;
            if (btn.Border != null) btn.Border.color = _handler.blue;
            if (btn.Label != null) btn.Label.color = _handler.darkBlue;
            return btn;
        }

        private static TextMeshProUGUI CloneHint(CharacterSelectHandler_online handler)
        {
            var go = UnityEngine.Object.Instantiate(handler.findPlayersText.gameObject, _original.transform.parent);
            go.name = "BoplFix_RoomHint";
            go.SetActive(true);
            foreach (var lt in go.GetComponents<LocalizedText>()) UnityEngine.Object.DestroyImmediate(lt);
            var t = go.GetComponent<TextMeshProUGUI>();
            _hintRt = go.GetComponent<RectTransform>();
            _hintRt.anchorMin = _hintRt.anchorMax = _originalRt.anchorMin;
            _hintRt.pivot = new Vector2(0.5f, 1f);
            _hintRt.sizeDelta = new Vector2(_originalRt.sizeDelta.x * 1.25f, 150f);
            _hintRt.localScale = Vector3.one;
            t.enableAutoSizing = false;
            t.fontSize = handler.findPlayersText.fontSize * HintFontScale;
            t.alignment = TextAlignmentOptions.Top;
            t.enableWordWrapping = true;
            t.color = handler.darkBlue;
            t.text = "";
            return t;
        }

        private static char PickPlaceholder(TMP_FontAsset font)
        {
            foreach (char c in new[] { '_', '.', '-', '*' })
            {
                try { if (font != null && font.HasCharacter(c)) return c; } catch { }
            }
            return ' ';
        }

        private static float ReadOriginalHeight(AnimateInOutUI anim)
        {
            try
            {
                if (anim == null) return float.NaN;
                var f = typeof(AnimateInOutUI).GetField("originalHeights", BindingFlags.NonPublic | BindingFlags.Instance);
                var arr = f?.GetValue(anim) as float[];
                return arr != null && arr.Length > 0 ? arr[0] : float.NaN;
            }
            catch { return float.NaN; }
        }

        // ---------------------------------------------------------------- per frame

        /// <summary>Called from the postfix on CharacterSelectHandler_online.Update.</summary>
        internal static void Tick()
        {
            if (_handler == null || _banner == null) return;
            try
            {
                CopyFontsOnce();
                Slide();
                if (_leaving) return;

                if (_awaitingJoin && !RoomManager.Busy)
                {
                    _awaitingJoin = false;
                    if (!RoomManager.Active) { _entering = true; _entry = ""; }   // failed: let them retry
                }
                if (RoomManager.Active) _entering = false;

                // A room is opened asynchronously (the code is checked against Steam first), so the
                // "copied" note fires when it actually appears, not when the button was clicked.
                bool hosting = RoomManager.Active && RoomManager.IsHost;
                if (hosting && !_wasHosting) _copiedFlash = 2.5f;
                _wasHosting = hosting;

                if (_entering) HandleTyping();
                if (_copiedFlash > 0f) _copiedFlash -= Time.unscaledDeltaTime;
                ApplyPhase();
            }
            catch (Exception e) { Plugin.Log.LogDebug("[Rooms] lobby ui: " + e.Message); }
        }

        /// <summary>Called when the game animates the Find Players banner out (leaving the screen).</summary>
        internal static void OnOriginalAnimatingOut(AnimateInOutUI which)
        {
            if (_handler == null || which == null) return;
            if (which.gameObject != _original) return;
            _leaving = true;
            _slideTime = 0f;
        }

        private static void CopyFontsOnce()
        {
            if (_fontsCopied) return;
            _fontsCopied = true;
            // The original's LocalizedText picks the language font in ITS Start, which may run after
            // ours; mirror it so the clones never end up in a different face.
            var src = _handler.findPlayersText;
            if (src == null || src.font == null) return;
            foreach (var b in _buttons)
            {
                if (b == null || b.Label == null) continue;
                b.Label.font = src.font;
                b.Label.fontStyle = src.fontStyle;
            }
            if (_hint != null) { _hint.font = src.font; _hint.fontStyle = src.fontStyle; }
            _placeholder = PickPlaceholder(src.font);
        }

        // Row 2 slides in with the game's own banners (same curve and start height) and out again
        // when the player backs out of the screen.
        private static void Slide()
        {
            if (_slideTime > _slideDuration) return;   // arrived
            _slideTime += Time.deltaTime;
            float duration = _slideDuration;
            float t = Mathf.Clamp01(_slideTime / duration);
            float k = _curve.Evaluate(t * duration);

            foreach (var b in _buttons)
            {
                if (b == null) continue;
                var rt = b.GetComponent<RectTransform>();
                float y = _leaving
                    ? Mathf.LerpUnclamped(b.Target.y, _endHeight, k)
                    : Mathf.LerpUnclamped(_startHeight, b.Target.y, k);
                rt.anchoredPosition = new Vector2(b.Target.x, y);
            }
            if (_hintRt != null)
            {
                float y = _leaving
                    ? Mathf.LerpUnclamped(_hintPos.y, _endHeight, k)
                    : Mathf.LerpUnclamped(_startHeight, _hintPos.y, k);
                _hintRt.anchoredPosition = new Vector2(_hintPos.x, y);
            }
        }

        private static void HandleTyping()
        {
            Keyboard kb = null;
            try { kb = Keyboard.current; } catch { }
            if (kb == null) return;
            if (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed)
            {
                if (kb.vKey.wasPressedThisFrame)
                {
                    string pasted = RoomManager.Normalize(RoomManager.ReadClipboard());
                    if (pasted.Length > RoomManager.CodeLength) pasted = pasted.Substring(0, RoomManager.CodeLength);
                    if (pasted.Length > 0) { _entry = pasted; RoomManager.Status = ""; }
                }
                if (_entry.Length == RoomManager.CodeLength) Submit();
                return;
            }
            if (kb.deleteKey.wasPressedThisFrame) { _entry = ""; RoomManager.Status = ""; }
            if (_entry.Length >= RoomManager.CodeLength) { Submit(); return; }

            // Letters only. Key.A..Key.Z are contiguous and ascending, so this arithmetic is sound -
            // unlike the digit row, where the enum runs Digit1..Digit9 and THEN Digit0, so stepping
            // from Digit0 walks into the modifier keys. Codes carry no digits, so the row is unused.
            for (int i = 0; i < 26 && _entry.Length < RoomManager.CodeLength; i++)
            {
                var key = (Key)((int)Key.A + i);
                if (kb[key].wasPressedThisFrame) Append((char)('A' + i));
            }
            if (_entry.Length >= RoomManager.CodeLength) Submit();
        }

        private static void Append(char c)
        {
            if (!RoomManager.IsCodeChar(c))
            {
                RoomManager.Status = "no " + c + " in a room code (letters only, and no I, O, L, S or W)";
                return;
            }
            RoomManager.Status = "";
            _entry += c;
        }

        private static void Submit()
        {
            string code = _entry;
            _entry = "";
            _entering = false;
            _awaitingJoin = true;
            RoomManager.JoinRoom(code);
        }

        // ---------------------------------------------------------------- phases

        private static void ApplyPhase()
        {
            bool inRoom = RoomManager.Active;
            bool busy = RoomManager.Busy || _awaitingJoin;
            bool entering = _entering && !inRoom && !busy;
            bool idle = !inRoom && !busy && !entering;

            // The game's own banner is only present in the idle phase; every other phase shows ours
            // in its place.
            if (_original != null && _original.activeSelf != idle) _original.SetActive(idle);
            Show(_banner, !idle);
            Show(_create, idle);
            Show(_join, idle);
            Show(_cancel, entering);
            Show(_exit, inRoom);

            // Label on the first line, code on the second and never broken at its dash.
            if (inRoom)
            {
                _banner.Label.text = (RoomManager.IsHost ? "room" : "in room") + "\n<nobr>" + RoomManager.Pretty(RoomManager.Code) + "</nobr>";
                _banner.Interactive = true;
            }
            else if (busy)
            {
                _banner.Label.text = RoomManager.BusyLabel + "...";
                _banner.Interactive = false;
            }
            else if (entering)
            {
                string typed = _entry.PadRight(RoomManager.CodeLength, _placeholder);
                _banner.Label.text = "code\n<nobr>" + typed.Substring(0, 3) + "-" + typed.Substring(3) + "</nobr>";
                _banner.Interactive = false;
            }

            if (_hint != null) _hint.text = HintText(idle, entering, busy, inRoom);
        }

        private static string HintText(bool idle, bool entering, bool busy, bool inRoom)
        {
            string status = RoomManager.Status ?? "";
            if (_copiedFlash > 0f) return "code copied to the clipboard";
            if (inRoom)
            {
                int n = RoomManager.MemberCount(), max = RoomManager.MaxMembers();
                string who = n + " of " + max + " players here";
                return RoomManager.IsHost
                    ? who + " - share the code, anyone can join with it"
                    : who + " - the host starts the game";
            }
            if (busy) return status.Length > 0 ? status : "looking for the room...";
            if (entering) return status.Length > 0 ? status : "type the 6 letters  -  Ctrl+V pastes, Delete clears";
            return status.Length > 0 ? status : "rooms: play with anyone by code, no friends list needed";
        }

        private static void Show(RoomButton b, bool on)
        {
            if (b == null) return;
            if (b.gameObject.activeSelf != on) b.gameObject.SetActive(on);
        }

        // ---------------------------------------------------------------- clicks

        private static void OnCreateClicked()
        {
            _entering = false;
            RoomManager.CreateRoom(freshCode: true);
        }

        private static void OnJoinClicked()
        {
            _entering = true;
            _entry = "";
            RoomManager.Status = "";
        }

        private static void OnExitClicked()
        {
            RoomManager.LeaveRoom();
            _entering = false;
        }

        private static void OnCancelClicked()
        {
            _entering = false;
            _entry = "";
            RoomManager.Status = "";
        }

        private static void OnBannerClicked()
        {
            if (!RoomManager.Active) return;
            if (RoomManager.CopyToClipboard(RoomManager.Code)) _copiedFlash = 2f;
        }

    }

    /// <summary>
    /// Hover/click behaviour for a cloned banner, mirroring what CharacterSelectHandler_online does
    /// for the originals every frame: border blue -> orange and text dark-blue -> white on hover.
    /// </summary>
    internal class RoomButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
    {
        internal Image Border;
        internal TextMeshProUGUI Label;
        internal Action OnClick;
        internal Vector2 Target;
        internal Color Blue, DarkBlue, Orange;
        internal float FadeSpeed = 10f;
        internal bool Interactive = true;

        private bool _hovering;
        private float _t;

        public void OnPointerEnter(PointerEventData e) { _hovering = true; }
        public void OnPointerExit(PointerEventData e) { _hovering = false; }
        public void OnPointerClick(PointerEventData e)
        {
            if (!Interactive) return;
            try { AudioManager.Get()?.Play("accept"); } catch { }
            try { OnClick?.Invoke(); } catch (Exception ex) { Plugin.Log.LogWarning("[Rooms] button: " + ex.Message); }
        }

        private void OnDisable() { _hovering = false; _t = 0f; }

        private void Update()
        {
            bool hot = _hovering && Interactive;
            _t = Mathf.Clamp01(_t + (hot ? 1f : -1f) * Time.deltaTime * FadeSpeed);
            if (Border != null) Border.color = Color.Lerp(Blue, Orange, _t);
            if (Label != null) Label.color = Color.Lerp(DarkBlue, Color.white, _t);
        }
    }
}
