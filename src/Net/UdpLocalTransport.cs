using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace CrawlOnline.Net
{
    /// <summary>
    /// Pure .NET 3.5 non-blocking UDP transport for local loopback and LAN testing (no background threads).
    /// Supports lightweight ACK + retry reliability on channel 0 and fire-and-forget on channel 1.
    /// </summary>
    public sealed class UdpLocalTransport : INetworkTransport
    {
        private const byte FRAME_JOIN = 1;
        private const byte FRAME_JOIN_ACK = 2;
        private const byte FRAME_ROSTER = 3;
        private const byte FRAME_LEAVE = 4;
        private const byte FRAME_HEARTBEAT = 5;
        private const byte FRAME_DATA_UNRELIABLE = 10;
        private const byte FRAME_DATA_RELIABLE = 11;
        private const byte FRAME_ACK = 12;

        private const double HEARTBEAT_INTERVAL_SEC = 0.5;
        private const double PEER_TIMEOUT_SEC = 20.0;
        private const double RETRY_INTERVAL_SEC = 0.1;
        private const int MAX_RETRIES = 20;
        private const double JOIN_RETRY_INTERVAL_SEC = 0.5;
        private const double JOIN_TIMEOUT_SEC = 10.0;

        private sealed class PeerEntry
        {
            public ulong PeerId;
            public string DisplayName;
            public IPEndPoint EndPoint;
            public double LastSeenSec;
            public HashSet<uint> SeenReliableSeqs = new HashSet<uint>();
        }

        private sealed class PendingReliable
        {
            public ulong TargetPeerId;
            public IPEndPoint EndPoint;
            public uint Seq;
            public byte[] FrameBytes;
            public double LastSentSec;
            public int Retries;
        }

        private UdpClient _socket;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private bool _inLobby;
        private bool _isHost;
        private ulong _localPeerId;
        private ulong _hostPeerId;
        private ulong _lobbyId;
        private string _localName = "LocalPlayer";
        private int _maxMembers = 4;
        private uint _nextSeq = 1;
        private double _lastHeartbeatSec;
        private IPEndPoint _hostEndPoint;
        private bool _joining;
        private double _joinStartSec;
        private double _lastJoinSendSec;
        private byte[] _joinFrameBytes;

        public Action<string> LogCallback;

        private readonly Dictionary<ulong, PeerEntry> _peers = new Dictionary<ulong, PeerEntry>();
        private readonly List<LobbyMemberInfo> _clientRoster = new List<LobbyMemberInfo>();
        private readonly List<PendingReliable> _pendingReliable = new List<PendingReliable>();
        private readonly HashSet<uint> _clientSeenReliable = new HashSet<uint>();

        public string TransportName { get { return "Local UDP"; } }
        public bool IsAvailable { get { return true; } }
        public bool IsInLobby { get { return _inLobby; } }
        public bool IsConnecting { get { return _joining && !_inLobby; } }
        public bool IsHost { get { return _isHost; } }
        public ulong LocalPeerId { get { return _localPeerId; } }
        public ulong HostPeerId { get { return _hostPeerId; } }
        public ulong LobbyId { get { return _lobbyId; } }
        public string LocalDisplayName { get { return _localName; } }
        public bool SupportsSteamFriends { get { return false; } }

        public event PacketReceivedHandler OnPacketReceived;
        public event PeerEventHandler OnPeerJoined;
        public event PeerEventHandler OnPeerLeft;
        public event LobbyEventHandler OnLobbyCreated;
        public event LobbyEventHandler OnLobbyJoined;
        public event Action OnLobbyLeft;
        public event Action OnRosterUpdated;

        private double NowSec { get { return _clock.Elapsed.TotalSeconds; } }

        public void HostLocal(int port, string displayName, int maxMembers = 4)
        {
            LeaveLobby();
            _localName = string.IsNullOrEmpty(displayName) ? "Host" : displayName;
            _maxMembers = maxMembers;

            try
            {
                _socket = new UdpClient(new IPEndPoint(IPAddress.Any, port));
                _socket.Client.Blocking = false;
                ConfigureSocket();
            }
            catch (Exception ex)
            {
                if (OnLobbyCreated != null) OnLobbyCreated(0, false, "Failed to bind port " + port + ": " + ex.Message);
                return;
            }

            _localPeerId = GeneratePeerId();
            _hostPeerId = _localPeerId;
            _lobbyId = (ulong)port;
            _isHost = true;
            _inLobby = true;
            _joining = false;
            _lastHeartbeatSec = NowSec;
            _peers.Clear();
            _pendingReliable.Clear();

            Log("Hosting UDP lobby on 0.0.0.0:" + port + " (LAN IP: " + GetLocalLanAddress() + ")");
            if (OnLobbyCreated != null) OnLobbyCreated(_lobbyId, true, "Hosting UDP on " + GetLocalLanAddress() + ":" + port);
            if (OnRosterUpdated != null) OnRosterUpdated();
        }

        public void JoinLocal(string ip, int port, string displayName)
        {
            LeaveLobby();
            _localName = string.IsNullOrEmpty(displayName) ? "Client" : displayName;

            IPAddress addr;
            if (!IPAddress.TryParse(ip, out addr))
            {
                try
                {
                    IPAddress[] addrs = Dns.GetHostAddresses(ip);
                    addr = null;
                    if (addrs != null)
                    {
                        for (int i = 0; i < addrs.Length; i++)
                        {
                            if (addrs[i].AddressFamily == AddressFamily.InterNetwork)
                            {
                                addr = addrs[i];
                                break;
                            }
                        }
                    }
                    if (addr == null)
                    {
                        if (OnLobbyJoined != null) OnLobbyJoined(0, false, "Cannot resolve IPv4 host: " + ip);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    if (OnLobbyJoined != null) OnLobbyJoined(0, false, "DNS error: " + ex.Message);
                    return;
                }
            }

            try
            {
                _socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
                _socket.Client.Blocking = false;
                ConfigureSocket();
            }
            catch (Exception ex)
            {
                if (OnLobbyJoined != null) OnLobbyJoined(0, false, "Failed to open UDP socket: " + ex.Message);
                return;
            }

            _hostEndPoint = new IPEndPoint(addr, port);
            _localPeerId = GeneratePeerId();
            _isHost = false;
            _lobbyId = (ulong)port;
            _joining = true;
            _joinStartSec = NowSec;
            _lastJoinSendSec = NowSec;
            _lastHeartbeatSec = NowSec;
            _clientRoster.Clear();
            _clientSeenReliable.Clear();
            _pendingReliable.Clear();

            NetWriter w = new NetWriter(64);
            w.WriteByte(FRAME_JOIN);
            w.WriteULong(_localPeerId);
            w.WriteString(_localName);
            _joinFrameBytes = w.ToArray();
            Log("Sending UDP JOIN to " + _hostEndPoint + " as " + _localName);
            SendRaw(_joinFrameBytes, _hostEndPoint);
        }

        public static string GetLocalLanAddress()
        {
            try
            {
                // Non-sending UDP connect trick asks OS routing table for preferred LAN IPv4 address
                using (Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect("8.8.8.8", 65530);
                    IPEndPoint ep = s.LocalEndPoint as IPEndPoint;
                    if (ep != null && !IPAddress.IsLoopback(ep.Address))
                    {
                        return ep.Address.ToString();
                    }
                }
            }
            catch { }
            try
            {
                IPAddress[] addrs = Dns.GetHostAddresses(Dns.GetHostName());
                for (int i = 0; i < addrs.Length; i++)
                {
                    if (addrs[i].AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addrs[i]))
                    {
                        return addrs[i].ToString();
                    }
                }
            }
            catch { }
            return "127.0.0.1";
        }

        private void Log(string msg)
        {
            if (LogCallback != null)
            {
                LogCallback("[UDP] " + msg);
            }
        }

        private void ConfigureSocket()
        {
            try
            {
                // Ignore ICMP Port Unreachable resets on Windows UDP sockets
                if (System.Environment.OSVersion.Platform == PlatformID.Win32NT)
                {
                    const int SIO_UDP_CONNRESET = -1744830452;
                    _socket.Client.IOControl((IOControlCode)SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null);
                }
            }
            catch { }
        }

        public void CreateLobby(bool friendsOnly, int maxMembers)
        {
            HostLocal(NetConstants.DEFAULT_LOCAL_PORT, _localName, maxMembers);
        }

        public void JoinLobby(ulong lobbyId)
        {
            JoinLocal("127.0.0.1", (int)lobbyId, _localName);
        }

        public void LeaveLobby()
        {
            if (_socket != null)
            {
                try
                {
                    NetWriter w = new NetWriter(16);
                    w.WriteByte(FRAME_LEAVE);
                    w.WriteULong(_localPeerId);
                    byte[] bytes = w.ToArray();
                    if (_isHost)
                    {
                        foreach (PeerEntry p in _peers.Values)
                        {
                            SendRaw(bytes, p.EndPoint);
                        }
                    }
                    else if (_hostEndPoint != null)
                    {
                        SendRaw(bytes, _hostEndPoint);
                    }
                }
                catch { }
                try { _socket.Close(); } catch { }
                _socket = null;
            }

            bool wasInLobby = _inLobby;
            _inLobby = false;
            _isHost = false;
            _joining = false;
            _joinFrameBytes = null;
            _hostPeerId = 0;
            _lobbyId = 0;
            _hostEndPoint = null;
            _peers.Clear();
            _clientRoster.Clear();
            _pendingReliable.Clear();
            _clientSeenReliable.Clear();

            if (wasInLobby && OnLobbyLeft != null) OnLobbyLeft();
        }

        public void SetLobbyJoinable(bool joinable) { }
        public void SetLobbyData(string key, string value) { }

        public List<LobbyMemberInfo> GetLobbyMembers()
        {
            if (_isHost)
            {
                List<LobbyMemberInfo> list = new List<LobbyMemberInfo>();
                list.Add(new LobbyMemberInfo { PeerId = _localPeerId, DisplayName = _localName, IsHost = true });
                foreach (PeerEntry p in _peers.Values)
                {
                    list.Add(new LobbyMemberInfo { PeerId = p.PeerId, DisplayName = p.DisplayName, IsHost = false });
                }
                return list;
            }
            return new List<LobbyMemberInfo>(_clientRoster);
        }

        public void OpenInviteOverlay() { }
        public List<FriendInfo> GetOnlineFriends() { return new List<FriendInfo>(); }
        public bool InviteFriend(ulong friendSteamId) { return false; }

        public void SendToPeer(ulong peerId, byte[] data, int length, int channel, bool reliable)
        {
            if (_socket == null || peerId == 0 || peerId == _localPeerId) return;

            IPEndPoint ep = null;
            if (_isHost)
            {
                PeerEntry entry;
                if (_peers.TryGetValue(peerId, out entry)) ep = entry.EndPoint;
            }
            else if (peerId == _hostPeerId)
            {
                ep = _hostEndPoint;
            }
            if (ep == null) return;

            uint seq = _nextSeq++;
            NetWriter w = new NetWriter(length + 16);
            w.WriteByte(reliable ? FRAME_DATA_RELIABLE : FRAME_DATA_UNRELIABLE);
            w.WriteULong(_localPeerId);
            w.WriteByte((byte)channel);
            w.WriteUInt(seq);
            w.WriteBytes(data, 0, length);
            byte[] frame = w.ToArray();

            SendRaw(frame, ep);
            if (reliable)
            {
                _pendingReliable.Add(new PendingReliable
                {
                    TargetPeerId = peerId,
                    EndPoint = ep,
                    Seq = seq,
                    FrameBytes = frame,
                    LastSentSec = NowSec,
                    Retries = 0
                });
            }
        }

        public void Broadcast(byte[] data, int length, int channel, bool reliable)
        {
            if (_socket == null) return;
            if (_isHost)
            {
                foreach (PeerEntry p in _peers.Values)
                {
                    SendToPeer(p.PeerId, data, length, channel, reliable);
                }
            }
            else if (_hostPeerId != 0)
            {
                SendToPeer(_hostPeerId, data, length, channel, reliable);
            }
        }

        public void Tick()
        {
            if (_socket == null) return;
            double now = NowSec;

            // Drain incoming datagrams
            int safety = 0;
            while (safety < 256 && _socket != null)
            {
                safety++;
                try
                {
                    if (_socket.Available <= 0) break;
                    IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] raw = _socket.Receive(ref remote);
                    if (raw != null && raw.Length >= 1)
                    {
                        HandleFrame(raw, remote, now);
                    }
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }

            if (_socket == null) return;

            // Retry UDP JOIN handshake until accepted or timed out
            if (_joining && !_inLobby && _hostEndPoint != null && _joinFrameBytes != null)
            {
                if (now - _joinStartSec >= JOIN_TIMEOUT_SEC)
                {
                    string epStr = _hostEndPoint.ToString();
                    int epPort = _hostEndPoint.Port;
                    Log("JOIN timed out after " + JOIN_TIMEOUT_SEC + "s connecting to " + epStr);
                    LeaveLobby();
                    if (OnLobbyJoined != null)
                    {
                        OnLobbyJoined(0, false, "Timed out connecting to " + epStr + " (check Firewall UDP port " + epPort + ")");
                    }
                    return;
                }
                if (now - _lastJoinSendSec >= JOIN_RETRY_INTERVAL_SEC)
                {
                    _lastJoinSendSec = now;
                    SendRaw(_joinFrameBytes, _hostEndPoint);
                }
            }

            // Retry unacked reliable frames
            for (int i = _pendingReliable.Count - 1; i >= 0; i--)
            {
                PendingReliable pr = _pendingReliable[i];
                if (now - pr.LastSentSec >= RETRY_INTERVAL_SEC)
                {
                    if (pr.Retries >= MAX_RETRIES)
                    {
                        _pendingReliable.RemoveAt(i);
                        continue;
                    }
                    pr.Retries++;
                    pr.LastSentSec = now;
                    SendRaw(pr.FrameBytes, pr.EndPoint);
                }
            }

            // Heartbeats & timeouts
            if (_inLobby && now - _lastHeartbeatSec >= HEARTBEAT_INTERVAL_SEC)
            {
                _lastHeartbeatSec = now;
                NetWriter w = new NetWriter(16);
                w.WriteByte(FRAME_HEARTBEAT);
                w.WriteULong(_localPeerId);
                byte[] hb = w.ToArray();
                if (_isHost)
                {
                    foreach (PeerEntry p in _peers.Values) SendRaw(hb, p.EndPoint);
                }
                else if (_hostEndPoint != null)
                {
                    SendRaw(hb, _hostEndPoint);
                }
            }

            if (_isHost)
            {
                List<ulong> timedOut = null;
                foreach (PeerEntry p in _peers.Values)
                {
                    if (now - p.LastSeenSec > PEER_TIMEOUT_SEC)
                    {
                        if (timedOut == null) timedOut = new List<ulong>();
                        timedOut.Add(p.PeerId);
                    }
                }
                if (timedOut != null)
                {
                    foreach (ulong id in timedOut)
                    {
                        PeerEntry pe;
                        if (_peers.TryGetValue(id, out pe))
                        {
                            Log("Peer timed out after " + PEER_TIMEOUT_SEC + "s: " + pe.DisplayName + " (" + pe.EndPoint + ")");
                        }
                        RemovePeer(id);
                    }
                }
            }
            else if (_inLobby && now - _lastHeartbeatSec < HEARTBEAT_INTERVAL_SEC)
            {
                // Client timeout checked via peer entry in _clientLastHostSeen if desired
            }
        }

        private void HandleFrame(byte[] raw, IPEndPoint remote, double now)
        {
            NetReader r = new NetReader(raw);
            byte kind = r.ReadByte();

            switch (kind)
            {
                case FRAME_JOIN:
                    if (_isHost && r.Remaining >= 10)
                    {
                        ulong peerId = r.ReadULong();
                        string name = r.ReadString();
                        if (_peers.Count + 1 >= _maxMembers && !_peers.ContainsKey(peerId))
                        {
                            NetWriter rej = new NetWriter(32);
                            rej.WriteByte(FRAME_JOIN_ACK);
                            rej.WriteBool(false);
                            rej.WriteULong(_hostPeerId);
                            rej.WriteString("Lobby full");
                            SendRaw(rej.ToArray(), remote);
                            return;
                        }
                        bool isNew = !_peers.ContainsKey(peerId);
                        _peers[peerId] = new PeerEntry
                        {
                            PeerId = peerId,
                            DisplayName = string.IsNullOrEmpty(name) ? "Client" : name,
                            EndPoint = remote,
                            LastSeenSec = now
                        };
                        if (isNew) Log("Accepted JOIN from " + _peers[peerId].DisplayName + " (" + remote + ")");

                        NetWriter ack = new NetWriter(32);
                        ack.WriteByte(FRAME_JOIN_ACK);
                        ack.WriteBool(true);
                        ack.WriteULong(_hostPeerId);
                        ack.WriteString("OK");
                        SendRaw(ack.ToArray(), remote);

                        BroadcastHostRoster();
                        if (isNew && OnPeerJoined != null) OnPeerJoined(peerId, _peers[peerId].DisplayName);
                        if (OnRosterUpdated != null) OnRosterUpdated();
                    }
                    break;

                case FRAME_JOIN_ACK:
                    if (!_isHost && r.Remaining >= 11)
                    {
                        bool ok = r.ReadBool();
                        ulong hostId = r.ReadULong();
                        string msg = r.ReadString();
                        if (ok)
                        {
                            _hostPeerId = hostId;
                            _hostEndPoint = remote;
                            _joining = false;
                            _joinFrameBytes = null;
                            _inLobby = true;
                            Log("Joined UDP lobby at " + remote);
                            if (OnLobbyJoined != null) OnLobbyJoined(_lobbyId, true, msg);
                        }
                        else
                        {
                            _joining = false;
                            Log("JOIN rejected by " + remote + ": " + msg);
                            LeaveLobby();
                            if (OnLobbyJoined != null) OnLobbyJoined(0, false, msg);
                        }
                    }
                    break;

                case FRAME_ROSTER:
                    if (!_isHost && r.Remaining >= 1)
                    {
                        byte count = r.ReadByte();
                        _clientRoster.Clear();
                        for (int i = 0; i < count; i++)
                        {
                            ulong pid = r.ReadULong();
                            string pName = r.ReadString();
                            bool isHost = r.ReadBool();
                            _clientRoster.Add(new LobbyMemberInfo { PeerId = pid, DisplayName = pName, IsHost = isHost });
                        }
                        if (OnRosterUpdated != null) OnRosterUpdated();
                    }
                    break;

                case FRAME_LEAVE:
                    if (r.Remaining >= 8)
                    {
                        ulong senderId = r.ReadULong();
                        if (_isHost)
                        {
                            RemovePeer(senderId);
                        }
                        else if (senderId == _hostPeerId)
                        {
                            LeaveLobby();
                        }
                    }
                    break;

                case FRAME_HEARTBEAT:
                    if (_isHost && r.Remaining >= 8)
                    {
                        ulong senderId = r.ReadULong();
                        PeerEntry p;
                        if (_peers.TryGetValue(senderId, out p)) p.LastSeenSec = now;
                    }
                    break;

                case FRAME_ACK:
                    if (r.Remaining >= 12)
                    {
                        ulong senderId = r.ReadULong();
                        uint ackSeq = r.ReadUInt();
                        if (_isHost)
                        {
                            PeerEntry p;
                            if (_peers.TryGetValue(senderId, out p)) p.LastSeenSec = now;
                        }
                        for (int i = _pendingReliable.Count - 1; i >= 0; i--)
                        {
                            if (_pendingReliable[i].TargetPeerId == senderId && _pendingReliable[i].Seq == ackSeq)
                            {
                                _pendingReliable.RemoveAt(i);
                            }
                        }
                    }
                    break;

                case FRAME_DATA_UNRELIABLE:
                case FRAME_DATA_RELIABLE:
                    if (r.Remaining >= 13)
                    {
                        ulong senderId = r.ReadULong();
                        int channel = r.ReadByte();
                        uint seq = r.ReadUInt();
                        byte[] payload = r.ReadBytes(r.Remaining);

                        if (_isHost)
                        {
                            PeerEntry p;
                            if (_peers.TryGetValue(senderId, out p)) p.LastSeenSec = now;
                        }

                        if (kind == FRAME_DATA_RELIABLE)
                        {
                            NetWriter ack = new NetWriter(16);
                            ack.WriteByte(FRAME_ACK);
                            ack.WriteULong(_localPeerId);
                            ack.WriteUInt(seq);
                            SendRaw(ack.ToArray(), remote);

                            bool duplicate = false;
                            if (_isHost)
                            {
                                PeerEntry p;
                                if (_peers.TryGetValue(senderId, out p))
                                {
                                    duplicate = !p.SeenReliableSeqs.Add(seq);
                                }
                            }
                            else
                            {
                                duplicate = !_clientSeenReliable.Add(seq);
                            }
                            if (duplicate) return;
                        }

                        if (OnPacketReceived != null)
                        {
                            OnPacketReceived(senderId, payload, payload.Length, channel);
                        }
                    }
                    break;
            }
        }

        private void RemovePeer(ulong peerId)
        {
            PeerEntry entry;
            if (!_peers.TryGetValue(peerId, out entry)) return;
            _peers.Remove(peerId);
            for (int i = _pendingReliable.Count - 1; i >= 0; i--)
            {
                if (_pendingReliable[i].TargetPeerId == peerId) _pendingReliable.RemoveAt(i);
            }
            BroadcastHostRoster();
            if (OnPeerLeft != null) OnPeerLeft(peerId, entry.DisplayName);
            if (OnRosterUpdated != null) OnRosterUpdated();
        }

        private void BroadcastHostRoster()
        {
            List<LobbyMemberInfo> members = GetLobbyMembers();
            NetWriter w = new NetWriter(256);
            w.WriteByte(FRAME_ROSTER);
            w.WriteByte((byte)members.Count);
            for (int i = 0; i < members.Count; i++)
            {
                w.WriteULong(members[i].PeerId);
                w.WriteString(members[i].DisplayName ?? string.Empty);
                w.WriteBool(members[i].IsHost);
            }
            byte[] bytes = w.ToArray();
            foreach (PeerEntry p in _peers.Values)
            {
                SendRaw(bytes, p.EndPoint);
            }
        }

        private void SendRaw(byte[] data, IPEndPoint ep)
        {
            try
            {
                if (_socket != null && ep != null)
                {
                    _socket.Send(data, data.Length, ep);
                }
            }
            catch (Exception ex)
            {
                Log("SendRaw error to " + ep + ": " + ex.Message);
            }
        }

        private static ulong GeneratePeerId()
        {
            byte[] buf = Guid.NewGuid().ToByteArray();
            ulong id = BitConverter.ToUInt64(buf, 0);
            return id == 0 ? 1UL : id;
        }

        public void Dispose()
        {
            LeaveLobby();
        }
    }
}
