using System;
using System.Collections.Generic;
using MelonLoader;
using Steamworks;
using DotAgeCoop.Lobby;

namespace DotAgeCoop.Net
{
    public sealed class CoopSession
    {
        private readonly SteamLobbyService _steam;
        private readonly LocalLobbyService _local;
        private readonly MelonLogger.Instance _log;
        private readonly List<string> _chatLog = new List<string>();
        private string _joinedLobby;
        private ulong _steamHost;
        private bool _wasLocal;

        public event Action<ulong> PeerLeft;
        public event Action LobbyEnded;

        public bool Active
        {
            get { return _local.IsActive || _steam.IsInLobby; }
        }

        public bool IsHost
        {
            get { return _local.IsActive ? _local.IsHost : _steam.IsHost; }
        }

        public bool IsLocalMode
        {
            get { return _local.IsActive; }
        }

        public int MemberCount
        {
            get { return _local.IsActive ? _local.MemberCount : _steam.GetMemberCount(); }
        }

        public bool HasCoopPartner
        {
            get { return CoopMemberCount > 1; }
        }

        public int CoopMemberCount { get { return MemberCount; } }

        public ulong SelfId
        {
            get
            {
                if (_local.IsActive)
                    return _local.IsHost ? 1UL : 2UL;
                try
                {
                    return Steamworks.SteamUser.GetSteamID().m_SteamID;
                }
                catch
                {
                    return 0UL;
                }
            }
        }

        public string ModeLabel
        {
            get
            {
                if (_local.IsActive)
                    return "LOCAL";
                if (_steam.IsInLobby)
                    return "STEAM";
                return "-";
            }
        }

        public IList<string> ChatLog { get { return _chatLog; } }

        public event Action<CSteamID, CoopMessageType, byte[]> MessageReceived;

        public CoopSession(SteamLobbyService steam, LocalLobbyService local, MelonLogger.Instance log)
        {
            _steam = steam;
            _local = local;
            _log = log;
            _steam.PeerJoined += OnSteamPeerJoined;
            _steam.PeerLeft += OnSteamPeerLeft;
            _steam.LobbyChanged += OnSteamLobbyChanged;
            _local.LobbyChanged += OnLocalLobbyChanged;
            _local.PeerLeft += id => PeerLeft?.Invoke(id);
        }

        public void Tick()
        {
            _local.Tick();

            if (_local.IsActive)
            {
                ulong peerId;
                byte[] packet;
                while (_local.TryDequeue(out peerId, out packet))
                    Dispatch(new CSteamID(peerId), packet);
                return;
            }

            if (!_steam.IsReady)
                return;

            CSteamID remote;
            byte[] steamPacket;
            while (_steam.TryReadP2P(out remote, out steamPacket))
                Dispatch(remote, steamPacket);
        }

        public void LeaveAllLobbies(string reason = null)
        {
            bool left = false;
            try
            {
                if (_local.IsActive)
                {
                    _local.Leave();
                    left = true;
                }
            }
            catch (Exception ex)
            {
                _log.Warning("[Session] Leave local: " + ex.Message);
            }

            try
            {
                if (_steam.IsInLobby)
                {
                    _steam.LeaveLobby();
                    left = true;
                }
            }
            catch (Exception ex)
            {
                _log.Warning("[Session] Leave steam: " + ex.Message);
            }

            if (left)
            {
                _log.Msg("[Session] Left all lobbies" +
                         (string.IsNullOrEmpty(reason) ? string.Empty : " (" + reason + ")"));
            }
        }

        public void Shutdown()
        {
            LeaveAllLobbies("shutdown");
        }

        public void SendChat(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Trim().Length == 0 || !Active)
                return;

            byte[] packet = CoopProtocol.Pack(CoopMessageType.Chat, CoopProtocol.StringPayload(text));
            BroadcastRaw(packet);
            AppendChat("me", text);
        }

        public void Broadcast(CoopMessageType type)
        {
            Broadcast(type, null);
        }

        public void Broadcast(CoopMessageType type, byte[] payload)
        {
            if (!Active)
                return;
            BroadcastRaw(CoopProtocol.Pack(type, payload));
        }

        public void SendToHost(CoopMessageType type)
        {
            SendToHost(type, null);
        }

        public void SendToHost(CoopMessageType type, byte[] payload)
        {
            if (!Active)
                return;

            byte[] packet = CoopProtocol.Pack(type, payload);
            if (_local.IsActive)
            {
                _local.SendToHost(packet);
                return;
            }

            CSteamID owner = _steam.GetLobbyOwner();
            if (!owner.IsValid())
                return;
            _steam.SendP2P(owner, packet);
        }

        public void SendTo(CSteamID remote, CoopMessageType type, byte[] payload)
        {
            byte[] packet = CoopProtocol.Pack(type, payload);
            if (_local.IsActive)
            {
                _local.SendTo(remote.m_SteamID, packet);
                return;
            }

            _steam.SendP2P(remote, packet);
        }

        private void BroadcastRaw(byte[] packet)
        {
            if (_local.IsActive)
                _local.Broadcast(packet);
            else
                _steam.BroadcastP2P(packet);
        }

