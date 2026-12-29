# Bopl Battle Fixes (BoplFix)

An unofficial [BepInEx](https://github.com/BepInEx/BepInEx) mod for **Bopl Battle** that restores
fast **direct LAN / peer-to-peer** play and adds a few quality-of-life fixes.

> **TL;DR:** Online matches - even two PCs in the same room - get forced through a distant Steam relay,
> causing a constant ~250 ms ping and rubber-banding. This mod makes the game connect **directly**, so a
> LAN game drops back to ~1 ms. It also adds **rooms** to the online lobby (share a 6-character code and
> play with anyone, no Steam friendship and no server needed), **corrects desyncs** (scores and positions that no
> longer agree, usually because of another mod), shows your **mods** in the main menu, where you can switch them on and off, and
> remembers your **keybindings** and **default powerups** between launches.

![The mods screen: every mod with a switch, its version and its state](docs/screenshots/mods-screen.jpg)

---

## Features

| Fix | What it does |
| --- | --- |
| **Direct LAN / P2P** | Restores direct (ICE) connections instead of relay-only, so peers on the same network connect directly (~1 ms instead of ~250 ms). The Steam relay stays as a fallback for normal internet play. |
| **Rooms** | **Create Room** / **Join Room** buttons in the online lobby. Open a room, get a short share code; whoever types it joins you, without being on your Steam friends list and without any server. See [Rooms](#rooms). |
| **Desync correction** | When the players' screens no longer agree (typically because of another mod), puts scores, positions, cooldowns and platforms right again, within a fraction of a second. Does nothing as long as everybody agrees. See [Desync correction](#desync-correction). |
| **Mods screen** | A **mods** entry in the main menu: every installed mod with its version, and a switch to turn it on or off. The mods that are running are also listed in the bottom right corner. See [Mods screen](#mods-screen). |
| **Different mods warning** | Says in the online lobby when another player doesn't have the same mods, or not the same version of one: the usual reason for a desync. |
| **Keybinding memory** | Remembers your custom **keyboard/mouse** keybindings across launches (the game normally forgets them every time). |
| **Default powerup memory** | Remembers your last chosen abilities/powerups and pre-selects them next launch. |
| **In-game net overlay** | Press **F8** in an online match to show each peer's live ping and whether the connection is **DIRECT (LAN)** or via **RELAY** - so you can see the fix working. Also whether the match is in sync, and how often it was corrected. |

Everything is toggleable in the config file, and all logging is **off by default**.

Want to change the rules (player size, speed, gravity, ability recharge) or play with more than 4? That is
[BoplUnbound](https://github.com/mayerwin/BoplUnbound), made to go with this mod.

---

## Rooms

Vanilla Bopl Battle has exactly two ways into an online game. One is a **Steam invite**: the main menu's
*Invite Friend* button just opens the Steam friends overlay (`SteamFriends.OpenOverlay("friends")`) and
you send the invite from there, against the lobby the game quietly created at startup - which is why it
never looks like an in-game invite screen, and why it only reaches people on your friends list. The other
is the **Find Players** matchmaking button, which pairs you with whoever happens to be searching at that
moment. There is no way to say *"play with this specific person"* unless they are on your friends list.

Rooms are that missing third option, with **no server anywhere** and nothing to sign up for.

The buttons live in the online lobby (**Play -> Play Online**), right under **Find Players**:

![An open room: its code on the banner, two players have joined](docs/screenshots/room.jpg)

**Host:** click **Create Room**. The *Find Players* banner becomes **ROOM KJT-DEK**, the code is already
on your clipboard, and an **Exit Room** button appears. Send the code to whoever you want to play with;
clicking the banner copies it again. The line underneath counts the players in the room, `2 of 4`.

**Join:** click **Join Room**, then type the code (or **Ctrl+V** to paste it). The sixth letter joins you
- no Enter needed. The banner becomes **IN ROOM KJT-DEK** and you take a slot as usual. A wrong code says
so under the buttons and lets you type again; **Delete** clears, **Cancel** backs out.

Codes are **6 letters, no digits**, and not case sensitive, so you can read one out as "all letters" with
nothing to mistake for a number (the game's font draws `Z` and `2` almost identically). `I`, `O` and `L`
are left out because they read as `1` and `0` in that font, and `W` and `S` because those keys steer a
keyboard player's character box in the screen where you type the code. That leaves 21 letters, so about
86 million codes.

**Two rooms can't end up sharing a code.** Nothing coordinates the hosts, so before publishing yours the
mod asks Steam whether that code is already in use and draws another if it is. If two hosts somehow claim
one in the same instant, a joiner who finds both refuses rather than guessing, and tells you to ask for a
new code - guessing would drop you into a stranger's game, and their room would accept you, because the
code really does match.

### How it works, and why no server is needed

Steam's own matchmaking backend does the lookup. When you open a room your Steam lobby is published with a
**hash** of the code attached; a joiner hashes the code they were given and asks Steam for the one lobby
carrying that hash. A wrong or unknown code simply finds nothing: there is no room to connect to, and no
server of ours in the middle. The code itself is only published *inside* the lobby, never in Steam's
searchable index, so nobody can scrape a list of working codes.

A room lobby has to be public for that search to reach it, which in principle also puts it in front of
someone else's matchmaking sweep. Four guards keep the room private in practice: the lobby is tagged so it
fails the game's close-range matchmaking filter; lobby-merge requests are ignored while a room is active;
the **Find Players** button is disabled while your own room is open (it would set the lobby back to
friends-only and strand everyone holding the code); and anyone in the room who neither arrived with the
code nor is a Steam friend is removed a few seconds later (turn that off with
`KickUninvitedPlayers = false`).

That last one can't be instant, and the reason is worth stating: Steam gives a joiner no way to present
anything *before* they are in the lobby, so "arrived without the code" and "hasn't answered yet" look
identical for one network round trip, and only the absence of an answer separates them. Absence is only
observable by waiting. So the wait is made as short as that round trip allows rather than padded: the
joiner publishes the moment it enters (`OnLobbyEntered`), the host accepts the moment Steam delivers it
(`OnLobbyMemberDataChanged`), and the clock starts at the real join instant (`OnLobbyMemberJoined`) - all
events, no polling. The remaining deadline is only a backstop for someone who never answers at all.

One honest limit: Steam has no host-side eject for lobby members, so a kick is a request the other
client honours (the game's own kick button works the same way). It removes the accidental visitor, which
is the case that actually happens; it is not armour against someone who modified their game to ignore it.

Both players need BoplFix installed. Steam invites keep working exactly as before while a room is open.

---

## Mods screen

**mods** in the main menu (or a click on the list in the bottom right corner) shows every mod in `BepInEx\plugins`: its
name, version, file, and whether it is running. It works with the mouse, the keyboard and a gamepad.

![The main menu with its mods entry, and the list of running mods in the corner](docs/screenshots/main-menu.jpg)

- **Switching a mod on or off** counts from the next start of the game, because a running mod can't be taken out safely.
  **Restart the game** does that at once.
- **A mod that isn't running although it is on** says why: another mod it needs is missing or off, there is a second copy of
  it, or it failed to start.
- Switching off only renames the file, `SomeMod.dll` to `SomeMod.dll.disabled`, so it can be undone by hand too. Its
  settings stay.
- Online, every player needs the same mods. The game's own **Find Players** wants no mods at all.

---

## Desync correction

Bopl Battle only sends button presses. Every PC works out the whole match from them by itself, and nothing ever
checks that they come to the same result. The game itself is careful about that. A mod that isn't, or two different
builds of the same mod, makes two PCs drift apart, for good: slimes stand elsewhere, somebody dies on one screen only,
and the scores part ways.

With BoplFix on both sides:

1. Four times a second, the host of the lobby sends a fingerprint of the match (24 bytes). Every other PC compares it
   with its own fingerprint of the same moment.
2. **If they match, that's all.** Nothing is changed, delayed or waited for.
3. If they don't, that PC asks the host for the full picture: scores, who is alive, positions and speeds, cooldowns,
   platforms, the random number generator. It puts it in place at exactly the moment it was taken. From there on, both
   simulate the same match again.

The correction is visible as a slime jumping to where it is on the host's screen, and costs that PC a few very short
waits. If the other mod keeps disturbing the match, the corrections go on for as long as it does.

What it can't do: objects made by another mod (its bullets, its effects) aren't part of the picture, only what they do to
players and platforms. The real cure is the same version of the same mods on every PC, and that is what the **warning in
the lobby** is for.

![The lobby warns: two players don't have the same mods](docs/screenshots/different-mods.jpg)

The host needs BoplFix, and so does every player to be corrected. A player without it plays on as before.

---

## Why LAN was broken (root cause)

Bopl Battle uses Steam's modern `SteamNetworkingSockets` P2P API (`CreateRelaySocket` / `ConnectRelay`).
For two peers to connect **directly**, Steam uses **ICE** (the same NAT-traversal tech as WebRTC), and ICE
is implemented in a separate native library, **`steamwebrtc64.dll`**. Three things were wrong:

1. **The ICE engine couldn't even load.** Bopl never shipped `steamwebrtc64.dll` next to its own
   `steam_api64.dll`, and Steam doesn't add its own install folder to the game's DLL search path. So
   Steam's networking failed to load the engine (`ICE failed: Failed to load steamwebrtc64.dll` /
   `No ICE session factory`) and **every** connection - including same-room LAN - silently fell back to a
   Steam Datagram Relay server (`Remote host is in data center 'lax'`, ~228 ms). **No amount of config can
   fix this**, which is why it looks unfixable: there is no engine to do direct connections with.
2. **ICE wasn't enabled.** Even with the engine present, the game never sets `P2P_Transport_ICE_Enable`,
   and on Steam the default is relay-only (IP addresses aren't shared between peers - an anti-DoS measure).
3. **No STUN server list.** Valve's docs note *"if you set this to an empty string, NAT piercing will not
   be attempted"*, and it's empty by default, so ICE never gathers candidate addresses.

The mod fixes all three: it **copies `steamwebrtc64.dll` from your Steam client into the game folder** (so
the engine loads), then sets `P2P_Transport_ICE_Enable = All` and a `P2P_STUN_ServerList`. The game's last
build is from mid-2025, so the regression was triggered by a Steam-side change, not a game patch.

This is purely a *transport* change - packet contents are identical, so it **cannot** cause desyncs in the
game's lockstep netcode. The STUN servers are only used to *discover* addresses; actual LAN traffic stays
on the LAN.

---

## Requirements

- Bopl Battle (Steam) on Windows (64-bit), launched through Steam at least once (so `steamwebrtc64.dll`
  exists in your Steam client folder - the mod copies it from there).
- For the **LAN fix** and for **rooms**, *both* players must install the mod - direct (ICE) connections
  require both peers to have a working ICE engine and to offer their addresses, and a room code is only
  understood by a modded client. (The other fixes are local and don't require the other player to have
  the mod.)
- Two different Steam accounts (you can't run one account on two PCs at once).

---

## Install

Do this on **BOTH PCs** for the LAN fix. Pick whichever option you like - all three install the same thing.

### Option 1 - installer (easiest)
Download and run **`BoplFix-Installer.exe`** (~0.8 MB). It finds your Bopl Battle install automatically,
plus the free **Bopl Battle Demo** if you have it, and installs into each, asks you to confirm first. If a
copy sits in a protected folder (e.g. *Program Files*, where the Demo usually lives) it automatically
requests administrator rights (UAC). Close the game first if it's open.

> It uses Windows' built-in PowerShell, so there's nothing else to install. Being unsigned, Windows
> SmartScreen may show *"Windows protected your PC"* - click **More info -> Run anyway**. If your
> antivirus is strict about self-extracting installers, just use Option 2 instead (same mod).

### Option 2 - one-click bundle (no installer)
1. Close Bopl Battle.
2. Open the game folder: in Steam, right-click **Bopl Battle -> Manage -> Browse local files**
   (the folder containing `BoplBattle.exe`).
3. Extract everything from **`BoplFix-v1.3.0.zip`** into that folder. When done, `winhttp.dll` and a
   `BepInEx` folder sit next to `BoplBattle.exe`.
4. Launch the game once. Done.

### Option 3 - just the plugin (if you already have BepInEx 5 x64)
Drop **`BoplFix.dll`** into `BepInEx\plugins\`.

> The three downloads are the same mod in different wrappers: the **installer** does it for you, the
> **zip** is the mod plus the BepInEx loader to extract manually, and the **dll** is only the mod (for
> people who already run BepInEx).

The mod copies `steamwebrtc64.dll` into the game folder automatically on first launch - you don't need to
find or copy any DLL yourself.

---

## Uninstall

**Easiest:** run **`BoplFix-Installer.exe`** again. When it detects the mod is already installed it asks
*Reinstall / **Uninstall** / Cancel* - choose **Uninstall**. It removes the mod, and if BoplFix was your
only BepInEx mod it removes the BepInEx loader too, returning the game to vanilla. If you have **other
BepInEx mods** (even ones tucked in their own subfolder), it leaves BepInEx and those mods alone, and only
does a full vanilla reset if you explicitly confirm. (It auto-elevates if the folder needs admin rights.)

**Manually:** delete `BepInEx\plugins\BoplFix.dll` (and `BepInEx\config\com.boplfix.cfg`). To
remove the loader entirely as well, also delete the `BepInEx` folder, `winhttp.dll`, `doorstop_config.ini`
and `.doorstop_version` from the game folder - but only if you have no other BepInEx mods. (Leaving the
copied `steamwebrtc64.dll` behind is harmless - it just lets Steam do direct connections.)

---

## Configuration

After the first launch, settings are at `BepInEx\config\com.boplfix.cfg`:

```ini
[Netcode]
EnableDirectP2P = true        # the LAN fix (copy ICE engine + enable ICE)
PreferDirectOverRelay = true  # bias toward the fast direct route
StunServerList = stun.l.google.com:19302,stun1.l.google.com:19302  # activates ICE candidate gathering

[Rooms]
EnableRooms = true            # Create Room / Join Room buttons in the online lobby
KickUninvitedPlayers = true   # while hosting, remove anyone who didn't arrive with the code

[Sync]
FixDesyncs = true             # compare with the host four times a second, correct when they differ
WarnDifferentMods = true      # say in the lobby when somebody has other mods, or other versions

[QualityOfLife]
SaveKeybindings = true        # remember keyboard/mouse binds
SaveDefaultPowerups = true    # remember chosen abilities

[Mods]
MenuEntry = true              # "mods" in the main menu
ListInCorner = true           # the mods that are running, in the bottom right corner of the main menu

[Diagnostics]
ShowNetOverlay = false        # in-game ping + DIRECT/RELAY + sync overlay; press F8 in a match to toggle
VerboseLogging = false        # troubleshooting only - see below
```

### Enabling verbose logging (troubleshooting)

Logging is **off by default** for clean, quiet play. If a direct connection isn't forming and you want to
see why, set:

```ini
[Diagnostics]
VerboseLogging = true
```

Relaunch, reproduce the match, then read `BepInEx\LogOutput.log`. With it on, the mod writes the full
Steam ICE/relay negotiation plus a per-peer `[Route]` block (ping + route) every few seconds, which shows
exactly whether the connection went DIRECT or via RELAY and why. Set it back to `false` for normal play -
**the LAN fix itself is always on regardless of this setting.**

---

## Verifying the LAN fix

See [TESTING.md](TESTING.md) for the full 2-PC procedure and which log lines confirm a direct connection.
The quickest check: press **F8** during an online match and look for **DIRECT (LAN)** with a low ping.

---

## Build from source

Requires the .NET SDK. References resolve against your local game install.

```powershell
# default game path is D:\SteamLibrary\steamapps\common\Bopl Battle
dotnet build src/BoplFix/BoplFix.csproj -c Release

# different install location:
dotnet build src/BoplFix/BoplFix.csproj -c Release -p:GameDir="C:\Program Files (x86)\Steam\steamapps\common\Bopl Battle"
```

The output `BoplFix.dll` lands in `src/BoplFix/bin/Release/`. On Windows, **`build.ps1`** produces all
three release artifacts in `dist/`: the plugin DLL, the one-click bundle zip, and the installer `.exe`
(built with the built-in IExpress, wrapping `installer/install.ps1` + the bundle - ~0.8 MB).

The mod targets `netstandard2.1` and references BepInEx, 0Harmony, and the game's
`Assembly-CSharp` / `Facepunch.Steamworks.Win64` / `UnityEngine` / `Unity.InputSystem` assemblies.

---

## How it works (technical)

- **LAN fix** - In `Awake`, `EnsureWebRtcDll()` copies `steamwebrtc64.dll` from the Steam client
  (located via `HKCU\Software\Valve\Steam\SteamPath`, with `%ProgramFiles%` fallbacks) into the game
  folder if it isn't already there, so Steam's networking can load the ICE engine. Then a Harmony postfix
  on `Steamworks.SteamClient.Init` sets the global config values `P2P_Transport_ICE_Enable = 0x7fffffff`,
  `P2P_Transport_ICE_Penalty = 0`, and `P2P_STUN_ServerList` via the Facepunch wrapper.
- **Rooms** - The host's Steam lobby gets `SetPublic()` plus a `bfroom` key holding a truncated SHA-1 of
  the code; the joiner runs a `SteamMatchmaking.LobbyList` query filtered on that same hash
  (`FilterDistanceWorldwide`), joins the lobby it returns, and takes over from the game's own join path
  (assigning `currentLobby` and invoking `OnLobbyEnteredCallback` so the P2P connections get built).
  The plaintext code lives in `bfcode`, which only lobby members can read; a joiner echoes it back as
  lobby *member* data, which is how the host distinguishes a room member from a stranger. The tags are
  re-published every few seconds because the game resets the lobby to friends-only around matches. The
  buttons are clones of the game's own *Find Players* banner (same sprite, font and hover colours) built
  in a postfix on `CharacterSelectHandler_online.Start`, with `CallOnHover`/`LocalizedText` stripped and
  a small pointer handler of ours attached.
- **Desync correction** - `GameSnapshot` writes the state of the match as the game's own fixed-point numbers, so two PCs
  in sync write identical bytes; `DesyncGuard` compares hashes of them every 15 ticks and puts the host's snapshot in
  place when they differ, holding the simulation at that tick until it is in, the way the game holds it when button
  presses are late. `PeerLink` carries it over the game's own connections, in messages of sizes the game ignores, and only
  to players who said they have BoplFix.
- **Keybindings** - Saved as `InputControl.path` strings (PlayerPrefs) when a rebind completes
  (`KeyBindButton.UpdateKeybind`), and re-applied for keyboard players in `InputUpdater.Init` if they
  haven't rebound this session.
- **Powerups** - The chosen ability index is saved (`SelectAbility.UpdatePlayerInit`) and pre-selected
  when a player freshly joins character-select (`CharacterSelectBox.OnEnterSelect`).
- **Mods screen** - `ModList` reads names and versions from the files with Mono.Cecil, without running anything of a mod
  that is off, and compares them with what BepInEx loaded. The menu entry is a clone of the game's *Settings* button, added
  in a postfix on `MainMenu.Awake`, before the menu reads its items. For a restart the game starts itself again while it
  quits; the new one waits for the old one to be gone. The game's version label is never touched, because the lobby compares
  it between players.
- **Overlay** - It reads each peer's `Connection.DetailedStatus()` to classify the route
  (a "data center" line = RELAY; a private IP = DIRECT/LAN).

Per-frame work (overlay, F8, route logging) is driven from a Harmony hook on `SteamManager.Update`,
because this game never ticks a BepInEx plugin's own `Update()`/`OnGUI()`. The LAN-fix patch is applied
first and in isolation, so a failure in any other patch can never disable it.

---

## Compatibility & safety

- Does not modify any game files; it's a standard BepInEx plugin. The mods screen only renames files in `BepInEx\plugins`,
  and only when you use a switch. (It does copy Valve's own
  `steamwebrtc64.dll` into the game folder to enable direct connections.)
- The LAN fix only changes how packets are *routed*, not their contents - safe for the deterministic
  lockstep netcode (no desyncs).
- Desync correction only ever changes a PC whose match already differs from the host's. If it runs into an error, it
  switches itself off and the match goes on.
- Keybindings and powerup defaults are local UI state and are never sent over the network.

---

## Disclaimer

Unofficial and not affiliated with or endorsed by the developer of Bopl Battle. Provided as-is under
the MIT License (see [LICENSE](LICENSE)). It only contains original mod code - no game files. The pictures show the game with
the mod; the other mods and the player names in them are examples.
