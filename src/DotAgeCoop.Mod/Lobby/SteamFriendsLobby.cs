using System;
using System.Collections.Generic;
using Steamworks;
using UnityEngine;

namespace DotAgeCoop.Lobby
{
    public sealed partial class SteamLobbyService
    {
        internal sealed class Friend
        {
            public string Name;
            public CSteamID User, Lobby;
        }

        private readonly List<Friend> _friends = new List<Friend>();
        internal IReadOnlyList<Friend> Friends => _friends;
        private float _nextScan, _deadline;
        private bool _creating;
        private CSteamID _joining, _checking;
        private uint _runningApp;
        private const EFriendFlags FriendsOnly = EFriendFlags.k_EFriendFlagImmediate;
        public bool Busy => _creating || _joining.IsValid() || _checking.IsValid();
        internal bool BrowseFriends;
        internal string FriendsError { get; private set; }

        private bool CanStart()
        {
            if (!_steamReady || _shuttingDown || Busy || IsInLobby)
                return false;
            if (ModMain.Instance?.LocalLobby?.IsActive == true)
            {
                _status = "Leave the local session before joining Steam.";
                return false;
            }
            return true;
        }

        private void ResetPending()
        {
            _creating = false;
            _joining = _checking = CSteamID.Nil;
            _nextScan = 0;
            _friends.Clear();
        }

        private void CheckInvite(CSteamID lobby)
        {
            if (!CanStart() || !lobby.IsLobby()) return;
            // Steam AppID 480 may be shared with unrelated games. Never join an
            // unknown lobby just because a friend is using the same AppID.
            if (SteamMatchmaking.GetLobbyData(lobby, "name") == "DotAgeCoop")
            {
                JoinLobby(lobby.m_SteamID.ToString());
                return;
            }
            if (!SteamMatchmaking.RequestLobbyData(lobby))
            {
                _status = "Lobby unavailable. Ask the host for a new invite.";
                return;
            }
            _checking = lobby;
            _deadline = Time.unscaledTime + 10f;
            _status = "Checking Steam invite...";
        }

        private void TickFriends()
        {
            if (Busy && Time.unscaledTime >= _deadline)
            {
                ResetPending();
                _status = "Steam didn't respond. Check the lobby and try again.";
            }
            if (_checking.IsValid() && SteamMatchmaking.GetLobbyData(_checking, "name") == "DotAgeCoop")
            {
                var lobby = _checking;
                _checking = CSteamID.Nil;
                JoinLobby(lobby.m_SteamID.ToString());
            }
            if (!BrowseFriends || Busy || Time.unscaledTime < _nextScan)
                return;
            _nextScan = Time.unscaledTime + 4f;
            _friends.Clear();
            FriendsError = null;
            try
            {
                _runningApp = SteamUtils.GetAppID().m_AppId;
                int count = SteamFriends.GetFriendCount(FriendsOnly);
                if (count < 0) throw new InvalidOperationException("Steam friends offline");
                var seen = new HashSet<ulong>();
                for (int i = 0; i < count; i++)
                {
                    var user = SteamFriends.GetFriendByIndex(i, FriendsOnly);
                    if (!user.IsValid()) continue;
                    CSteamID lobby = CSteamID.Nil;
                    if (IsInLobby)
                    {
                        if (SteamFriends.GetFriendPersonaState(user) == EPersonaState.k_EPersonaStateOffline ||
                            IsMember(user)) continue;
                    }
                    else
                    {
                        if (!SteamFriends.GetFriendGamePlayed(user, out var game) ||
                            game.m_gameID.AppID().m_AppId != _runningApp || !game.m_steamIDLobby.IsLobby())
                            continue;
                        lobby = game.m_steamIDLobby;
                        if (!seen.Add(lobby.m_SteamID)) continue;
                        string name = SteamMatchmaking.GetLobbyData(lobby, "name");
                        if (string.IsNullOrEmpty(name))
                            SteamMatchmaking.RequestLobbyData(lobby);
                        if (name != "DotAgeCoop") continue;
                    }
                    _friends.Add(new Friend { Name = PlayerName(user), User = user, Lobby = lobby });
                }
                _friends.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            }
            catch (Exception ex)
            {
                FriendsError = "Steam friends unavailable. Try an invite or lobby code.";
                _log.Warning("Steam friends: " + ex.Message);
            }
        }

        internal void RefreshFriends() => _nextScan = 0;

        internal string PlayerName(CSteamID user)
        {
            var name = SteamFriends.GetFriendPersonaName(user);
            return string.IsNullOrWhiteSpace(name) ? "Steam player" :
                name.Replace('\n', ' ').Replace('\r', ' ').Trim();
        }

        internal void JoinFriend(Friend friend)
        {
            if (!CanStart()) return;
            if (!SteamFriends.GetFriendGamePlayed(friend.User, out var game) ||
                game.m_gameID.AppID().m_AppId != _runningApp || game.m_steamIDLobby != friend.Lobby)
            {
                _status = "That friend changed lobbies. Refreshing...";
                RefreshFriends();
                return;
            }
            CheckInvite(friend.Lobby);
        }

        internal void InviteFriend(Friend friend)
        {
            if (!IsInLobby || IsMember(friend.User)) return;
            _status = SteamMatchmaking.InviteUserToLobby(_lobbyId, friend.User)
                ? "Invited " + friend.Name + "." : "Invite failed. Try the lobby code.";
        }

        internal void OpenInviteDialog()
        {
            if (!IsInLobby) return;
            if (SteamUtils.IsOverlayEnabled())
                SteamFriends.ActivateGameOverlayInviteDialog(_lobbyId);
            else
                _status = "Steam overlay is off. Choose a friend below.";
        }

        private void CheckLaunchInvite()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 1; i + 1 < args.Length; i++)
                if (args[i] == "+connect_lobby" && ulong.TryParse(args[i + 1], out var id))
                {
                    CheckInvite(new CSteamID(id));
                    break;
                }
        }
    }
}
