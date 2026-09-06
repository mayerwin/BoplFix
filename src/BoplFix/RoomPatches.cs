using System;
using HarmonyLib;

namespace BoplLanFix
{
    /// <summary>
    /// A room lobby has to be public for Steam's matchmaking backend to return it to someone who
    /// searches by code. That also makes it reachable by the game's "Find Players" sweep, and a
    /// player whose sweep lands on us sends "joinLobby:&lt;their lobby&gt;" over lobby chat to pull the
    /// whole lobby into THEIR game - which would drag every room member out of the room. While a
    /// room is active we ignore those requests; the room's own members never send them.
    ///
    /// Everything else (kick messages in particular) is left alone.
    /// </summary>
    [HarmonyPatch(typeof(SteamManager), "OnChatMessageCallback")]
    internal static class SteamManager_ChatMessage_Patch
    {
        private static bool Prefix(string msg)
        {
            try
            {
                if (!RoomManager.Active) return true;
                if (msg != null && msg.StartsWith("joinLobby:", StringComparison.Ordinal))
                {
                    Plugin.Log.LogInfo("[Rooms] ignored a lobby-merge request while in a room.");
                    return false;
                }
            }
            catch { }
            return true;
        }
    }

    /// <summary>
    /// "Find Players" and a room cannot both own the lobby. Matchmaking sets the lobby back to
    /// friends-only and will happily move you into a stranger's lobby or pull strangers into yours -
    /// either way the room is gone and everyone holding the code is stranded. So while a room is
    /// open the button does nothing but say so.
    ///
    /// The game *intends* to keep modded clients out of matchmaking (CheckForMods, and
    /// SteamManager.UpdateLobbyPublicFlag ejecting you with "please disable your mods"), but that
    /// check never fires here: it looks up a GameObject named "BepInEx_Manager", and no such object
    /// exists at runtime in this game - the object that hosted our plugin is already gone by the time
    /// the menus load, which is also why this mod drives its per-frame work off SteamManager.Update
    /// instead of its own Update(). Measured: GameObject.Find("BepInEx_Manager") is null and
    /// hasMods stays false. So matchmaking really is available to us, and really can clobber a room.
    /// </summary>
    /// <summary>Builds the room buttons once the online character-select screen exists.</summary>
    [HarmonyPatch(typeof(CharacterSelectHandler_online), "Start")]
    internal static class CharacterSelect_Start_Patch
    {
        private static void Postfix(CharacterSelectHandler_online __instance)
        {
            LobbyRoomUI.Build(__instance);
        }
    }

    /// <summary>Drives the room buttons every frame the screen is alive.</summary>
    [HarmonyPatch(typeof(CharacterSelectHandler_online), "Update")]
    internal static class CharacterSelect_Update_Patch
    {
        private static void Postfix()
        {
            LobbyRoomUI.Tick();
        }
    }

    /// <summary>
    /// Stops the first letter of a room code from dragging you into a character slot.
    ///
    /// CharSelectClickToJoin.LateUpdate claims the empty slot for keyboard+mouse the moment
    /// `anyKey` is pressed (anything but Escape), which is how you join without clicking. That is
    /// exactly what typing a code looks like, so while the code entry is open this stands the
    /// handler down. It is off again as soon as the code is submitted or cancelled, and the pause
    /// only costs a keyboard/gamepad player the ability to join during those few seconds.
    /// </summary>
    [HarmonyPatch(typeof(CharSelectClickToJoin), "LateUpdate")]
    internal static class CharSelectClickToJoin_LateUpdate_Patch
    {
        private static bool Prefix()
        {
            try { return !LobbyRoomUI.EntryOpen; }
            catch { return true; }
        }
    }

    /// <summary>Slides the room buttons out together with the game's own banners when backing out.</summary>
    [HarmonyPatch(typeof(AnimateInOutUI), nameof(AnimateInOutUI.AnimateOut))]
    internal static class AnimateInOutUI_AnimateOut_Patch
    {
        private static void Postfix(AnimateInOutUI __instance)
        {
            LobbyRoomUI.OnOriginalAnimatingOut(__instance);
        }
    }

    [HarmonyPatch(typeof(CharacterSelectHandler_online), nameof(CharacterSelectHandler_online.TryFindPlayers))]
    internal static class CharacterSelect_TryFindPlayers_Patch
    {
        private static bool Prefix()
        {
            try
            {
                if (!RoomManager.Active) return true;
                RoomManager.Status = "exit the room first to use Find Players";
                Plugin.Log.LogInfo("[Rooms] blocked Find Players: a room is open.");
                return false;
            }
            catch { return true; }
        }
    }
}
