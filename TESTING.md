# Testing BoplFix

## A) LAN / direct-P2P fix (needs 2 PCs)

Confirms two PCs on the same network connect **directly** (~1-5 ms) instead of via a distant Steam
relay (~250 ms).

> **Both players must install the mod.** Direct (ICE) connections require *both* peers to offer
> their LAN address; with only one side modded, Steam still falls back to the relay.
>
> The two PCs must use **different Steam accounts**, both owning Bopl Battle (the free demo also works
> for a quick test).

### Install (BOTH PCs)
- **Easiest:** extract `BoplFix-v1.3.0.zip` into the game folder (the one with `BoplBattle.exe`).
  Right-click *Bopl Battle -> Manage -> Browse local files* to find it. Launch once.
- **If you already have BepInEx:** drop `BoplFix.dll` into `BepInEx\plugins\`.

### Run
1. Both players launch Bopl Battle.
2. One hosts a private lobby; invite the other (Steam friends) and join.
3. Start an online match and play a round.

### Confirm it worked

**Easiest - the in-game overlay:** press **F8** during the lobby or a match. The top-left overlay shows
each peer and **DIRECT (LAN)** in green (with ~1-5 ms) or **RELAY** in yellow (with ~100-250 ms). Green =
fixed. (Note: a connection often starts on RELAY and flips to DIRECT a few seconds after ICE finishes
negotiating, so give it a moment at the start of a match.)

**Or via the log** (more detail) - first set `VerboseLogging = true` in
`BepInEx\config\com.boplfix.cfg` (logging is off by default), then open
`...\Bopl Battle\BepInEx\LogOutput.log` on either PC (updates live).

1. **ICE engine installed + fix loaded** - near the top:
   ```
   Enabled direct LAN play: copied steamwebrtc64.dll into the game folder ...
   Direct P2P (ICE) ENABLED globally. P2P_Transport_ICE_Enable readback = 0x7FFFFFFF
   ```
   (If `steamwebrtc64.dll` was already in the game folder, the first line is skipped - that's fine.)
2. **No ICE failure** - during a match you should **not** see `Failed to load steamwebrtc64.dll` or
   `No ICE session factory`. Those were the original bug: without Steam's ICE engine, every connection
   falls back to the relay.
3. **Connection is direct** - once in a match, the `[Route]` blocks (every few seconds) should show:
   - ping **~1-5 ms** (was ~250 ms)
   - **no** `Remote host is in data center '...'` line - that line means the route is relayed; a direct
     route instead shows the peer's address (ideally a **local IP**, `192.168.x.x` / `10.x.x.x`).
4. **The feel** - no more rubber-banding/stutter; movement is crisp.

If it still relays: confirm **both** PCs show the "ENABLED globally" line and **no** `Failed to load
steamwebrtc64.dll`, then send both the `[Route]` and `[Steam:...]` lines.

When you're done, set `VerboseLogging = false` again for quiet normal play. (The fix stays on.)

---

## B) Rooms (needs 2 PCs)

Confirms two players who are **not Steam friends** can reach each other with a share code, and that
nobody else can.

> Both PCs need the mod. The two Steam accounts do **not** need to be friends - that's the point.

Both PCs: **Play -> Play Online**. The room buttons sit under **Find Players**.

1. **PC 1:** click **Create Room**. The Find Players banner becomes `ROOM KJT-DEK`, the line under the
   buttons says the code was copied, and **Exit Room** appears. Log: `[Rooms] hosting room KJT-DEK ...`.
2. **PC 2:** click **Join Room**, type the 6 letters (`Ctrl+V` if you can paste it across). The sixth
   letter starts the search; the banner should become `IN ROOM KJT-DEK` and PC 1's player box should
   appear in your lobby within a couple of seconds. Typing must **not** drop you into a character slot.
3. **PC 1:** PC 2's box appears; the line under the buttons reads `2 of 4 players here`. Log:
   `[Rooms] '<name>' presented the room code.` (that line is the guard accepting them).
4. Both: take a slot and start a match as usual. Press **F8** to check the route while you're in there.
5. **Wrong code:** on PC 2, click **Exit Room**, then **Join Room** and type a code you made up. It must
   say *"no room ... - check the code"* under the buttons and leave you in the entry, ready to retype.
6. **Close the room:** on PC 1, click **Exit Room**. PC 2 should drop back to the idle buttons within a
   second or two.

Things worth watching for during a longer session: after a match ends and everyone is back in the
menus, the room should still accept a new joiner (the mod re-publishes the room every few seconds
because the game keeps resetting the lobby to friends-only), and nobody you didn't invite should ever
appear in the player list.

---

## C) Keybinding persistence (1 PC, keyboard)

1. Launch, go to local/online play and join character-select with **keyboard/mouse**.
2. Use the **rebind keys** option and set your controls to something non-default (e.g. swap jump).
3. Fully **quit** the game and relaunch.
4. Join character-select again and start a match - your custom keys should be in effect immediately,
   without re-binding.

The log shows `Saved custom keyboard/mouse keybindings: ...` when you finish a rebind, and
`Applied saved keyboard/mouse keybindings for player N.` at the start of the next match.

> Scope: keyboard/mouse only. Gamepad binds aren't persisted (controller device IDs are unstable
> across reconnects). Set `SaveKeybindings = false` in the config to disable.

---

## D) Default powerup persistence (1 PC)

1. In character-select, choose abilities/powerups different from the defaults, then ready up / play.
2. Quit and relaunch.
3. Join character-select again - your previously chosen abilities should already be selected.

Set `SaveDefaultPowerups = false` in the config to disable.

> If the game's ability list/order ever changes in a future update, a saved index could map to a
> different ability; just re-pick once and it re-saves.

---

## E) Desync correction

**Automatically, on one PC:** [tests/bench](tests/bench/README.md) runs several copies of the game against each other and
can disturb one of them on purpose (`--fault move,score,kill,platform,drift,speed,rng`). Without a fault, a run must end with
`ALWAYS IN SYNC` and no corrections; with one, every round must end with `final score same`.

**With 2 PCs:** press **F8** in an online match. `sync: OK` means that the two agree. With a different version of another mod
on each PC, the lobby shows a warning, and the overlay counts the corrections.

---

## F) Mods screen (1 PC)

1. The main menu has a **mods** entry, and the bottom right corner lists the mods that are running.
2. Open it, switch a mod off (not BoplFix, which stays on), and click **restart the game**: the game closes and comes back,
   and the mod is "off" in the corner.
3. Switch it on again the same way.
