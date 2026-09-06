using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using HarmonyLib;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace BoplLanFix
{
    /// <summary>
    /// ROOMS: play with a specific person you are not Steam friends with, without a server.
    ///
    /// Vanilla Bopl Battle gives you exactly two ways into an online game: a Steam invite, which
    /// needs you to be friends already, or the "Find Players" matchmaking button, which pairs you
    /// with whoever happens to be searching. There is no way to say "play with THIS person" unless
    /// they are on your friends list. A room is that missing third option.
    ///
    /// A room fixes that with no server of our own. The host's Steam lobby is made public and tagged
    /// with a hash of a short share code; a joiner turns the code they were given into the same hash
    /// and asks Steam's matchmaking backend for the one lobby carrying it. Steam does the filtering,
    /// so a wrong or unknown code simply finds nothing - there is nothing to connect to and nothing
    /// for us to run. The plaintext code is only ever published INSIDE the lobby, never in the
    /// searchable index, so browsing public lobbies doesn't hand out working codes.
    ///
    /// Because the lobby has to be public to be searchable at all, someone else's matchmaking sweep
    /// could in principle stumble onto it. Two guards handle that: the lobby is tagged "oldLobby" so
    /// it fails the game's close-range matchmaking filter, and any member who neither presents the
    /// room code (which only a modded client does) nor is a Steam friend is kicked after a short
    /// grace period. See RoomPatches for the other two guards (lobby-merge requests, and the
    /// Find Players button, which would drag the room back into matchmaking).
    /// </summary>
    internal static class RoomManager
    {
        // Lobby data keys. "bfroom" is the searchable one and holds only a hash; "bfcode" holds the
        // real code and is readable exclusively by members who are already inside the lobby.
        private const string KeyRoomHash = "bfroom";
        private const string KeyRoomCode = "bfcode";
        // Lobby MEMBER data: a joiner echoes the code back, which is how the host tells a real room
        // member (running the mod) from a stranger who wandered in through vanilla matchmaking.
        private const string MemberKeyPass = "bfpass";

        // Letters only, so a code can be read out as "all letters" with nothing to mistake for a
        // digit (the game's font renders Z and 2 almost identically). I, O and L are out because
        // they read as 1 and 0 in that font; W and S are out because they move a keyboard player's
        // character box in the lobby where the code gets typed. 21 letters, 85 million codes.
        private const string Alphabet = "ABCDEFGHJKMNPQRTUVXYZ";
        internal const int CodeLength = 6;

        private const float ReapplyInterval = 5f;   // re-publish the room tags (the game resets them)

        // Why a stranger isn't kicked on sight: Steam gives a joiner no way to present anything
        // BEFORE they are in the lobby (SetLobbyMemberData requires membership), so "arrived without
        // the code" and "hasn't answered yet" look identical for one round trip. Only the absence of
        // an answer distinguishes them, and absence is only observable by waiting.
        //
        // So the wait is made as short as the round trip allows instead of being padded: the joiner
        // publishes the moment it enters (OnLobbyEntered, not a poll), the host accepts the moment
        // Steam delivers it (OnLobbyMemberDataChanged, not a poll), and the clock starts at the real
        // join instant (OnLobbyMemberJoined). The deadline below is only the backstop for a member
        // who never answers at all.
        private const float KickGraceSeconds = 4f;

        internal static bool Active;      // a room is created or joined
        internal static bool IsHost;      // we own the room lobby
        internal static string Code = "";
        internal static string Status = "";
        internal static bool Busy;        // a Steam query/join is in flight
        internal static string BusyLabel = "working";   // shown on the banner while Busy

        internal static bool GuardEnabled = true;

        private static bool _pendingCreate;
        private static float _tickTimer;
        private static float _reapplyTimer;
        private static string _passPresented;
        private static readonly Dictionary<ulong, float> _firstSeen = new Dictionary<ulong, float>();
        private static readonly Dictionary<ulong, float> _lastKick = new Dictionary<ulong, float>();

        // ---------------------------------------------------------------- public actions

        /// <summary>Host a room on our own Steam lobby and put the share code on the clipboard.</summary>
        internal static async void CreateRoom(bool freshCode)
        {
            var mgr = SteamManager.instance;
            if (mgr == null || !SteamClient.IsValid) { Status = "Steam is not connected yet."; return; }
            if (Busy) return;

            if (!OwnsCurrentLobby(mgr))
            {
                // We're sitting in somebody else's lobby. Leave it; the game immediately creates a
                // fresh one for us, and Tick() finishes the room off once we own it.
                try { mgr.LeaveLobby(); } catch (Exception e) { Plugin.Log.LogWarning("[Rooms] LeaveLobby: " + e.Message); }
                Active = false; IsHost = false;
                _pendingCreate = true;
                Status = "leaving the current lobby...";
                return;
            }

            Busy = true;
            BusyLabel = "new room";
            Status = "picking a code...";
            try
            {
                string code = (freshCode || Normalize(Code).Length != CodeLength) ? GenerateCode() : Code;

                // Codes are drawn at random by each host with nothing coordinating them, so before
                // publishing we ask Steam whether anyone is already advertising this one. Without
                // this, two hosts sharing a code would silently send a joiner into the wrong room -
                // and the wrong host would accept them, because the code genuinely matches.
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    if (await CountRoomsWithCode(code) == 0) break;
                    Plugin.Log.LogInfo("[Rooms] code " + Pretty(code) + " is already in use; drawing another.");
                    code = GenerateCode();
                }

                if (!OwnsCurrentLobby(mgr)) { Status = "lobby changed while opening the room - try again"; return; }

                Code = code;
                Active = true;
                IsHost = true;
                _firstSeen.Clear();
                _lastKick.Clear();
                ApplyHostLobbySettings();
                CopyToClipboard(Code);
                Status = "";
                Plugin.Log.LogInfo("[Rooms] hosting room " + Pretty(Code) + " on lobby " + SafeLobbyId(mgr) + ".");
            }
            catch (Exception e)
            {
                Status = "could not open a room: " + e.Message;
                Plugin.Log.LogWarning("[Rooms] create failed: " + e);
            }
            finally { Busy = false; }
        }

        /// <summary>
        /// How many OTHER lobbies are currently advertising this code. Used to keep two hosts from
        /// handing out the same code, and to refuse a join that would be ambiguous.
        /// </summary>
        private static async Task<int> CountRoomsWithCode(string code)
        {
            try
            {
                Lobby[] hits = await SteamMatchmaking.LobbyList
                    .WithMaxResults(20)
                    .FilterDistanceWorldwide()
                    .WithKeyValue(KeyRoomHash, HashOf(code))
                    .RequestAsync();
                if (hits == null) return 0;
                ulong own = SafeLobbyIdValue(SteamManager.instance);
                int n = 0;
                foreach (var l in hits) if ((ulong)l.Id != own) n++;
                return n;
            }
            catch (Exception e)
            {
                // A failed lookup must not block room hosting; the odds it was hiding a clash are tiny.
                Plugin.Log.LogWarning("[Rooms] code availability check failed: " + e.Message);
                return 0;
            }
        }

        /// <summary>Find the lobby carrying this code and join it.</summary>
        internal static async void JoinRoom(string rawCode)
        {
            string code = Normalize(rawCode);
            if (code.Length != CodeLength) { Status = "A room code is " + CodeLength + " characters."; return; }
            if (Busy) return;
            var mgr = SteamManager.instance;
            if (mgr == null || !SteamClient.IsValid) { Status = "Steam is not connected yet."; return; }

            Busy = true;
            BusyLabel = "searching";
            Status = "looking for room " + Pretty(code) + "...";
            try
            {
                Lobby[] found = await SteamMatchmaking.LobbyList
                    .WithMaxResults(20)
                    .FilterDistanceWorldwide()          // a room is shared deliberately; don't filter by region
                    .WithKeyValue(KeyRoomHash, HashOf(code))
                    .RequestAsync();

                ulong ownId = SafeLobbyIdValue(mgr);
                Lobby target = default(Lobby);
                bool have = false;
                int matches = 0;
                if (found != null)
                {
                    for (int i = 0; i < found.Length; i++)
                    {
                        if ((ulong)found[i].Id == ownId) continue;
                        matches++;
                        if (!have) { target = found[i]; have = true; }
                    }
                }
                if (!have)
                {
                    Status = "no room " + Pretty(code) + " - check the code and that the host still has it open";
                    return;
                }
                if (matches > 1)
                {
                    // Hosts check a code is free before publishing, so this needs two of them to have
                    // drawn the same one within the same instant. Guessing which is meant would put
                    // someone in a stranger's game, so say so instead.
                    Status = "two rooms are using " + Pretty(code) + " - ask the host for a new code";
                    Plugin.Log.LogWarning("[Rooms] " + matches + " lobbies advertise " + Pretty(code) + "; refusing to guess.");
                    return;
                }

                SetGameJoiningFlag(true);
                RoomEnter result = await target.Join();
                SetGameJoiningFlag(false);
                if (result != RoomEnter.Success)
                {
                    Status = "Could not join room " + Pretty(code) + " (" + result + ").";
                    return;
                }

                // Mirror what the game's own JoinLobby does after a successful join.
                Lobby previous = mgr.currentLobby;
                mgr.currentLobby = target;
                if ((ulong)previous.Id != (ulong)target.Id) { try { previous.Leave(); } catch { } }
                try { mgr.RegisterAllInLobbyAsRecentlyPlayed(target); } catch { }

                Active = true;
                IsHost = false;
                Code = code;
                _passPresented = null;

                // The OnLobbyEntered callback is what builds the P2P connections to everyone already
                // in the lobby, but it only fires if currentLobby was already assigned when Steam
                // dispatched it - a race we'd otherwise lose. Running it ourselves is idempotent (it
                // closes and rebuilds the connection list), so it's safe either way.
                InvokeLobbyEntered(mgr, target);
                PresentPass(target, code);
                try { CharacterSelectHandler_online.SetTeamColor(target.MemberCount - 1); } catch { }

                Status = "joined room " + Pretty(code);
                Plugin.Log.LogInfo("[Rooms] joined room " + Pretty(code) + " (lobby " + (ulong)target.Id + ").");
            }
            catch (Exception e)
            {
                Status = "Join failed: " + e.Message;
                Plugin.Log.LogWarning("[Rooms] join failed: " + e);
            }
            finally
            {
                Busy = false;
                SetGameJoiningFlag(false);
            }
        }

        /// <summary>Close the room (host) or leave it (guest).</summary>
        internal static void LeaveRoom()
        {
            var mgr = SteamManager.instance;
            bool wasHost = IsHost;
            Active = false;
            IsHost = false;
            _pendingCreate = false;
            _passPresented = null;
            _firstSeen.Clear();
            _lastKick.Clear();

            if (mgr == null || !SteamClient.IsValid) { Status = "Room closed."; return; }
            try
            {
                if (wasHost && OwnsCurrentLobby(mgr))
                {
                    var lobby = mgr.currentLobby;
                    lobby.DeleteData(KeyRoomHash);
                    lobby.DeleteData(KeyRoomCode);
                    lobby.DeleteData("oldLobby");
                    lobby.SetFriendsOnly();
                    Status = "Room closed. Your lobby is friends-only again.";
                }
                else
                {
                    mgr.LeaveLobby();   // leaves the host's lobby and gives us a fresh private one
                    Status = "You left the room.";
                }
            }
            catch (Exception e)
            {
                Status = "Room closed (" + e.Message + ").";
            }
        }

        // ---------------------------------------------------------------- per-frame upkeep

        // ---------------------------------------------------------------- Steam lobby events
        //
        // Polling would add up to a second at each end of the handshake. These are the same
        // callbacks the game itself listens to, so they arrive as soon as Steam delivers them.

        private static bool _hooked;

        private static void EnsureHooks()
        {
            if (_hooked || !SteamClient.IsValid) return;
            SteamMatchmaking.OnLobbyEntered -= OnLobbyEntered;
            SteamMatchmaking.OnLobbyEntered += OnLobbyEntered;
            SteamMatchmaking.OnLobbyMemberJoined -= OnLobbyMemberJoined;
            SteamMatchmaking.OnLobbyMemberJoined += OnLobbyMemberJoined;
            SteamMatchmaking.OnLobbyMemberDataChanged -= OnLobbyMemberDataChanged;
            SteamMatchmaking.OnLobbyMemberDataChanged += OnLobbyMemberDataChanged;
            _hooked = true;
        }

        /// <summary>Guest: the instant we are inside a lobby, publish the room code it advertises.</summary>
        private static void OnLobbyEntered(Lobby lobby)
        {
            try
            {
                if (lobby.IsOwnedBy(SteamClient.SteamId)) return;
                string advertised = Normalize(SafeGetData(lobby, KeyRoomCode));
                if (advertised.Length != CodeLength) return;
                Active = true;
                IsHost = false;
                Code = advertised;
                PresentPass(lobby, advertised);
            }
            catch (Exception e) { Plugin.Log.LogDebug("[Rooms] OnLobbyEntered: " + e.Message); }
        }

        /// <summary>Host: start this member's clock at the real join instant, not at the next poll.</summary>
        private static void OnLobbyMemberJoined(Lobby lobby, Friend member)
        {
            try
            {
                if (!Active || !IsHost || member.IsMe) return;
                if ((ulong)lobby.Id != SafeLobbyIdValue(SteamManager.instance)) return;
                if (!_firstSeen.ContainsKey(member.Id)) _firstSeen[member.Id] = Time.unscaledTime;
            }
            catch (Exception e) { Plugin.Log.LogDebug("[Rooms] OnLobbyMemberJoined: " + e.Message); }
        }

        /// <summary>Host: accept a member the moment their proof lands, rather than on the next poll.</summary>
        private static void OnLobbyMemberDataChanged(Lobby lobby, Friend member)
        {
            try
            {
                if (!Active || !IsHost || member.IsMe) return;
                if ((ulong)lobby.Id != SafeLobbyIdValue(SteamManager.instance)) return;
                if (!string.Equals(Normalize(lobby.GetMemberData(member, MemberKeyPass)), Code, StringComparison.Ordinal))
                    return;
                if (_firstSeen.Remove(member.Id))
                    Plugin.Log.LogInfo("[Rooms] '" + member.Name + "' presented the room code.");
            }
            catch (Exception e) { Plugin.Log.LogDebug("[Rooms] OnLobbyMemberDataChanged: " + e.Message); }
        }

        internal static void Tick()
        {
            if (!SteamClient.IsValid) return;
            var mgr = SteamManager.instance;
            if (mgr == null) return;
            EnsureHooks();

            _tickTimer += Time.unscaledDeltaTime;
            if (_tickTimer < 1f) return;
            _tickTimer = 0f;

            bool owns = OwnsCurrentLobby(mgr);

            if (_pendingCreate)
            {
                if (!owns) return;              // still waiting for the replacement lobby
                _pendingCreate = false;
                CreateRoom(freshCode: true);
                return;
            }

            if (owns)
            {
                _passPresented = null;
                if (Active && !IsHost)
                {
                    // We're back on our own lobby, so we're no longer in anybody's room.
                    Active = false; Code = ""; Status = "You left the room.";
                    return;
                }
                if (!Active || !IsHost) return;

                // The game resets the lobby to friends-only / not-joinable around matches and when it
                // recreates the lobby (LeaveLobby -> createLobby), which would silently kill the room.
                // Re-publishing the tags every few seconds keeps the same code working across all of it.
                if (GameSession.inMenus)
                {
                    _reapplyTimer += 1f;
                    if (_reapplyTimer >= ReapplyInterval) { _reapplyTimer = 0f; ApplyHostLobbySettings(); }
                }
                GuardMembers(mgr);
                return;
            }

            // Guest side: adopt whatever room the lobby we're in advertises, and prove to the host
            // that we belong here. This also covers a modded friend who arrived by Steam invite.
            string advertised = Normalize(SafeGetData(mgr.currentLobby, KeyRoomCode));
            if (advertised.Length == CodeLength)
            {
                Active = true;
                IsHost = false;
                Code = advertised;
                PresentPass(mgr.currentLobby, advertised);
            }
            else if (Active && !IsHost)
            {
                Active = false; Code = ""; _passPresented = null;
                Status = "The host closed the room.";
            }
        }

        private static void ApplyHostLobbySettings()
        {
            try
            {
                var lobby = SteamManager.instance.currentLobby;
                lobby.SetData(KeyRoomHash, HashOf(Code));
                lobby.SetData(KeyRoomCode, Code);
                // Fails the "oldLobby != 1" filter in the game's close-range matchmaking sweep, so a
                // vanilla player hunting for a random game won't land in a private room.
                lobby.SetData("oldLobby", "1");
                lobby.SetPublic();      // required: Steam only returns public lobbies from a search
                lobby.SetJoinable(true);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Rooms] could not publish the room: " + e.Message); }
        }

        /// <summary>Guest side: echo the room code back as our member data (the host checks it).</summary>
        private static void PresentPass(Lobby lobby, string code)
        {
            if (_passPresented == code) return;
            try { lobby.SetMemberData(MemberKeyPass, code); _passPresented = code; }
            catch (Exception e) { Plugin.Log.LogWarning("[Rooms] could not present the room code: " + e.Message); }
        }

        /// <summary>
        /// Host side: everyone in the room must either present the code (i.e. run the mod and have
        /// been let in by it) or be a Steam friend. Anything else is a stranger who found the public
        /// lobby through vanilla matchmaking, and gets kicked once the grace period is up.
        /// </summary>
        private static void GuardMembers(SteamManager mgr)
        {
            if (!GuardEnabled) return;
            try
            {
                var lobby = mgr.currentLobby;
                float now = Time.unscaledTime;
                var present = new HashSet<ulong>();
                foreach (Friend member in lobby.Members)
                {
                    ulong id = member.Id;
                    if (member.IsMe) continue;
                    present.Add(id);

                    bool verified = string.Equals(Normalize(lobby.GetMemberData(member, MemberKeyPass)), Code,
                                                  StringComparison.Ordinal);
                    if (verified || member.IsFriend) { _firstSeen.Remove(id); continue; }

                    float since;
                    if (!_firstSeen.TryGetValue(id, out since)) { _firstSeen[id] = now; continue; }
                    if (now - since < KickGraceSeconds) continue;

                    float last;
                    if (_lastKick.TryGetValue(id, out last) && now - last < 5f) continue;
                    _lastKick[id] = now;
                    // Same mechanism as the game's own kick button: the lobby owner sends the target's
                    // Steam name as a lobby chat message and their client leaves.
                    lobby.SendChatString(member.Name);
                    Plugin.Log.LogInfo("[Rooms] kicked '" + member.Name + "': not a room member and not a friend.");
                }

                if (_firstSeen.Count > 0)
                {
                    var stale = new List<ulong>();
                    foreach (var kv in _firstSeen) if (!present.Contains(kv.Key)) stale.Add(kv.Key);
                    foreach (ulong id in stale) { _firstSeen.Remove(id); _lastKick.Remove(id); }
                }
            }
            catch (Exception e) { Plugin.Log.LogDebug("[Rooms] guard: " + e.Message); }
        }

        // ---------------------------------------------------------------- info for the panel

        internal static int MemberCount()
        {
            try { return SteamManager.instance.currentLobby.MemberCount; } catch { return 0; }
        }

        internal static int MaxMembers()
        {
            try { int m = SteamManager.instance.currentLobby.MaxMembers; return m > 0 ? m : 4; } catch { return 4; }
        }

        internal static List<string> MemberLines()
        {
            var lines = new List<string>();
            try
            {
                var lobby = SteamManager.instance.currentLobby;
                string code = Code;
                foreach (Friend member in lobby.Members)
                {
                    string name = member.Name;
                    if (string.IsNullOrEmpty(name)) name = "player";
                    if (name.Length > 20) name = name.Substring(0, 20);
                    string tag;
                    if (member.IsMe) tag = IsHost ? "you, host" : "you";
                    else if (lobby.IsOwnedBy(member.Id)) tag = "host";
                    else if (string.Equals(Normalize(lobby.GetMemberData(member, MemberKeyPass)), code, StringComparison.Ordinal)) tag = "in room";
                    else if (member.IsFriend) tag = "friend";
                    else tag = GuardEnabled ? "unverified - will be kicked" : "unverified";
                    lines.Add(name + "  (" + tag + ")");
                }
            }
            catch { }
            return lines;
        }

        // ---------------------------------------------------------------- codes

        internal static string GenerateCode()
        {
            var sb = new StringBuilder(CodeLength);
            var bytes = new byte[CodeLength];
            try
            {
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            }
            catch
            {
                var r = new System.Random(Environment.TickCount);
                r.NextBytes(bytes);
            }
            for (int i = 0; i < CodeLength; i++) sb.Append(Alphabet[bytes[i] % Alphabet.Length]);
            return sb.ToString();
        }

        /// <summary>Uppercase letters only - so "abc dek", "ABC-DEK" and "abc dek " are one code.</summary>
        internal static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char raw in s)
            {
                char c = char.ToUpperInvariant(raw);
                if (c >= 'A' && c <= 'Z') sb.Append(c);
                if (sb.Length >= 32) break;
            }
            return sb.ToString();
        }

        internal static string Pretty(string code)
        {
            code = Normalize(code);
            return code.Length == CodeLength ? code.Substring(0, 3) + "-" + code.Substring(3) : code;
        }

        internal static bool IsCodeChar(char c)
        {
            return Alphabet.IndexOf(char.ToUpperInvariant(c)) >= 0;
        }

        /// <summary>
        /// What actually goes into Steam's public lobby index. Publishing a hash instead of the code
        /// means a lobby-list scrape yields nothing you can join with.
        /// </summary>
        internal static string HashOf(string code)
        {
            string input = "boplfix-room|" + Normalize(code);
            try
            {
                using (var sha = SHA1.Create())
                {
                    byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
                    var sb = new StringBuilder(12);
                    for (int i = 0; i < 6; i++) sb.Append(h[i].ToString("x2"));
                    return sb.ToString();
                }
            }
            catch
            {
                // FNV-1a fallback, in case a trimmed runtime has no SHA1.
                ulong hash = 14695981039346656037UL;
                foreach (char c in input) { hash ^= c; hash *= 1099511628211UL; }
                return hash.ToString("x16");
            }
        }

        internal static bool CopyToClipboard(string code)
        {
            try { GUIUtility.systemCopyBuffer = Pretty(code); return true; }
            catch { return false; }
        }

        internal static string ReadClipboard()
        {
            try { return GUIUtility.systemCopyBuffer; } catch { return ""; }
        }

        // ---------------------------------------------------------------- game internals

        private static bool OwnsCurrentLobby(SteamManager mgr)
        {
            try { return mgr.currentLobby.Id.Value != 0 && mgr.currentLobby.IsOwnedBy(SteamClient.SteamId); }
            catch { return false; }
        }

        private static ulong SafeLobbyIdValue(SteamManager mgr)
        {
            try { return mgr.currentLobby.Id; } catch { return 0UL; }
        }

        private static string SafeLobbyId(SteamManager mgr)
        {
            return SafeLobbyIdValue(mgr).ToString();
        }

        private static string SafeGetData(Lobby lobby, string key)
        {
            try { return lobby.GetData(key); } catch { return ""; }
        }

        private static MethodInfo _onLobbyEntered;

        private static void InvokeLobbyEntered(SteamManager mgr, Lobby lobby)
        {
            try
            {
                if (_onLobbyEntered == null)
                    _onLobbyEntered = AccessTools.Method(typeof(SteamManager), "OnLobbyEnteredCallback");
                _onLobbyEntered?.Invoke(mgr, new object[] { lobby });
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Rooms] could not build connections: " + e.Message); }
        }

        private static FieldInfo _isJoiningField;

        /// <summary>
        /// Hold the game's own "I'm joining a lobby" latch while we join, so an invite or a stray
        /// matchmaking reply arriving mid-join can't start a second join underneath us.
        /// </summary>
        private static void SetGameJoiningFlag(bool value)
        {
            try
            {
                if (_isJoiningField == null)
                    _isJoiningField = AccessTools.Field(typeof(SteamManager), "isJoiningAlobbyAtm");
                _isJoiningField?.SetValue(null, value);
            }
            catch { }
        }
    }
}
