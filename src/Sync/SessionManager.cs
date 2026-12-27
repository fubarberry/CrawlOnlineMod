using System;
using System.Collections.Generic;
using System.Reflection;
using CrawlOnline.Net;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CrawlOnline.Sync
{
    public enum SessionState
    {
        Offline,
        InLobby,
        LoadingScene,
        InGame
    }

    /// <summary>
    /// Orchestrates lobby membership, deterministic slot assignments (0..3 -> Controller1..4),
    /// ready checks, scene barriers, RNG seeding, ping measurement, and synchronized input flow.
    /// </summary>
    public sealed class SessionManager
    {
        private const float INPUT_SEND_INTERVAL = 1f / 60f;
        private const float RTT_EMA_ALPHA = 0.25f;

        private INetworkTransport _transport;
        private readonly InputBuffer _inputBuffer = new InputBuffer();
        private readonly RosterSlotData[] _slots = new RosterSlotData[NetConstants.MAX_PLAYERS];
        private readonly ResolvedInput[] _currentResolvedInputs = new ResolvedInput[NetConstants.MAX_PLAYERS];
        private readonly InputFrame[] _outboundFrames = new InputFrame[NetConstants.MAX_INPUT_REDUNDANCY];
        private readonly byte[] _hostPendingWireDown = new byte[NetConstants.MAX_PLAYERS];
        private readonly BundledTickFrames[] _hostBundleHistory = new BundledTickFrames[NetConstants.MAX_HOST_INPUT_REDUNDANCY];
        private int _hostBundleCount;
        private readonly float[] _smoothedRttMs = new float[NetConstants.MAX_PLAYERS];
        private readonly bool[] _hasRttSample = new bool[NetConstants.MAX_PLAYERS];
        private readonly HashSet<ulong> _sceneReadyPeers = new HashSet<ulong>();

        private SessionState _state = SessionState.Offline;
        private int _localSlot = -1;
        private int _masterSeed;
        private int _currentLevelSeed;
        private uint _localTick;
        private uint _serverTick;
        private uint _lastServerInputTick;
        private byte _localPredLastButtons;
        private byte _pendingSendButtonsDown;
        private float _inputSendAccum;
        private bool _localPredictionEnabled = true;
        private BotDifficulty _botDifficulty = BotDifficulty.Easy;
        private string _currentSceneName = "SceneMenuMain";
        private bool _isHostInitiatedSceneLoad;
        private bool _isApplyingHostPause;
        private float _sceneBarrierStartTime;
        private float _lastPingTime;
        private uint _pingSeq;
        private string _statusMessage = string.Empty;

        private static readonly FieldInfo FiMenuAttractMode = AccessTools.Field(typeof(SystemMenu), "m_attractMode");
        private static readonly FieldInfo FiMenuChallengeMode = AccessTools.Field(typeof(SystemMenu), "m_challengeMode");
        private static readonly FieldInfo FiGameEnvOrder = AccessTools.Field(typeof(SystemGame), "m_environmentOrder");
        private static readonly FieldInfo FiGameBossOrder = AccessTools.Field(typeof(SystemGame), "m_bossOrder");
        private static readonly FieldInfo FiGameUsedLevelNames = AccessTools.Field(typeof(SystemGame), "m_usedLevelNames");
        private static readonly FieldInfo FiUnlocksUserId = AccessTools.Field(typeof(SystemUnlocks), "m_userIdTracking");

        public SessionState State { get { return _state; } }
        public INetworkTransport Transport { get { return _transport; } }
        public InputBuffer Inputs { get { return _inputBuffer; } }
        public int LocalSlot { get { return _localSlot; } }
        public int MasterSeed { get { return _masterSeed; } }
        public int CurrentLevelSeed { get { return _currentLevelSeed; } }
        public uint ServerTick { get { return _serverTick; } }
        public string StatusMessage { get { return _statusMessage; } }
        public bool IsHost { get { return _transport != null && _transport.IsInLobby && _transport.IsHost; } }
        public bool IsClient { get { return _transport != null && _transport.IsInLobby && !_transport.IsHost; } }
        public bool IsInLobbyOrGame { get { return _state != SessionState.Offline; } }
        public bool IsInGameOrLoading { get { return _state == SessionState.InGame || _state == SessionState.LoadingScene; } }
        public bool IsHostInitiatedSceneLoad { get { return _isHostInitiatedSceneLoad; } }
        public bool IsApplyingHostPause { get { return _isApplyingHostPause; } }
        public bool LocalPredictionEnabled
        {
            get { return _localPredictionEnabled; }
            set { _localPredictionEnabled = value; }
        }
        public BotDifficulty BotDifficulty
        {
            get { return _botDifficulty; }
            set { _botDifficulty = value; }
        }
        public string CurrentSceneName { get { return _currentSceneName; } }
        public bool IsLocalPredictionActiveNow { get { return _localPredictionEnabled && _currentSceneName == "SceneGame"; } }

        public event Action<PacketType, ulong, NetReader> OnWorldPacket;
        public event Action OnSessionChanged;
        public event Action<ulong, string> OnPeerSceneLoaded;
        public event Action OnSceneLoadStarting;
        public event Action OnPreSceneTransition;

        public SessionManager()
        {
            ClearSlots();
        }

        public RosterSlotData GetSlot(int index)
        {
            if (index < 0 || index >= NetConstants.MAX_PLAYERS) return new RosterSlotData();
            return _slots[index];
        }

        public ResolvedInput GetResolvedInput(int slot)
        {
            if (slot < 0 || slot >= NetConstants.MAX_PLAYERS) return new ResolvedInput();
            return _currentResolvedInputs[slot];
        }

        public ResolvedInput ConsumeResolvedInput(int slot)
        {
            if (slot < 0 || slot >= NetConstants.MAX_PLAYERS) return new ResolvedInput();
            if (IsClient)
            {
                if (slot == _localSlot && IsLocalPredictionActiveNow)
                {
                    // Drain host echoes so stale edges don't build up if prediction is toggled off later
                    _inputBuffer.ConsumeLatest(slot);
                    ResolvedInput pred = _currentResolvedInputs[slot];
                    _currentResolvedInputs[slot].ButtonsDown = 0;
                    _currentResolvedInputs[slot].ButtonsUp = 0;
                    return pred;
                }
                return _inputBuffer.ConsumeLatest(slot);
            }
            ResolvedInput ri = _currentResolvedInputs[slot];
            _currentResolvedInputs[slot].ButtonsDown = 0;
            _currentResolvedInputs[slot].ButtonsUp = 0;
            return ri;
        }

        public float GetHostRttSeconds()
        {
            if (IsHost || !IsClient || _transport == null) return 0f;
            int hostSlot = FindSlotByPeer(_transport.HostPeerId);
            if (hostSlot < 0 && _slots[0].Occupied && _slots[0].IsHost) hostSlot = 0;
            if (hostSlot < 0) return 0f;
            float ms = _hasRttSample[hostSlot] ? _smoothedRttMs[hostSlot] : _slots[hostSlot].PingMs;
            return Mathf.Max(0f, ms * 0.001f);
        }

        public void SetTransport(INetworkTransport transport)
        {
            if (_transport != null)
            {
                _transport.OnPacketReceived -= HandlePacket;
                _transport.OnPeerJoined -= HandlePeerJoined;
                _transport.OnPeerLeft -= HandlePeerLeft;
                _transport.OnLobbyCreated -= HandleLobbyCreated;
                _transport.OnLobbyJoined -= HandleLobbyJoined;
                _transport.OnLobbyLeft -= HandleLobbyLeft;
                _transport.OnRosterUpdated -= HandleRosterUpdated;
                if (_transport.IsInLobby) _transport.LeaveLobby();
            }

            _transport = transport;
            if (_transport != null)
            {
                _transport.OnPacketReceived += HandlePacket;
                _transport.OnPeerJoined += HandlePeerJoined;
                _transport.OnPeerLeft += HandlePeerLeft;
                _transport.OnLobbyCreated += HandleLobbyCreated;
                _transport.OnLobbyJoined += HandleLobbyJoined;
                _transport.OnLobbyLeft += HandleLobbyLeft;
                _transport.OnRosterUpdated += HandleRosterUpdated;
            }
        }

        public void SetStatus(string msg)
        {
            _statusMessage = msg ?? string.Empty;
        }

        public void ToggleLocalReady()
        {
            if (_transport == null || !_transport.IsInLobby || _localSlot < 0) return;
            bool next = !_slots[_localSlot].IsReady;
            _slots[_localSlot].IsReady = next;

            if (IsHost)
            {
                BroadcastRoster();
            }
            else
            {
                byte[] pkt = NetProtocol.WriteLobbyReady(next);
                _transport.SendToPeer(_transport.HostPeerId, pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
            }
            RaiseChanged();
        }

        public void ToggleBotSlot(int slotIndex)
        {
            if (!IsHost || slotIndex <= 0 || slotIndex >= NetConstants.MAX_PLAYERS) return;
            if (_slots[slotIndex].Occupied && !_slots[slotIndex].IsBot) return;

            if (_slots[slotIndex].IsBot)
            {
                _slots[slotIndex] = new RosterSlotData { SlotIndex = (byte)slotIndex };
            }
            else
            {
                _slots[slotIndex] = new RosterSlotData
                {
                    SlotIndex = (byte)slotIndex,
                    DisplayName = "BOT " + (slotIndex + 1),
                    Occupied = true,
                    IsBot = true,
                    IsReady = true
                };
            }
            BroadcastRoster();
            RaiseChanged();
        }

        public void SetBotDifficulty(BotDifficulty difficulty)
        {
            if (!IsHost) return;
            _botDifficulty = difficulty;
            if (CrawlOnlinePlugin.BotDifficulty != null)
            {
                CrawlOnlinePlugin.BotDifficulty.Value = difficulty;
            }
            ApplyBotDifficultyToCrawl();
            BroadcastRoster();
            RaiseChanged();
        }

        public void ApplyBotDifficultyToCrawl()
        {
            if (Singleton<SystemBot>.HasInstance())
            {
                Singleton<SystemBot>.Get.SetDifficulty((SystemBot.eDifficulty)BotDifficultyTuning.GetCrawlNativeLevel(_botDifficulty));
            }
        }

        public int GetOccupiedCount()
        {
            int count = 0;
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                if (_slots[i].Occupied) count++;
            }
            return count;
        }

        public int GetHumanCount()
        {
            int count = 0;
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                if (_slots[i].Occupied && !_slots[i].IsBot) count++;
            }
            return count;
        }

        public bool CanStartMatch()
        {
            if (!IsHost || _state != SessionState.InLobby) return false;
            return GetOccupiedCount() >= 2;
        }

        public void StartMatchFromLobby()
        {
            if (!IsHost) return;
            if (GetOccupiedCount() < 2)
            {
                SetStatus("Need at least 2 players (or add a Bot).");
                return;
            }

            _masterSeed = System.Environment.TickCount ^ Guid.NewGuid().GetHashCode();
            _currentLevelSeed = ComputeLevelSeed(_masterSeed, 1);
            _localTick = 0;
            _serverTick = 0;
            _lastServerInputTick = 0;
            _inputBuffer.Reset();
            ResetInputPacing();

            _transport.SetLobbyJoinable(false);
            ApplyRosterToCrawl();

            string startScene = "SceneGame";
            byte[] pkt = NetProtocol.WriteStartMatch(_masterSeed, _slots, startScene, _botDifficulty);
            _transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);

            BeginSceneLoad(startScene, _currentLevelSeed, 1);
        }

        public void HostBroadcastSceneLoad(string sceneName, int levelIndex)
        {
            if (!IsHost) return;
            if (OnPreSceneTransition != null) OnPreSceneTransition();
            int seed = ComputeLevelSeed(_masterSeed, levelIndex ^ StableStringHash(sceneName));
            _currentLevelSeed = seed;
            ResetInputPacing();
            if (OnSceneLoadStarting != null) OnSceneLoadStarting();
            byte[] pkt = NetProtocol.WriteLoadScene(sceneName, seed, levelIndex);
            _transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
            _sceneReadyPeers.Clear();
            _sceneBarrierStartTime = Time.realtimeSinceStartup;
            _state = SessionState.LoadingScene;
            UnityEngine.Random.InitState(seed);
            RaiseChanged();
        }

        public void ReturnToLobby()
        {
            if (!IsHost || !IsInGameOrLoading) return;
            _transport.SetLobbyJoinable(true);
            byte[] pkt = NetProtocol.WriteLoadScene("SceneMenuMain", _masterSeed, 0);
            _transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
            BeginSceneLoad("SceneMenuMain", _masterSeed, 0);
        }

        public void OnLocalSceneLoaded(string sceneName)
        {
            if (!IsInGameOrLoading) return;
            _currentSceneName = sceneName ?? string.Empty;
            CrawlOnlinePlugin.Log.LogInfo("[Session] Scene loaded: " + sceneName + " (seed=" + _currentLevelSeed + ")");

            if (sceneName == "SceneMenuMain")
            {
                _state = SessionState.InLobby;
                _sceneReadyPeers.Clear();
                for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
                {
                    if (_slots[i].Occupied && !_slots[i].IsHost && !_slots[i].IsBot)
                    {
                        _slots[i].IsReady = false;
                    }
                }
                if (IsHost)
                {
                    _transport.SetLobbyJoinable(true);
                    BroadcastRoster();
                }
                SetStatus("Returned to lobby.");
                RaiseChanged();
                return;
            }

            if (IsHost)
            {
                _sceneReadyPeers.Add(_transport.LocalPeerId);
                CheckSceneBarrier();
            }
            else if (IsClient)
            {
                byte[] pkt = NetProtocol.WriteSceneLoaded(sceneName);
                _transport.SendToPeer(_transport.HostPeerId, pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
                _state = SessionState.InGame;
                RaiseChanged();
            }
        }

        public void RequestPauseToggle(bool pause)
        {
            if (!IsInGameOrLoading) return;
            if (IsHost)
            {
                byte[] pkt = NetProtocol.WritePauseState(pause, _localSlot);
                _transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
                ApplyPauseLocally(pause);
            }
        }

        public void SubmitLocalPhysicalInput(byte buttons, float axisX, float axisY)
        {
            if (_state != SessionState.InGame || _transport == null || !_transport.IsInLobby || _localSlot < 0)
            {
                return;
            }

            byte prevLocal = _localPredLastButtons;
            _localPredLastButtons = buttons;
            byte localDown = (byte)(buttons & ~prevLocal);
            byte localUp = (byte)(~buttons & prevLocal);
            _pendingSendButtonsDown |= localDown;

            _inputSendAccum += Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            bool shouldSendNet = _inputSendAccum >= INPUT_SEND_INTERVAL;
            if (shouldSendNet)
            {
                _inputSendAccum = Mathf.Min(_inputSendAccum - INPUT_SEND_INTERVAL, INPUT_SEND_INTERVAL);
            }

            if (IsHost)
            {
                _localTick++;
                InputFrame frame = InputFrame.FromAxes(_localTick, buttons, axisX, axisY);
                _inputBuffer.PushLocalFrame(frame);
                _inputBuffer.IngestFrame(_localSlot, frame);

                for (int s = 0; s < NetConstants.MAX_PLAYERS; s++)
                {
                    if (_slots[s].Occupied && !_slots[s].IsBot)
                    {
                        ResolvedInput ri = _inputBuffer.ConsumeLatest(s);
                        _currentResolvedInputs[s] = ri;
                        _hostPendingWireDown[s] |= ri.ButtonsDown;
                    }
                    else
                    {
                        _currentResolvedInputs[s] = new ResolvedInput();
                        _hostPendingWireDown[s] = 0;
                    }
                }

                if (shouldSendNet)
                {
                    _serverTick++;
                    byte slotMask = 0;
                    InputFrame[] tickFrames = new InputFrame[NetConstants.MAX_PLAYERS];
                    for (int s = 0; s < NetConstants.MAX_PLAYERS; s++)
                    {
                        if (_slots[s].Occupied && !_slots[s].IsBot)
                        {
                            slotMask |= (byte)(1 << s);
                            ResolvedInput ri = _currentResolvedInputs[s];
                            byte wireButtons = (byte)(ri.Buttons | _hostPendingWireDown[s]);
                            _hostPendingWireDown[s] = 0;
                            tickFrames[s] = InputFrame.FromAxes(_serverTick, wireButtons, ri.MoveX, ri.MoveY);
                        }
                    }

                    for (int i = NetConstants.MAX_HOST_INPUT_REDUNDANCY - 1; i > 0; i--)
                    {
                        _hostBundleHistory[i] = _hostBundleHistory[i - 1];
                    }
                    _hostBundleHistory[0] = new BundledTickFrames { ServerTick = _serverTick, SlotFrames = tickFrames };
                    if (_hostBundleCount < NetConstants.MAX_HOST_INPUT_REDUNDANCY) _hostBundleCount++;

                    byte[] pkt = NetProtocol.WriteAllInputs(_hostBundleHistory, _hostBundleCount, slotMask);
                    _transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_UNRELIABLE, false);
                    _pendingSendButtonsDown = 0;
                }
            }
            else
            {
                // Immediate local input prediction for non-host players
                _currentResolvedInputs[_localSlot] = new ResolvedInput
                {
                    Buttons = buttons,
                    ButtonsDown = localDown,
                    ButtonsUp = localUp,
                    MoveX = axisX,
                    MoveY = axisY,
                    Tick = _localTick,
                    WasRepeated = false
                };

                if (shouldSendNet)
                {
                    _localTick++;
                    byte wireButtons = (byte)(buttons | _pendingSendButtonsDown);
                    _pendingSendButtonsDown = 0;
                    InputFrame frame = InputFrame.FromAxes(_localTick, wireButtons, axisX, axisY);
                    _inputBuffer.PushLocalFrame(frame);
                    int n = _inputBuffer.CopyRedundantLocalFrames(_outboundFrames);
                    byte[] pkt = NetProtocol.WriteClientInput((byte)_localSlot, _outboundFrames, n);
                    _transport.SendToPeer(_transport.HostPeerId, pkt, pkt.Length, NetConstants.CHANNEL_UNRELIABLE, false);
                }
            }
        }

        public void LeaveSession()
        {
            if (_transport != null && _transport.IsInLobby)
            {
                _transport.LeaveLobby();
            }
            ResetToOffline();
        }

        public void Tick()
        {
            if (_transport != null)
            {
                _transport.Tick();
            }

            if (_state == SessionState.LoadingScene && IsHost)
            {
                if (Time.realtimeSinceStartup - _sceneBarrierStartTime > 10f)
                {
                    CrawlOnlinePlugin.Log.LogWarning("[Session] Scene barrier timeout; proceeding.");
                    _state = SessionState.InGame;
                    RaiseChanged();
                }
            }

            float pingInterval = (_state == SessionState.InGame) ? 0.5f : 1.0f;
            if (_transport != null && _transport.IsInLobby && Time.realtimeSinceStartup - _lastPingTime >= pingInterval)
            {
                _lastPingTime = Time.realtimeSinceStartup;
                _pingSeq++;
                byte[] pkt = NetProtocol.WritePing(_pingSeq, Time.realtimeSinceStartup);
                if (IsHost)
                {
                    _transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_UNRELIABLE, false);
                }
                else if (_transport.HostPeerId != 0)
                {
                    _transport.SendToPeer(_transport.HostPeerId, pkt, pkt.Length, NetConstants.CHANNEL_UNRELIABLE, false);
                }
            }
        }

        public int GetAveragePingMs()
        {
            int sum = 0;
            int count = 0;
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                if (_slots[i].Occupied && !_slots[i].IsBot && _slots[i].PeerId != (_transport != null ? _transport.LocalPeerId : 0))
                {
                    sum += _slots[i].PingMs;
                    count++;
                }
            }
            return count > 0 ? (sum / count) : 0;
        }

        public static int ComputeLevelSeed(int masterSeed, int levelKey)
        {
            unchecked
            {
                int h = masterSeed;
                h = h * 397 ^ levelKey;
                h ^= (h << 13);
                h ^= (h >> 17);
                h ^= (h << 5);
                return h == 0 ? 1234567 : h;
            }
        }

        public static int StableStringHash(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            unchecked
            {
                int h = 17;
                for (int i = 0; i < s.Length; i++)
                {
                    h = h * 31 + s[i];
                }
                return h;
            }
        }

        public void ApplyRosterToCrawl()
        {
            if (!Singleton<SystemPlayers>.HasInstance()) return;

            // Seed RNG FIRST so every reset, weapon roll, monster deck, environment order, and boss order matches on all PCs
            UnityEngine.Random.InitState(_masterSeed);

            // Clear any Attract Mode or Challenge Mode left active from sitting on the title screen
            if (Singleton<SystemMenu>.HasInstance())
            {
                if (FiMenuAttractMode != null) FiMenuAttractMode.SetValue(Singleton<SystemMenu>.Instance, false);
                if (FiMenuChallengeMode != null) FiMenuChallengeMode.SetValue(Singleton<SystemMenu>.Instance, false);
            }
            SystemMain.SetAttractMode(false);
            SystemUnlocks.SetAttractMode(false);

            // Ensure a primary user exists so Crawl doesn't log "Unable to find user" warnings
            if (Singleton<SystemUsers>.HasInstance() && Singleton<SystemUsers>.Get.GetPrimaryUser() == null)
            {
                UserData u = Singleton<SystemUsers>.Get.AddUser(eController.None);
                if (u != null) u.SetPrimaryUser(true);
            }

            // Guard against null m_userIdTracking causing ArgumentNullException in SystemUnlocks.GetTrackingUserData()
            if (Singleton<SystemUnlocks>.HasInstance() && FiUnlocksUserId != null)
            {
                if (FiUnlocksUserId.GetValue(Singleton<SystemUnlocks>.Instance) == null)
                {
                    FiUnlocksUserId.SetValue(Singleton<SystemUnlocks>.Instance, "HACK");
                }
            }

            // Deterministically reset SystemGame (level=0, synced environment/boss decks & RoomStats)
            if (Singleton<SystemGame>.HasInstance())
            {
                SystemGame sg = Singleton<SystemGame>.Instance;
                sg.Reset();
                if (Singleton<Constants>.HasInstance())
                {
                    if (FiGameEnvOrder != null && Singleton<Constants>.Get.m_environments != null)
                        FiGameEnvOrder.SetValue(sg, new ShuffledIndex(Singleton<Constants>.Get.m_environments.Length));
                    if (FiGameBossOrder != null && Singleton<Constants>.Get.m_bosses != null)
                        FiGameBossOrder.SetValue(sg, new ShuffledIndex(Singleton<Constants>.Get.m_bosses.Length));
                }
                if (FiGameUsedLevelNames != null)
                {
                    HashSet<string> used = FiGameUsedLevelNames.GetValue(sg) as HashSet<string>;
                    if (used != null) used.Clear();
                }
                SystemGame.RoomStats.m_roomsSinceEnemies = 2;
                SystemGame.RoomStats.m_roomsSinceTraps = 2;
                SystemGame.RoomStats.m_roomsSinceStatues = 2;
                SystemGame.RoomStats.m_roomsSinceLocks = 2;
                SystemGame.RoomStats.m_roomsSincePickups = 2;
                SystemGame.RoomStats.m_averageSpawners.SetAverage((int)SystemBalance.EnemiesPerRoomAverage);
                SystemBalance.RoomsBetweenEnemies.Randomise();
                SystemBalance.RoomsBetweenTraps.Randomise();
                SystemBalance.RoomsBetweenStatues.Randomise();
                SystemBalance.RoomsBetweenLocks.Randomise();
                SystemBalance.RoomsBetweenPickups.Randomise();
            }

            // Reset SystemPlayers deterministically under _masterSeed before assigning online slots
            SystemPlayers sp = Singleton<SystemPlayers>.Get;
            sp.Reset();
            sp.UnassignAll();

            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                if (!_slots[i].Occupied) continue;
                if (_slots[i].IsBot)
                {
                    sp.AssignBot(i);
                }
                else
                {
                    sp.AssignPlayer(i, eController.Controller1 + i);
                }
                PlayerData pd = SystemPlayers.GetPlayer(i);
                if (pd != null)
                {
                    string safeName = _slots[i].DisplayName;
                    if (string.IsNullOrEmpty(safeName)) safeName = "P" + (i + 1);
                    if (safeName.Length > 12) safeName = safeName.Substring(0, 12);
                    pd.SetName(safeName);
                }
            }
            sp.OnPlayersConfirmed();
            ApplyBotDifficultyToCrawl();
            CrawlOnlinePlugin.Log.LogInfo("[Session] Applied roster to Crawl (" + GetOccupiedCount() + " active players, seed=" + _masterSeed + ", botDiff=" + _botDifficulty + ").");
        }

        private void BeginSceneLoad(string sceneName, int rngSeed, int levelIndex)
        {
            _currentLevelSeed = rngSeed;
            _state = SessionState.LoadingScene;
            _sceneReadyPeers.Clear();
            _sceneBarrierStartTime = Time.realtimeSinceStartup;
            ResetInputPacing();

            UnityEngine.Random.InitState(rngSeed);
            if (OnSceneLoadStarting != null) OnSceneLoadStarting();
            _isHostInitiatedSceneLoad = true;
            try
            {
                SystemMain.LoadLevel(sceneName);
            }
            finally
            {
                _isHostInitiatedSceneLoad = false;
            }
            RaiseChanged();
        }

        private void CheckSceneBarrier()
        {
            if (_state != SessionState.LoadingScene) return;
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                if (_slots[i].Occupied && !_slots[i].IsBot && _slots[i].PeerId != 0)
                {
                    if (!_sceneReadyPeers.Contains(_slots[i].PeerId))
                    {
                        return;
                    }
                }
            }
            _state = SessionState.InGame;
            CrawlOnlinePlugin.Log.LogInfo("[Session] All peers loaded scene. Match active!");
            RaiseChanged();
        }

        private void ApplyPauseLocally(bool pause)
        {
            _isApplyingHostPause = true;
            try
            {
                if (pause && !SystemTime.Paused)
                {
                    SystemTime.PauseGame();
                }
                else if (!pause && SystemTime.Paused)
                {
                    SystemTime.UnPauseGame();
                }
            }
            finally
            {
                _isApplyingHostPause = false;
            }
        }

        private void HandlePacket(ulong senderPeerId, byte[] data, int length, int channel)
        {
            PacketType type;
            NetReader r;
            if (!NetProtocol.TryReadHeader(data, 0, length, out type, out r))
            {
                return;
            }

            try
            {
                switch (type)
                {
                    case PacketType.C2S_Hello:
                        if (IsHost)
                        {
                            string ver; ushort pVer; string name;
                            NetProtocol.ReadHello(r, out ver, out pVer, out name);
                            if (pVer != NetConstants.PROTOCOL_VERSION || ver != NetConstants.MOD_VERSION)
                            {
                                string rejMsg = "Outdated mod! Host: v" + NetConstants.MOD_VERSION + " (p" + NetConstants.PROTOCOL_VERSION + "), You: v" + ver + " (p" + pVer + "). Re-run installer!";
                                byte[] rej = NetProtocol.WriteWelcome(false, rejMsg, 255, 0);
                                _transport.SendToPeer(senderPeerId, rej, rej.Length, NetConstants.CHANNEL_RELIABLE, true);
                                return;
                            }
                            int slot = AssignPeerToSlot(senderPeerId, name);
                            if (slot < 0)
                            {
                                byte[] rej = NetProtocol.WriteWelcome(false, "Lobby full", 255, 0);
                                _transport.SendToPeer(senderPeerId, rej, rej.Length, NetConstants.CHANNEL_RELIABLE, true);
                                return;
                            }
                            byte[] ok = NetProtocol.WriteWelcome(true, "Welcome", (byte)slot, _masterSeed);
                            _transport.SendToPeer(senderPeerId, ok, ok.Length, NetConstants.CHANNEL_RELIABLE, true);
                            BroadcastRoster();
                            RaiseChanged();
                        }
                        break;

                    case PacketType.S2C_Welcome:
                        if (IsClient)
                        {
                            bool accepted; string reason; byte slot; int seed;
                            NetProtocol.ReadWelcome(r, out accepted, out reason, out slot, out seed);
                            if (accepted)
                            {
                                _localSlot = slot;
                                _masterSeed = seed;
                                SetStatus("Joined lobby (Slot P" + (slot + 1) + ")");
                            }
                            else
                            {
                                SetStatus("Join rejected: " + reason);
                                LeaveSession();
                            }
                            RaiseChanged();
                        }
                        break;

                    case PacketType.S2C_LobbyRoster:
                        if (IsClient)
                        {
                            RosterSlotData[] remoteSlots;
                            bool inGame;
                            BotDifficulty remoteBotDifficulty;
                            NetProtocol.ReadRoster(r, out remoteSlots, out inGame, out remoteBotDifficulty);
                            _botDifficulty = remoteBotDifficulty;
                            ClearSlots();
                            for (int i = 0; i < remoteSlots.Length && i < NetConstants.MAX_PLAYERS; i++)
                            {
                                _slots[i] = remoteSlots[i];
                                if (remoteSlots[i].PeerId == _transport.LocalPeerId)
                                {
                                    _localSlot = i;
                                }
                            }
                            if (inGame && _state == SessionState.InLobby)
                            {
                                _state = SessionState.InGame;
                            }
                            ApplyBotDifficultyToCrawl();
                            if (_state == SessionState.InGame && Singleton<SystemPlayers>.HasInstance())
                            {
                                for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
                                {
                                    if (_slots[i].Occupied && _slots[i].IsBot)
                                    {
                                        PlayerData pd = SystemPlayers.GetPlayer(i);
                                        if (pd != null && !pd.IsBot)
                                        {
                                            Singleton<SystemPlayers>.Get.AssignBot(i);
                                        }
                                    }
                                }
                            }
                            RaiseChanged();
                        }
                        break;

                    case PacketType.C2S_LobbyReady:
                        if (IsHost)
                        {
                            bool ready = NetProtocol.ReadLobbyReady(r);
                            int slot = FindSlotByPeer(senderPeerId);
                            if (slot >= 0)
                            {
                                _slots[slot].IsReady = ready;
                                BroadcastRoster();
                                RaiseChanged();
                            }
                        }
                        break;

                    case PacketType.S2C_StartMatch:
                        if (IsClient)
                        {
                            int seed; string scene; RosterSlotData[] remoteSlots; BotDifficulty remoteBotDifficulty;
                            NetProtocol.ReadStartMatch(r, out seed, out scene, out remoteSlots, out remoteBotDifficulty);
                            _masterSeed = seed;
                            _botDifficulty = remoteBotDifficulty;
                            _lastServerInputTick = 0;
                            _serverTick = 0;
                            _inputBuffer.Reset();
                            ResetInputPacing();
                            ClearSlots();
                            for (int i = 0; i < remoteSlots.Length && i < NetConstants.MAX_PLAYERS; i++)
                            {
                                _slots[i] = remoteSlots[i];
                                if (remoteSlots[i].PeerId == _transport.LocalPeerId)
                                {
                                    _localSlot = i;
                                }
                            }
                            ApplyRosterToCrawl();
                            BeginSceneLoad(scene, ComputeLevelSeed(seed, 1), 1);
                        }
                        break;

                    case PacketType.S2C_LoadScene:
                        if (IsClient)
                        {
                            string scene; int seed; int levelIdx;
                            NetProtocol.ReadLoadScene(r, out scene, out seed, out levelIdx);
                            BeginSceneLoad(scene, seed, levelIdx);
                        }
                        break;

                    case PacketType.C2S_SceneLoaded:
                        if (IsHost)
                        {
                            string loadedScene = NetProtocol.ReadSceneLoaded(r);
                            _sceneReadyPeers.Add(senderPeerId);
                            if (OnPeerSceneLoaded != null) OnPeerSceneLoaded(senderPeerId, loadedScene);
                            CheckSceneBarrier();
                        }
                        break;

                    case PacketType.C2S_ClientInput:
                        if (IsHost)
                        {
                            byte slotIdx; InputFrame[] frames;
                            NetProtocol.ReadClientInput(r, out slotIdx, out frames);
                            int actualSlot = FindSlotByPeer(senderPeerId);
                            if (actualSlot >= 0 && actualSlot == slotIdx)
                            {
                                _inputBuffer.IngestFrames(actualSlot, frames);
                            }
                        }
                        break;

                    case PacketType.S2C_AllInputs:
                        if (IsClient)
                        {
                            byte slotMask; BundledTickFrames[] bundles;
                            NetProtocol.ReadAllInputs(r, out slotMask, out bundles);
                            for (int b = bundles.Length - 1; b >= 0; b--)
                            {
                                uint tick = bundles[b].ServerTick;
                                InputFrame[] frames = bundles[b].SlotFrames;
                                if (frames != null)
                                {
                                    for (int s = 0; s < frames.Length && s < NetConstants.MAX_PLAYERS; s++)
                                    {
                                        if ((slotMask & (1 << s)) == 0) continue;
                                        if (_slots[s].Occupied && !_slots[s].IsBot)
                                        {
                                            _inputBuffer.IngestFrame(s, frames[s]);
                                        }
                                    }
                                }
                                if (tick > _lastServerInputTick)
                                {
                                    _lastServerInputTick = tick;
                                    _serverTick = tick;
                                }
                            }
                        }
                        break;

                    case PacketType.S2C_PauseState:
                        if (IsClient)
                        {
                            bool paused; int bySlot;
                            NetProtocol.ReadPauseState(r, out paused, out bySlot);
                            ApplyPauseLocally(paused);
                        }
                        break;

                    case PacketType.Ping:
                        {
                            uint seq; float t;
                            NetProtocol.ReadPingPong(r, out seq, out t);
                            byte[] pong = NetProtocol.WritePong(seq, t);
                            _transport.SendToPeer(senderPeerId, pong, pong.Length, NetConstants.CHANNEL_UNRELIABLE, false);
                        }
                        break;

                    case PacketType.Pong:
                        {
                            uint seq; float sentTime;
                            NetProtocol.ReadPingPong(r, out seq, out sentTime);
                            int rtt = Mathf.Clamp(Mathf.RoundToInt((Time.realtimeSinceStartup - sentTime) * 1000f), 0, 9999);
                            int slot = FindSlotByPeer(senderPeerId);
                            if (slot >= 0)
                            {
                                if (!_hasRttSample[slot])
                                {
                                    _hasRttSample[slot] = true;
                                    _smoothedRttMs[slot] = rtt;
                                }
                                else
                                {
                                    _smoothedRttMs[slot] = _smoothedRttMs[slot] + RTT_EMA_ALPHA * (rtt - _smoothedRttMs[slot]);
                                }
                                _slots[slot].PingMs = (short)Mathf.RoundToInt(_smoothedRttMs[slot]);
                            }
                        }
                        break;

                    default:
                        if (OnWorldPacket != null)
                        {
                            OnWorldPacket(type, senderPeerId, r);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                CrawlOnlinePlugin.Log.LogWarning("[Session] Failed handling packet " + type + " from " + senderPeerId + ": " + ex.Message);
            }
        }

        private void HandleLobbyCreated(ulong lobbyId, bool success, string message)
        {
            if (!success)
            {
                SetStatus("Host failed: " + message);
                ResetToOffline();
                return;
            }
            ClearSlots();
            _botDifficulty = CrawlOnlinePlugin.BotDifficulty != null ? CrawlOnlinePlugin.BotDifficulty.Value : BotDifficulty.Easy;
            _state = SessionState.InLobby;
            _localSlot = 0;
            _slots[0] = new RosterSlotData
            {
                SlotIndex = 0,
                PeerId = _transport.LocalPeerId,
                DisplayName = _transport.LocalDisplayName,
                Occupied = true,
                IsBot = false,
                IsHost = true,
                IsReady = true
            };
            SetStatus("Lobby created (" + lobbyId + ")");
            EnsureMainMenuSceneIfInGameplay();
            RaiseChanged();
        }

        private void HandleLobbyJoined(ulong lobbyId, bool success, string message)
        {
            if (!success)
            {
                SetStatus("Join failed: " + message);
                ResetToOffline();
                return;
            }
            _state = SessionState.InLobby;
            SetStatus("Connected to lobby " + lobbyId);
            EnsureMainMenuSceneIfInGameplay();

            if (!IsHost)
            {
                byte[] hello = NetProtocol.WriteHello(NetConstants.MOD_VERSION, NetConstants.PROTOCOL_VERSION, _transport.LocalDisplayName);
                _transport.SendToPeer(_transport.HostPeerId, hello, hello.Length, NetConstants.CHANNEL_RELIABLE, true);
            }
            RaiseChanged();
        }

        private void HandleLobbyLeft()
        {
            ResetToOffline();
        }

        private void HandlePeerJoined(ulong peerId, string displayName)
        {
            CrawlOnlinePlugin.Log.LogInfo("[Session] Peer joined: " + displayName + " (" + peerId + ")");
            if (IsHost)
            {
                AssignPeerToSlot(peerId, displayName);
                BroadcastRoster();
            }
            RaiseChanged();
        }

        private void HandlePeerLeft(ulong peerId, string displayName)
        {
            CrawlOnlinePlugin.Log.LogInfo("[Session] Peer left: " + displayName + " (" + peerId + ")");
            int slot = FindSlotByPeer(peerId);
            if (slot >= 0)
            {
                if (_state == SessionState.InGame || _state == SessionState.LoadingScene)
                {
                    // Seamless bot takeover on mid-game disconnect!
                    _slots[slot].PeerId = 0;
                    _slots[slot].IsBot = true;
                    _slots[slot].DisplayName = (displayName ?? "P" + (slot + 1)) + " (BOT)";
                    if (Singleton<SystemPlayers>.HasInstance())
                    {
                        Singleton<SystemPlayers>.Get.AssignBot(slot);
                        ApplyBotDifficultyToCrawl();
                    }
                    SetStatus(displayName + " disconnected — replaced by Bot.");
                }
                else
                {
                    _slots[slot] = new RosterSlotData { SlotIndex = (byte)slot };
                }
                if (IsHost) BroadcastRoster();
            }
            RaiseChanged();
        }

        private void HandleRosterUpdated()
        {
            if (IsHost)
            {
                // Sync names from transport if needed
                List<LobbyMemberInfo> members = _transport.GetLobbyMembers();
                foreach (LobbyMemberInfo m in members)
                {
                    int idx = FindSlotByPeer(m.PeerId);
                    if (idx >= 0 && !string.IsNullOrEmpty(m.DisplayName))
                    {
                        _slots[idx].DisplayName = m.DisplayName;
                    }
                }
                BroadcastRoster();
            }
            RaiseChanged();
        }

        private int AssignPeerToSlot(ulong peerId, string displayName)
        {
            int existing = FindSlotByPeer(peerId);
            if (existing >= 0)
            {
                if (!string.IsNullOrEmpty(displayName)) _slots[existing].DisplayName = displayName;
                return existing;
            }
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                if (!_slots[i].Occupied)
                {
                    _slots[i] = new RosterSlotData
                    {
                        SlotIndex = (byte)i,
                        PeerId = peerId,
                        DisplayName = string.IsNullOrEmpty(displayName) ? ("Player " + (i + 1)) : displayName,
                        Occupied = true,
                        IsBot = false,
                        IsHost = (peerId == _transport.HostPeerId),
                        IsReady = false
                    };
                    return i;
                }
            }
            // Allow replacing a bot slot if human joins lobby
            for (int i = 1; i < NetConstants.MAX_PLAYERS; i++)
            {
                if (_slots[i].IsBot)
                {
                    _slots[i] = new RosterSlotData
                    {
                        SlotIndex = (byte)i,
                        PeerId = peerId,
                        DisplayName = string.IsNullOrEmpty(displayName) ? ("Player " + (i + 1)) : displayName,
                        Occupied = true,
                        IsBot = false,
                        IsHost = false,
                        IsReady = false
                    };
                    return i;
                }
            }
            return -1;
        }

        private int FindSlotByPeer(ulong peerId)
        {
            if (peerId == 0) return -1;
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                if (_slots[i].Occupied && !_slots[i].IsBot && _slots[i].PeerId == peerId) return i;
            }
            return -1;
        }

        private void BroadcastRoster()
        {
            if (!IsHost) return;
            byte[] pkt = NetProtocol.WriteRoster(_slots, _state == SessionState.InGame, _botDifficulty);
            _transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
        }

        private void ResetInputPacing()
        {
            _localPredLastButtons = 0;
            _pendingSendButtonsDown = 0;
            _inputSendAccum = 0f;
            _hostBundleCount = 0;
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                _hostPendingWireDown[i] = 0;
            }
            for (int i = 0; i < NetConstants.MAX_HOST_INPUT_REDUNDANCY; i++)
            {
                _hostBundleHistory[i] = new BundledTickFrames();
            }
        }

        private void ClearSlots()
        {
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                _slots[i] = new RosterSlotData { SlotIndex = (byte)i };
                _currentResolvedInputs[i] = new ResolvedInput();
            }
        }

        private void EnsureMainMenuSceneIfInGameplay()
        {
            if (SystemMain.GetShutdownInProgress()) return;
            string activeScene = SceneManager.GetActiveScene().name;
            if (!string.IsNullOrEmpty(activeScene) && activeScene != "SceneMenuMain")
            {
                if (Singleton<SystemTime>.HasInstance())
                {
                    if (SystemTime.Paused) SystemTime.UnPauseGame();
                    SystemTime.SlowMoClear();
                }
                if (Singleton<SystemGame>.HasInstance() && Singleton<SystemPlayers>.HasInstance())
                {
                    SystemMain.ResetNewGame();
                }
                _isHostInitiatedSceneLoad = true;
                try
                {
                    SystemMain.LoadLevel("SceneMenuMain");
                }
                finally
                {
                    _isHostInitiatedSceneLoad = false;
                }
                CrawlOnlinePlugin.Log.LogInfo("[Session] Unloaded active gameplay scene '" + activeScene + "' -> SceneMenuMain.");
            }
        }

        private void ResetToOffline()
        {
            bool wasInGame = (_state == SessionState.InGame || _state == SessionState.LoadingScene);
            _state = SessionState.Offline;
            _currentSceneName = "SceneMenuMain";
            _localSlot = -1;
            _lastServerInputTick = 0;
            _serverTick = 0;
            _sceneReadyPeers.Clear();
            _inputBuffer.Reset();
            ResetInputPacing();
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                _smoothedRttMs[i] = 0f;
                _hasRttSample[i] = false;
            }
            ClearSlots();
            _botDifficulty = CrawlOnlinePlugin.BotDifficulty != null ? CrawlOnlinePlugin.BotDifficulty.Value : BotDifficulty.Easy;
            if (OnSceneLoadStarting != null) OnSceneLoadStarting();
            if (wasInGame)
            {
                EnsureMainMenuSceneIfInGameplay();
            }
            RaiseChanged();
        }

        private void RaiseChanged()
        {
            if (OnSessionChanged != null) OnSessionChanged();
        }
    }
}
