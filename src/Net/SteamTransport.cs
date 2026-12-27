using System;
using System.Collections.Generic;
using Steamworks;
using UnityEngine;

namespace CrawlOnline.Net
{
    /// <summary>
    /// Steamworks.NET (SDK 1.34) lobby, friends-invite, rich presence, and P2P relay transport.
    /// Uses Crawl's existing SystemSteam initialization — never calls SteamAPI.Init or RunCallbacks.
    /// </summary>
    public sealed class SteamTransport : INetworkTransport
    {
        public const string KEY_MOD_VERSION = "crawl_mod_ver";
        public const string KEY_HOST_NAME = "crawl_host";
        public const string KEY_STATE = "crawl_state";
        public const uint CRAWL_APP_ID = 293780u;

        private bool _callbacksRegistered;
        private bool _inLobby;
        private bool _isHost;
        private ulong _lobbyId;
        private ulong _hostPeerId;
        private ulong _localPeerId;
        private ulong _pendingConnectLobbyId;
        private readonly HashSet<ulong> _knownMembers = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> _memberNames = new Dictionary<ulong, string>();
        private byte[] _recvBuffer = new byte[16384];

        private CallResult<LobbyCreated_t> _lobbyCreatedResult;
        private CallResult<LobbyEnter_t> _lobbyEnterResult;
        private Callback<GameLobbyJoinRequested_t> _joinRequestedCb;
        private Callback<LobbyChatUpdate_t> _lobbyChatUpdateCb;
        private Callback<LobbyDataUpdate_t> _lobbyDataUpdateCb;
        private Callback<P2PSessionRequest_t> _p2pRequestCb;
        private Callback<P2PSessionConnectFail_t> _p2pFailCb;

        public string TransportName { get { return "Steam"; } }
        public bool IsAvailable { get { return CheckSteamInitialized(); } }
        public bool IsInLobby { get { return _inLobby; } }
        public bool IsHost { get { return _isHost; } }
        public ulong LocalPeerId { get { return _localPeerId; } }
        public ulong HostPeerId { get { return _hostPeerId; } }
        public ulong LobbyId { get { return _lobbyId; } }
        public bool SupportsSteamFriends { get { return IsAvailable; } }

        public string LocalDisplayName
        {
            get
            {
                if (IsAvailable)
                {
                    try { return SteamFriends.GetPersonaName(); }
                    catch { }
                }
                return "SteamPlayer";
            }
        }

        public event PacketReceivedHandler OnPacketReceived;
        public event PeerEventHandler OnPeerJoined;
        public event PeerEventHandler OnPeerLeft;
        public event LobbyEventHandler OnLobbyCreated;
        public event LobbyEventHandler OnLobbyJoined;
        public event Action OnLobbyLeft;
        public event Action OnRosterUpdated;

        public SteamTransport()
        {
            ParseConnectLobbyArg();
        }