        private void Dispatch(CSteamID remote, byte[] packet)
        {
            CoopMessageType type;
            byte[] payload;
            if (!CoopProtocol.TryUnpack(packet, out type, out payload))
            {
                _log.Warning("Bad packet from " + remote.m_SteamID + " (" + packet.Length + " bytes)");
                return;
            }

            if (!Active || (!_local.IsActive && !_steam.IsMember(remote)))
                return;

            if (FromHostOnly(type) &&
                (IsHost || remote.m_SteamID != (_local.IsActive ? 1UL : _steamHost)))
                return;
            HandleMessage(remote, type, payload);
            if (MessageReceived != null)
                MessageReceived(remote, type, payload);
        }

        private static bool FromHostOnly(CoopMessageType type)
        {
            switch (type)
            {
                case CoopMessageType.BuildingPlaced:
                case CoopMessageType.FirstBuildingPlaced:
                case CoopMessageType.BuildingRemoved:
                case CoopMessageType.DaytimeSnapshot:
                case CoopMessageType.BuildingFingerprint:
                case CoopMessageType.BuildingPlaceRejected:
                case CoopMessageType.WorldBuildingsSnapshot:
                case CoopMessageType.TerrainChanged:
                case CoopMessageType.TerrainSnapshot:
                case CoopMessageType.PipOrderApplied:
                case CoopMessageType.DialogueReadyStatus:
                case CoopMessageType.DialogueAdvance:
                case CoopMessageType.PassTurnReadyStatus:
                case CoopMessageType.PassTurnStarted:
                case CoopMessageType.PassTurnCompleted:
                case CoopMessageType.PassTurnMorningRoster:
                case CoopMessageType.PassTurnMorningAllReady:
                case CoopMessageType.HostGameStarted:
                case CoopMessageType.LoadReadyStatus:
                case CoopMessageType.LoadAllReady:
                case CoopMessageType.SaveTransferBegin:
                case CoopMessageType.SaveTransferChunk:
                case CoopMessageType.SaveTransferEnd:
                case CoopMessageType.HardSyncBegin:
                case CoopMessageType.HardSyncEnd:
                    return true;
                default:
                    return false;
            }
        }

        private void HandleMessage(CSteamID remote, CoopMessageType type, byte[] payload)
        {
            switch (type)
            {
                case CoopMessageType.Hello:
                    if (IsHost)
                    {
                        SendTo(remote, CoopMessageType.Welcome, CoopProtocol.StringPayload("DotAgeCoop host"));
                        _log.Msg("Hello from " + remote.m_SteamID);
                    }
                    break;

                case CoopMessageType.Welcome:
                    AppendChat("host", CoopProtocol.ReadString(payload));
                    break;

                case CoopMessageType.Chat:
                    AppendChat(PeerLabel(remote), CoopProtocol.ReadString(payload));
                    break;
            }
        }

        private void OnSteamPeerJoined(CSteamID peer)
        {
            if (_local.IsActive || !IsHost)
                return;
            SendTo(peer, CoopMessageType.Welcome, CoopProtocol.StringPayload("welcome to DotAgeCoop"));
        }

        private void OnSteamPeerLeft(CSteamID peer)
        {
            if (_local.IsActive)
                return;
            if (peer.m_SteamID == _steamHost && !_steam.IsHost)
            {
                // Steam can migrate lobby ownership, but the game state has no host migration.
                _steam.LeaveLobby();
                return;
            }
            PeerLeft?.Invoke(peer.m_SteamID);
        }

        private void OnSteamLobbyChanged()
        {
            if (_local.IsActive)
                return;

            string lobby = _steam.LobbyCode;
            if (_joinedLobby == lobby)
                return;
            if (!string.IsNullOrEmpty(_joinedLobby))
                LobbyEnded?.Invoke();
            _joinedLobby = lobby;
            _steamHost = _steam.IsInLobby ? _steam.GetLobbyOwner().m_SteamID : 0;
            if (_steam.IsInLobby && !_steam.IsHost)
            {
                SendToHost(CoopMessageType.Hello, CoopProtocol.StringPayload("hello"));
                SendToHost(CoopMessageType.HostGameRequest);
            }
        }

        private void OnLocalLobbyChanged()
        {
            if (_wasLocal == _local.IsActive)
                return;
            _wasLocal = _local.IsActive;
            if (!_wasLocal)
                LobbyEnded?.Invoke();
            else if (!_local.IsHost)
            {
                SendToHost(CoopMessageType.Hello, CoopProtocol.StringPayload("hello-local"));
                SendToHost(CoopMessageType.HostGameRequest);
            }
        }

        private static string PeerLabel(CSteamID id)
        {
            if (id.m_SteamID <= 16)
                return "peer" + id.m_SteamID;
            return id.m_SteamID.ToString();
        }

        private void AppendChat(string who, string text)
        {
            _chatLog.Add(who + ": " + text);
            if (_chatLog.Count > 40)
                _chatLog.RemoveAt(0);
        }
    }
}
