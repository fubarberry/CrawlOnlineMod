using System;
using System.Collections.Generic;

namespace CrawlOnline.Net
{
    public struct LobbyMemberInfo
    {
        public ulong PeerId;
        public string DisplayName;
        public bool IsHost;
    }

    public struct FriendInfo
    {
        public ulong SteamId;
        public string Name;
        public bool IsOnline;
        public bool IsPlayingCrawl;
    }

    public delegate void PacketReceivedHandler(ulong senderPeerId, byte[] data, int length, int channel);
    public delegate void PeerEventHandler(ulong peerId, string displayName);
    public delegate void LobbyEventHandler(ulong lobbyId, bool success, string message);

    /// <summary>
    /// Shared abstraction for Steam P2P Lobbies and Local Loopback/LAN UDP testing.
    /// All callbacks are dispatched on the main thread from Tick().
    /// </summary>
    public interface INetworkTransport : IDisposable
    {
        string TransportName { get; }
        bool IsAvailable { get; }
        bool IsInLobby { get; }
        bool IsHost { get; }
        ulong LocalPeerId { get; }
        ulong HostPeerId { get; }
        ulong LobbyId { get; }
        string LocalDisplayName { get; }
        bool SupportsSteamFriends { get; }

        event PacketReceivedHandler OnPacketReceived;
        event PeerEventHandler OnPeerJoined;
        event PeerEventHandler OnPeerLeft;
        event LobbyEventHandler OnLobbyCreated;
        event LobbyEventHandler OnLobbyJoined;
        event Action OnLobbyLeft;
        event Action OnRosterUpdated;

        void CreateLobby(bool friendsOnly, int maxMembers);
        void JoinLobby(ulong lobbyId);
        void LeaveLobby();
        void SetLobbyJoinable(bool joinable);
        void SetLobbyData(string key, string value);
        List<LobbyMemberInfo> GetLobbyMembers();

        void OpenInviteOverlay();
        List<FriendInfo> GetOnlineFriends();
        bool InviteFriend(ulong friendSteamId);

        void SendToPeer(ulong peerId, byte[] data, int length, int channel, bool reliable);
        void Broadcast(byte[] data, int length, int channel, bool reliable);
        void Tick();
    }
}