        private void ParseConnectLobbyArg()
        {
            try
            {
                string[] args = System.Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (string.Equals(args[i], "+connect_lobby", StringComparison.OrdinalIgnoreCase))
                    {
                        ulong id;
                        if (ulong.TryParse(args[i + 1], out id) && id != 0)
                        {
                            _pendingConnectLobbyId = id;
                            CrawlOnlinePlugin.Log.LogInfo("[Steam] Pending +connect_lobby=" + id);
                        }
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                CrawlOnlinePlugin.Log.LogWarning("[Steam] Failed reading command-line args: " + ex.Message);
            }
        }

        private bool CheckSteamInitialized()
        {
            try
            {
                if (Singleton<SystemSteam>.HasInstance() && SystemSteam.Initialized)
                {
                    if (!_callbacksRegistered)
                    {
                        RegisterCallbacks();
                    }
                    return true;
                }
            }
            catch
            {
                // SystemSteam singleton not ready yet
            }
            return false;
        }

        private void RegisterCallbacks()
        {
            _callbacksRegistered = true;
            _localPeerId = SteamUser.GetSteamID().m_SteamID;

            _lobbyCreatedResult = CallResult<LobbyCreated_t>.Create(OnSteamLobbyCreated);
            _lobbyEnterResult = CallResult<LobbyEnter_t>.Create(OnSteamLobbyEntered);
            _joinRequestedCb = Callback<GameLobbyJoinRequested_t>.Create(OnGameLobbyJoinRequested);
            _lobbyChatUpdateCb = Callback<LobbyChatUpdate_t>.Create(OnLobbyChatUpdate);
            _lobbyDataUpdateCb = Callback<LobbyDataUpdate_t>.Create(OnLobbyDataUpdate);
            _p2pRequestCb = Callback<P2PSessionRequest_t>.Create(OnP2PSessionRequest);
            _p2pFailCb = Callback<P2PSessionConnectFail_t>.Create(OnP2PSessionConnectFail);

            SteamNetworking.AllowP2PPacketRelay(true);
            CrawlOnlinePlugin.Log.LogInfo("[Steam] Callbacks registered for " + LocalDisplayName + " (" + _localPeerId + ")");
        }

        public void CreateLobby(bool friendsOnly, int maxMembers)
        {
            if (!CheckSteamInitialized())
            {
                if (OnLobbyCreated != null) OnLobbyCreated(0, false, "Steam is not initialized.");
                return;
            }
            if (_inLobby)
            {
                LeaveLobby();
            }
            ELobbyType lobbyType = friendsOnly ? ELobbyType.k_ELobbyTypeFriendsOnly : ELobbyType.k_ELobbyTypePublic;
            SteamAPICall_t call = SteamMatchmaking.CreateLobby(lobbyType, maxMembers);
            _lobbyCreatedResult.Set(call);
            CrawlOnlinePlugin.Log.LogInfo("[Steam] Creating lobby (" + lobbyType + ", max=" + maxMembers + ")...");
        }

        public void JoinLobby(ulong lobbyId)
        {
            if (!CheckSteamInitialized())
            {
                if (OnLobbyJoined != null) OnLobbyJoined(0, false, "Steam is not initialized.");
                return;
            }
            if (lobbyId == 0)
            {
                if (OnLobbyJoined != null) OnLobbyJoined(0, false, "Invalid Lobby ID.");
                return;
            }
            if (_inLobby && _lobbyId == lobbyId) return;
            if (_inLobby)
            {
                LeaveLobby();
            }
            SteamAPICall_t call = SteamMatchmaking.JoinLobby(new CSteamID(lobbyId));
            _lobbyEnterResult.Set(call);
            CrawlOnlinePlugin.Log.LogInfo("[Steam] Joining lobby " + lobbyId + "...");
        }

        public void LeaveLobby()
        {
            if (!_inLobby) return;
            ulong oldLobby = _lobbyId;
            try
            {
                foreach (ulong member in _knownMembers)
                {
                    if (member != _localPeerId)
                    {
                        SteamNetworking.CloseP2PSessionWithUser(new CSteamID(member));
                    }
                }
                SteamMatchmaking.LeaveLobby(new CSteamID(oldLobby));
                SteamFriends.ClearRichPresence();
            }
            catch (Exception ex)
            {
                CrawlOnlinePlugin.Log.LogWarning("[Steam] Error leaving lobby: " + ex.Message);
            }

            _inLobby = false;
            _isHost = false;
            _lobbyId = 0;
            _hostPeerId = 0;
            _knownMembers.Clear();
            _memberNames.Clear();

            CrawlOnlinePlugin.Log.LogInfo("[Steam] Left lobby " + oldLobby);
            if (OnLobbyLeft != null) OnLobbyLeft();
        }

        public void SetLobbyJoinable(bool joinable)
        {
            if (!_inLobby || !_isHost || !IsAvailable) return;
            SteamMatchmaking.SetLobbyJoinable(new CSteamID(_lobbyId), joinable);
            SteamMatchmaking.SetLobbyData(new CSteamID(_lobbyId), KEY_STATE, joinable ? "lobby" : "ingame");
            SteamFriends.SetRichPresence("status", joinable ? "In Crawl Online Lobby" : "In Crawl Online Match");
        }

        public void SetLobbyData(string key, string value)
        {
            if (!_inLobby || !_isHost || !IsAvailable) return;
            SteamMatchmaking.SetLobbyData(new CSteamID(_lobbyId), key, value ?? string.Empty);
        }

        public List<LobbyMemberInfo> GetLobbyMembers()
        {
            List<LobbyMemberInfo> list = new List<LobbyMemberInfo>();
            if (!_inLobby || !IsAvailable) return list;
            CSteamID lid = new CSteamID(_lobbyId);
            int count = SteamMatchmaking.GetNumLobbyMembers(lid);
            for (int i = 0; i < count; i++)
            {
                CSteamID member = SteamMatchmaking.GetLobbyMemberByIndex(lid, i);
                string name = SteamFriends.GetFriendPersonaName(member);
                if (string.IsNullOrEmpty(name)) name = "Player";
                _memberNames[member.m_SteamID] = name;
                list.Add(new LobbyMemberInfo
                {
                    PeerId = member.m_SteamID,
                    DisplayName = name,
                    IsHost = member.m_SteamID == _hostPeerId
                });
            }
            return list;
        }

        public void OpenInviteOverlay()
        {
            if (!_inLobby || !IsAvailable) return;
            try
            {
                SteamFriends.ActivateGameOverlayInviteDialog(new CSteamID(_lobbyId));
            }
            catch (Exception ex)
            {
                CrawlOnlinePlugin.Log.LogWarning("[Steam] ActivateGameOverlayInviteDialog failed: " + ex.Message);
            }
        }

        public List<FriendInfo> GetOnlineFriends()
        {
            List<FriendInfo> result = new List<FriendInfo>();
            if (!IsAvailable) return result;
            try
            {
                int count = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
                for (int i = 0; i < count; i++)
                {
                    CSteamID fid = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                    EPersonaState state = SteamFriends.GetFriendPersonaState(fid);
                    if (state == EPersonaState.k_EPersonaStateOffline) continue;

                    FriendGameInfo_t gameInfo;
                    bool playingCrawl = false;
                    if (SteamFriends.GetFriendGamePlayed(fid, out gameInfo))
                    {
                        playingCrawl = gameInfo.m_gameID.AppID().m_AppId == CRAWL_APP_ID;
                    }

                    result.Add(new FriendInfo
                    {
                        SteamId = fid.m_SteamID,
                        Name = SteamFriends.GetFriendPersonaName(fid),
                        IsOnline = true,
                        IsPlayingCrawl = playingCrawl
                    });
                }
                result.Sort(delegate(FriendInfo a, FriendInfo b)
                {
                    if (a.IsPlayingCrawl != b.IsPlayingCrawl) return a.IsPlayingCrawl ? -1 : 1;
                    return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });
            }
            catch (Exception ex)
            {
                CrawlOnlinePlugin.Log.LogWarning("[Steam] GetOnlineFriends failed: " + ex.Message);
            }
            return result;
        }

        public bool InviteFriend(ulong friendSteamId)
        {
            if (!_inLobby || !IsAvailable || friendSteamId == 0) return false;
            try
            {
                bool ok = SteamMatchmaking.InviteUserToLobby(new CSteamID(_lobbyId), new CSteamID(friendSteamId));
                CrawlOnlinePlugin.Log.LogInfo("[Steam] InviteUserToLobby(" + friendSteamId + ") -> " + ok);
                return ok;
            }
            catch (Exception ex)
            {
                CrawlOnlinePlugin.Log.LogWarning("[Steam] InviteUserToLobby failed: " + ex.Message);
                return false;
            }
        }

        public void SendToPeer(ulong peerId, byte[] data, int length, int channel, bool reliable)
        {
            if (!_inLobby || !IsAvailable || peerId == 0 || peerId == _localPeerId) return;
            EP2PSend sendType = reliable ? EP2PSend.k_EP2PSendReliable : EP2PSend.k_EP2PSendUnreliableNoDelay;
            SteamNetworking.SendP2PPacket(new CSteamID(peerId), data, (uint)length, sendType, channel);
        }

        public void Broadcast(byte[] data, int length, int channel, bool reliable)
        {
            if (!_inLobby || !IsAvailable) return;
            foreach (ulong member in _knownMembers)
            {
                if (member != _localPeerId)
                {
                    SendToPeer(member, data, length, channel, reliable);
                }
            }
        }

        public void Tick()
        {
            if (!CheckSteamInitialized()) return;

            if (_pendingConnectLobbyId != 0 && !_inLobby)
            {
                ulong id = _pendingConnectLobbyId;
                _pendingConnectLobbyId = 0;
                JoinLobby(id);
            }

            if (!_inLobby) return;

            DrainChannel(NetConstants.CHANNEL_RELIABLE);
            DrainChannel(NetConstants.CHANNEL_UNRELIABLE);
        }

        private void DrainChannel(int channel)
        {
            uint msgSize;
            int safety = 0;
            while (safety < 128 && SteamNetworking.IsP2PPacketAvailable(out msgSize, channel))
            {
                safety++;
                if (msgSize == 0) continue;
                if (msgSize > (uint)_recvBuffer.Length)
                {
                    _recvBuffer = new byte[msgSize];
                }
                uint bytesRead;
                CSteamID sender;
                if (SteamNetworking.ReadP2PPacket(_recvBuffer, (uint)_recvBuffer.Length, out bytesRead, out sender, channel))
                {
                    if (!_knownMembers.Contains(sender.m_SteamID))
                    {
                        continue;
                    }
                    if (OnPacketReceived != null)
                    {
                        OnPacketReceived(sender.m_SteamID, _recvBuffer, (int)bytesRead, channel);
                    }
                }
            }
        }

        private void OnSteamLobbyCreated(LobbyCreated_t cb, bool ioFailure)
        {
            if (ioFailure || cb.m_eResult != EResult.k_EResultOK)
            {
                string err = ioFailure ? "Steam I/O failure" : ("Steam result: " + cb.m_eResult);
                CrawlOnlinePlugin.Log.LogError("[Steam] CreateLobby failed: " + err);
                if (OnLobbyCreated != null) OnLobbyCreated(0, false, err);
                return;
            }

            _inLobby = true;
            _isHost = true;
            _lobbyId = cb.m_ulSteamIDLobby;
            _hostPeerId = _localPeerId;
            _knownMembers.Clear();
            _knownMembers.Add(_localPeerId);
            _memberNames[_localPeerId] = LocalDisplayName;

            CSteamID lid = new CSteamID(_lobbyId);
            SteamMatchmaking.SetLobbyData(lid, KEY_MOD_VERSION, NetConstants.MOD_VERSION);
            SteamMatchmaking.SetLobbyData(lid, KEY_HOST_NAME, LocalDisplayName);
            SteamMatchmaking.SetLobbyData(lid, KEY_STATE, "lobby");
            SteamMatchmaking.SetLobbyJoinable(lid, true);

            SetRichPresenceLobby();
            CrawlOnlinePlugin.Log.LogInfo("[Steam] Created lobby " + _lobbyId);

            if (OnLobbyCreated != null) OnLobbyCreated(_lobbyId, true, "Lobby created");
            if (OnRosterUpdated != null) OnRosterUpdated();
        }

        private void OnSteamLobbyEntered(LobbyEnter_t cb, bool ioFailure)
        {
            if (ioFailure || cb.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                string err = ioFailure ? "Steam I/O failure" : ("Response: " + (EChatRoomEnterResponse)cb.m_EChatRoomEnterResponse);
                CrawlOnlinePlugin.Log.LogError("[Steam] JoinLobby failed: " + err);
                if (OnLobbyJoined != null) OnLobbyJoined(0, false, err);
                return;
            }

            CSteamID lid = new CSteamID(cb.m_ulSteamIDLobby);
            string remoteVer = SteamMatchmaking.GetLobbyData(lid, KEY_MOD_VERSION);
            if (!string.IsNullOrEmpty(remoteVer) && remoteVer != NetConstants.MOD_VERSION)
            {
                CrawlOnlinePlugin.Log.LogWarning("[Steam] Mod version mismatch: host=" + remoteVer + ", local=" + NetConstants.MOD_VERSION);
                SteamMatchmaking.LeaveLobby(lid);
                if (OnLobbyJoined != null) OnLobbyJoined(0, false, "Version mismatch: host is v" + remoteVer + ", you have v" + NetConstants.MOD_VERSION + ". Re-run installer!");
                return;
            }

            _inLobby = true;
            _lobbyId = cb.m_ulSteamIDLobby;
            _hostPeerId = SteamMatchmaking.GetLobbyOwner(lid).m_SteamID;
            _isHost = (_hostPeerId == _localPeerId);

            SetRichPresenceLobby();
            RefreshMembers(false);

            CrawlOnlinePlugin.Log.LogInfo("[Steam] Joined lobby " + _lobbyId + " (host=" + _hostPeerId + ", isHost=" + _isHost + ")");
            if (OnLobbyJoined != null) OnLobbyJoined(_lobbyId, true, "Joined lobby");
            if (OnRosterUpdated != null) OnRosterUpdated();
        }

        private void OnGameLobbyJoinRequested(GameLobbyJoinRequested_t cb)
        {
            CrawlOnlinePlugin.Log.LogInfo("[Steam] GameLobbyJoinRequested: lobby=" + cb.m_steamIDLobby.m_SteamID + " from friend=" + cb.m_steamIDFriend.m_SteamID);
            JoinLobby(cb.m_steamIDLobby.m_SteamID);
        }

        private void OnLobbyChatUpdate(LobbyChatUpdate_t cb)
        {
            if (!_inLobby || cb.m_ulSteamIDLobby != _lobbyId) return;
            RefreshMembers(true);
        }

        private void OnLobbyDataUpdate(LobbyDataUpdate_t cb)
        {
            if (!_inLobby || cb.m_ulSteamIDLobby != _lobbyId) return;
            ulong newOwner = SteamMatchmaking.GetLobbyOwner(new CSteamID(_lobbyId)).m_SteamID;
            if (newOwner != 0 && newOwner != _hostPeerId)
            {
                _hostPeerId = newOwner;
                _isHost = (_hostPeerId == _localPeerId);
                CrawlOnlinePlugin.Log.LogWarning("[Steam] Lobby owner changed to " + _hostPeerId + " (isHost=" + _isHost + ")");
            }
            if (OnRosterUpdated != null) OnRosterUpdated();
        }

        private void OnP2PSessionRequest(P2PSessionRequest_t cb)
        {
            ulong remote = cb.m_steamIDRemote.m_SteamID;
            if (_inLobby && IsSteamMemberInCurrentLobby(cb.m_steamIDRemote))
            {
                SteamNetworking.AcceptP2PSessionWithUser(cb.m_steamIDRemote);
                CrawlOnlinePlugin.Log.LogInfo("[Steam] Accepted P2P session with " + remote);
            }
            else
            {
                CrawlOnlinePlugin.Log.LogWarning("[Steam] Rejected P2P session from non-lobby user " + remote);
            }
        }

        private void OnP2PSessionConnectFail(P2PSessionConnectFail_t cb)
        {
            CrawlOnlinePlugin.Log.LogWarning("[Steam] P2P session connect fail with " + cb.m_steamIDRemote.m_SteamID + ": " + (EP2PSessionError)cb.m_eP2PSessionError);
        }

        private bool IsSteamMemberInCurrentLobby(CSteamID target)
        {
            CSteamID lid = new CSteamID(_lobbyId);
            int count = SteamMatchmaking.GetNumLobbyMembers(lid);
            for (int i = 0; i < count; i++)
            {
                if (SteamMatchmaking.GetLobbyMemberByIndex(lid, i) == target)
                {
                    return true;
                }
            }
            return false;
        }

        private void RefreshMembers(bool emitEvents)
        {
            CSteamID lid = new CSteamID(_lobbyId);
            int count = SteamMatchmaking.GetNumLobbyMembers(lid);
            HashSet<ulong> current = new HashSet<ulong>();
            for (int i = 0; i < count; i++)
            {
                CSteamID m = SteamMatchmaking.GetLobbyMemberByIndex(lid, i);
                current.Add(m.m_SteamID);
                string name = SteamFriends.GetFriendPersonaName(m);
                if (!string.IsNullOrEmpty(name)) _memberNames[m.m_SteamID] = name;
            }

            if (emitEvents)
            {
                List<ulong> left = new List<ulong>();
                foreach (ulong old in _knownMembers)
                {
                    if (!current.Contains(old)) left.Add(old);
                }
                foreach (ulong id in left)
                {
                    _knownMembers.Remove(id);
                    string name;
                    _memberNames.TryGetValue(id, out name);
                    if (id != _localPeerId)
                    {
                        SteamNetworking.CloseP2PSessionWithUser(new CSteamID(id));
                    }
                    if (OnPeerLeft != null) OnPeerLeft(id, name ?? "Player");
                }
                foreach (ulong id in current)
                {
                    if (!_knownMembers.Contains(id))
                    {
                        _knownMembers.Add(id);
                        string name;
                        _memberNames.TryGetValue(id, out name);
                        if (OnPeerJoined != null) OnPeerJoined(id, name ?? "Player");
                    }
                }
            }
            else
            {
                _knownMembers.Clear();
                foreach (ulong id in current) _knownMembers.Add(id);
            }

            if (OnRosterUpdated != null) OnRosterUpdated();
        }

        private void SetRichPresenceLobby()
        {
            try
            {
                SteamFriends.SetRichPresence("connect", "+connect_lobby " + _lobbyId);
                SteamFriends.SetRichPresence("status", "In Crawl Online Lobby");
            }
            catch (Exception ex)
            {
                CrawlOnlinePlugin.Log.LogWarning("[Steam] SetRichPresence failed: " + ex.Message);
            }
        }

        public void Dispose()
        {
            LeaveLobby();
        }
    }
}
