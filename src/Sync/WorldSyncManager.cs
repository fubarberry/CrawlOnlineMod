using System;
using System.Collections.Generic;
using System.Reflection;
using CrawlOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace CrawlOnline.Sync
{
    public struct HealthTargetIdentity
    {
        public bool Valid;
        public bool IsPlayer;
        public int TargetId;
        public string OriginalName;
        public float PosX;
        public float PosY;
    }

    /// <summary>
    /// Host-authoritative state reconciliation: continuous player/enemy snapshots,
    /// authoritative combat/health events, player stats/economy sync, room state sync,
    /// and procedural map fingerprint verification.
    /// </summary>
    public sealed class WorldSyncManager
    {
        private const float REMOTE_DEADBAND_DIST = 1.5f;
        private const float REMOTE_SNAP_DIST = 72.0f;
        private const float REMOTE_BLEND_RATE = 12.0f;
        private const float LOCAL_DEADBAND_MIN = 4.0f;
        private const float LOCAL_DEADBAND_MAX = 10.0f;
        private const float LOCAL_SNAP_DIST = 96.0f;
        private const float LOCAL_BLEND_RATE = 6.5f;
        private const float MAX_REMOTE_EXTRAP_SEC = 0.08f;
        private const float MAX_LOCAL_EXTRAP_SEC = 0.12f;

        private struct ReconError
        {
            public float ErrX;
            public float ErrY;
            public float Rate;
        }

        private readonly SessionManager _session;
        private readonly Dictionary<GameObject, int> _enemyToKey = new Dictionary<GameObject, int>();
        private readonly Dictionary<int, GameObject> _keyToEnemy = new Dictionary<int, GameObject>();
        private readonly Dictionary<Room, string> _roomPrefabNames = new Dictionary<Room, string>();
        private readonly Dictionary<GameObject, ReconError> _reconErrors = new Dictionary<GameObject, ReconError>();
        private readonly List<GameObject> _reconKeys = new List<GameObject>();
        private readonly Dictionary<GameObject, float> _enemyLastHostSeenTime = new Dictionary<GameObject, float>();
        private readonly List<GameObject> _phantomCleanupList = new List<GameObject>();
        private readonly float[] _stateMismatchStart = new float[NetConstants.MAX_PLAYERS];
        private int _hostRoomMismatchHash;
        private float _hostRoomMismatchStart;
        private float _lastSnapshotReceivedTime;
        private readonly PlayerSnapshot[] _playerSnaps = new PlayerSnapshot[NetConstants.MAX_PLAYERS];
        private readonly List<EnemySnapshot> _enemySnaps = new List<EnemySnapshot>(NetConstants.MAX_SNAPSHOT_ENEMIES);
        private readonly PlayerStatsSnapshot[] _statsSnaps = new PlayerStatsSnapshot[NetConstants.MAX_PLAYERS];

        private int _nextEnemyKey = 1;
        private float _lastSnapshotTime;
        private float _lastStatsSyncTime;
        private float _lastEvolveSyncTime;
        private MenuEvolve _cachedMenuEvolve;
        private readonly EvolvePlayerSync[] _evolveSnaps = new EvolvePlayerSync[NetConstants.MAX_PLAYERS];
        private bool _sentMapCheck;
        private string _mapCheckStatus = "Pending";
        private bool _applyingHostAuth;
        private uint _snapshotTick;
        private byte[] _lastHostBlueprintPacket;
        private byte[] _lastHostMapCheckPacket;
        private MapBlueprintData _pendingBlueprint;
        private bool _clientManualMapReady;
        private bool _hasPendingMapCheck;
        private int _pendingCheckRooms;
        private int _pendingCheckHash;
        private Room _lastTrackedRoom;
        private bool _lastRoomDoorsLocked;

        private static readonly FieldInfo FiHealthCurrent = AccessTools.Field(typeof(Health), "m_healthCurrent");
        private static readonly FieldInfo FiHealthMaxFinal = AccessTools.Field(typeof(Health), "m_healthMaxFinal");
        private static readonly FieldInfo FiPlayerDataAlive = AccessTools.Field(typeof(PlayerData), "m_alive");
        private static readonly MethodInfo MiSetCurrentMonster = AccessTools.Method(typeof(PlayerGameData), "SetCurrentMonster", new Type[] { typeof(int) });
        private static readonly FieldInfo FiGhostSuckyEffect = AccessTools.Field(typeof(Ghost), "m_suckyEffect");

        private static readonly FieldInfo FiGameEnvCurr = AccessTools.Field(typeof(SystemGame), "m_environmentCurr");
        private static readonly FieldInfo FiGameEnvNext = AccessTools.Field(typeof(SystemGame), "m_environmentNext");
        private static readonly FieldInfo FiLevelEnv = AccessTools.Field(typeof(SystemLevel), "m_environment");
        private static readonly FieldInfo FiMgEnv = AccessTools.Field(typeof(MapGenerator), "m_environment");
        private static readonly FieldInfo FiMgRoomFolder = AccessTools.Field(typeof(MapGenerator), "m_roomFolder");
        private static readonly FieldInfo FiMgRootRoom = AccessTools.Field(typeof(MapGenerator), "m_rootRoom");
        private static readonly FieldInfo FiMgFinalRoom = AccessTools.Field(typeof(MapGenerator), "m_finalRoom");
        private static readonly FieldInfo FiMgNumRooms = AccessTools.Field(typeof(MapGenerator), "m_numRooms");
        private static readonly FieldInfo FiMgNumUnusedDoors = AccessTools.Field(typeof(MapGenerator), "m_numUnusedDoors");
        private static readonly FieldInfo FiMgSweptObject = AccessTools.Field(typeof(MapGenerator), "m_sweptObject");
        private static readonly FieldInfo FiMgHasPowerupRoom = AccessTools.Field(typeof(MapGenerator), "m_hasPowerupRoom");
        private static readonly FieldInfo FiMgActionOnFinish = AccessTools.Field(typeof(MapGenerator), "m_actionOnFinish");
        private static readonly FieldInfo FiMgActionOnFirstRoom = AccessTools.Field(typeof(MapGenerator), "m_actionOnFirstRoomFinished");
        private static readonly FieldInfo FiRoomStairs = AccessTools.Field(typeof(Room), "m_stairs");
        private static readonly FieldInfo FiRoomDoorLocks = AccessTools.Field(typeof(Room), "m_doorLocks");
        private static readonly FieldInfo FiRoomHasLockedDoors = AccessTools.Field(typeof(Room), "m_hasLockedDoors");
        private static readonly FieldInfo FiBreakableLocked = AccessTools.Field(typeof(PropDoorLockBreakable), "m_locked");
        private static readonly FieldInfo FiPlateLocked = AccessTools.Field(typeof(PropDoorLockPlate), "m_locked");
        private static readonly FieldInfo FiActionableLocked = AccessTools.Field(typeof(PropDoorLockActionable), "m_locked");
        private static readonly FieldInfo FiMenuEvolvePlayers = AccessTools.Field(typeof(MenuEvolve), "m_players");
        private static readonly FieldInfo FiEvolvePlayerId = AccessTools.Field(typeof(MenuEvolvePlayer), "m_playerId");
        private static readonly FieldInfo FiEvolvePlayerMenu = AccessTools.Field(typeof(MenuEvolvePlayer), "m_menu");
        private static readonly FieldInfo FiEvolvePlayerSub = AccessTools.Field(typeof(MenuEvolvePlayer), "m_evolve");
        private static readonly MethodInfo MiEvolveInitMonsterButtons = AccessTools.Method(typeof(MenuEvolvePlayer), "InitMonsterButtons");
        private static readonly MethodInfo MiEvolveUpdateWrathText = AccessTools.Method(typeof(MenuEvolvePlayer), "UpdateWrathText");
        private static readonly MethodInfo MiGhostDespawnFodderIndicator = AccessTools.Method(typeof(Ghost), "DespawnFodderIndicator", new Type[] { typeof(int) });
        private static readonly FieldInfo FiPropTrapInside = AccessTools.Field(typeof(PropTrap), "m_actionerInside");
        private static readonly FieldInfo FiPropTrapData = AccessTools.Field(typeof(PropTrap), "m_actionerData");
        private static readonly MethodInfo MiPropTrapRelease = AccessTools.Method(typeof(PropTrap), "ReleasePlayer", new Type[0]);
        private static readonly FieldInfo FiPropFodderInside = AccessTools.Field(typeof(PropFodder), "m_actionerInside");
        private static readonly FieldInfo FiPropFodderData = AccessTools.Field(typeof(PropFodder), "m_actionerData");
        private static readonly MethodInfo MiPropFodderRelease = AccessTools.Method(typeof(PropFodder), "ReleasePlayer", new Type[0]);

        public bool ApplyingHostAuth { get { return _applyingHostAuth; } }
        public string MapCheckStatus { get { return _mapCheckStatus; } }

        public WorldSyncManager(SessionManager session)
        {
            _session = session;
            _session.OnWorldPacket += HandleWorldPacket;
            _session.OnPeerSceneLoaded += HandlePeerSceneLoaded;
            _session.OnSceneLoadStarting += ClearPendingMapState;
            _session.OnPreSceneTransition += HandlePreSceneTransition;
        }

        private void HandlePreSceneTransition()
        {
            if (_session.IsHost && _session.CurrentSceneName == "SceneMenuEvolve")
            {
                BroadcastEvolveSync();
                BroadcastStatsSync();
            }
        }

        public void ClearPendingMapState()
        {
            _lastHostBlueprintPacket = null;
            _lastHostMapCheckPacket = null;
            _pendingBlueprint = null;
            _clientManualMapReady = false;
            _hasPendingMapCheck = false;
        }

        public void ResetForScene()
        {
            _enemyToKey.Clear();
            _keyToEnemy.Clear();
            _roomPrefabNames.Clear();
            _reconErrors.Clear();
            _reconKeys.Clear();
            _enemyLastHostSeenTime.Clear();
            _phantomCleanupList.Clear();
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                _stateMismatchStart[i] = 0f;
            }
            _hostRoomMismatchHash = 0;
            _hostRoomMismatchStart = 0f;
            _lastSnapshotReceivedTime = 0f;
            _nextEnemyKey = 1;
            _sentMapCheck = false;
            _clientManualMapReady = false;
            _lastHostBlueprintPacket = null;
            _lastHostMapCheckPacket = null;
            _lastEvolveSyncTime = 0f;
            _cachedMenuEvolve = null;
            _lastTrackedRoom = null;
            _lastRoomDoorsLocked = false;
            _mapCheckStatus = "Building";
        }

        public void RecordRoomPrefab(Room room, string prefabName)
        {
            if (room == null || string.IsNullOrEmpty(prefabName)) return;
            _roomPrefabNames[room] = StripCloneSuffix(prefabName);
        }

        public void RecordRoomPrefabIfMissing(Room room, string prefabName)
        {
            if (room == null || string.IsNullOrEmpty(prefabName)) return;
            if (!_roomPrefabNames.ContainsKey(room))
            {
                _roomPrefabNames[room] = StripCloneSuffix(prefabName);
            }
        }

        public void OnClientMapGeneratorReady(MapGenerator mg)
        {
            _clientManualMapReady = true;
            if (_pendingBlueprint != null)
            {
                TryApplyPendingBlueprint();
            }
        }

        private void HandlePeerSceneLoaded(ulong peerId, string sceneName)
        {
            if (!_session.IsHost) return;
            if (sceneName == "SceneGame" && _session.CurrentSceneName == "SceneGame" && _sentMapCheck)
            {
                if (_lastHostBlueprintPacket != null)
                {
                    _session.Transport.SendToPeer(peerId, _lastHostBlueprintPacket, _lastHostBlueprintPacket.Length, NetConstants.CHANNEL_RELIABLE, true);
                }
                if (_lastHostMapCheckPacket != null)
                {
                    _session.Transport.SendToPeer(peerId, _lastHostMapCheckPacket, _lastHostMapCheckPacket.Length, NetConstants.CHANNEL_RELIABLE, true);
                }
            }
            else if (sceneName == "SceneMenuEvolve" && _session.CurrentSceneName == "SceneMenuEvolve")
            {
                BroadcastEvolveSync();
                BroadcastStatsSync();
            }
        }

        public void RegisterMonster(GameObject monster)
        {
            if (monster == null || _enemyToKey.ContainsKey(monster)) return;
            int key = _nextEnemyKey++;
            _enemyToKey[monster] = key;
            _keyToEnemy[key] = monster;
        }

        public void UnregisterMonster(GameObject monster)
        {
            if (monster == null) return;
            int key;
            if (_enemyToKey.TryGetValue(monster, out key))
            {
                _enemyToKey.Remove(monster);
                _keyToEnemy.Remove(key);
            }
        }

        public int GetEnemyKey(GameObject obj)
        {
            if (obj == null) return 0;
            int key;
            if (_enemyToKey.TryGetValue(obj, out key)) return key;
            return 0;
        }

        public void Tick(float snapshotRateHz)
        {
            if (_session.State != SessionState.InGame && _session.State != SessionState.LoadingScene) return;

            if (_session.IsClient)
            {
                if (_clientManualMapReady && _pendingBlueprint != null)
                {
                    TryApplyPendingBlueprint();
                }
                if (_session.State == SessionState.InGame)
                {
                    ApplySmoothReconciliation(Time.deltaTime);
                }
                return;
            }

            if (!_session.IsHost) return;

            if (_session.State == SessionState.InGame && Singleton<SystemPlayers>.HasInstance() && _session.CurrentSceneName == "SceneMenuEvolve")
            {
                float evolveNow = Time.realtimeSinceStartup;
                if (evolveNow - _lastEvolveSyncTime >= 0.25f)
                {
                    _lastEvolveSyncTime = evolveNow;
                    BroadcastEvolveSync();
                }
                if (evolveNow - _lastStatsSyncTime >= 0.5f)
                {
                    _lastStatsSyncTime = evolveNow;
                    BroadcastStatsSync();
                }
                return;
            }

            if (!Singleton<SystemLevel>.HasInstance() || !Singleton<SystemPlayers>.HasInstance()) return;

            // Send authoritative map blueprint + layout fingerprint as soon as map generation finishes
            if (!_sentMapCheck && _session.CurrentSceneName == "SceneGame" && SystemLevel.MapGenerator != null && SystemLevel.MapGenerator.GetFinished())
            {
                _sentMapCheck = true;
                MapBlueprintData bp = BuildHostBlueprint();
                if (bp != null && bp.Rooms != null && bp.Rooms.Length > 0)
                {
                    _lastHostBlueprintPacket = NetProtocol.WriteMapBlueprint(bp);
                    _session.Transport.Broadcast(_lastHostBlueprintPacket, _lastHostBlueprintPacket.Length, NetConstants.CHANNEL_RELIABLE, true);
                    CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Broadcast map blueprint: level=" + bp.LevelIndex + ", env=" + bp.EnvName + ", rooms=" + bp.Rooms.Length);
                }
                int roomCount;
                int layoutHash;
                ComputeMapFingerprint(out roomCount, out layoutHash);
                _mapCheckStatus = "OK (" + roomCount + " rooms)";
                _lastHostMapCheckPacket = NetProtocol.WriteMapCheck(SystemGame.GetLevel(), roomCount, layoutHash);
                _session.Transport.Broadcast(_lastHostMapCheckPacket, _lastHostMapCheckPacket.Length, NetConstants.CHANNEL_RELIABLE, true);
            }

            if (_session.State != SessionState.InGame) return;

            Room curRoom = SystemLevel.GetCurrentRoom();
            if (curRoom != null)
            {
                bool curLocked = curRoom.GetDoorsLocked();
                bool hasLockedDoors = FiRoomHasLockedDoors != null && (bool)FiRoomHasLockedDoors.GetValue(curRoom);
                bool armedLocked = curLocked && hasLockedDoors;
                if (curRoom == _lastTrackedRoom && _lastRoomDoorsLocked && !curLocked && hasLockedDoors)
                {
                    BroadcastRoomState(curRoom, false);
                }
                _lastTrackedRoom = curRoom;
                _lastRoomDoorsLocked = armedLocked;
            }

            float now = Time.realtimeSinceStartup;
            float interval = 1f / Mathf.Clamp(snapshotRateHz, 5f, 30f);
            if (now - _lastSnapshotTime >= interval)
            {
                _lastSnapshotTime = now;
                BroadcastSnapshot();
            }

            if (now - _lastStatsSyncTime >= 0.5f)
            {
                _lastStatsSyncTime = now;
                BroadcastStatsSync();
            }
        }

        public HealthTargetIdentity CaptureHealthTarget(Health health)
        {
            HealthTargetIdentity id = new HealthTargetIdentity();
            if (health == null || health.gameObject == null) return id;

            GameObject go = health.gameObject;
            int playerSlot = FindPlayerSlotByGameObject(go);
            if (playerSlot < 0)
            {
                Player p = go.GetComponent<Player>();
                if (p != null && p.GetPlayerData() != null)
                {
                    playerSlot = p.GetPlayerData().Id;
                }
            }
            id.IsPlayer = playerSlot >= 0;
            id.TargetId = id.IsPlayer ? playerSlot : GetEnemyKey(go);
            id.OriginalName = go.name;
            id.PosX = go.transform.position.x;
            id.PosY = go.transform.position.y;
            id.Valid = true;
            return id;
        }

        public void BroadcastHealthEvent(Health health, bool isKill, int attackerSlot)
        {
            BroadcastHealthEvent(CaptureHealthTarget(health), health, isKill, attackerSlot);
        }

        public void BroadcastHealthEvent(HealthTargetIdentity target, Health health, bool isKill, int attackerSlot)
        {
            if (!_session.IsHost || health == null || _session.State != SessionState.InGame) return;
            if (!target.Valid)
            {
                target = CaptureHealthTarget(health);
            }
            if (!target.Valid) return;

            byte[] pkt = NetProtocol.WriteHealthEvent(
                target.IsPlayer,
                target.TargetId,
                target.OriginalName,
                target.PosX,
                target.PosY,
                health.GetHealthCurrent(),
                health.GetHealthMax(),
                isKill,
                attackerSlot);

            _session.Transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
        }

        public void BroadcastHeroChanged()
        {
            if (!_session.IsHost || !Singleton<SystemPlayers>.HasInstance()) return;
            PlayerData hero = SystemPlayers.GetHeroPlayerData();
            if (hero == null) return;
            byte[] pkt = NetProtocol.WriteHeroChanged((byte)hero.Id);
            _session.Transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
        }

        public void BroadcastMonsterSpawn(byte playerSlot, string monsterPrefabName, float posX, float posY, bool flipMonster)
        {
            if (!_session.IsHost || _session.State != SessionState.InGame) return;
            byte[] pkt = NetProtocol.WriteSpawnMonster(playerSlot, monsterPrefabName, posX, posY, flipMonster);
            _session.Transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
        }

        public void OnHostFodderSpawned(PlayerData ownerPd, Vector2 position)
        {
            if (!_session.IsHost || _session.State != SessionState.InGame || ownerPd == null || !Singleton<SystemLevel>.HasInstance()) return;
            GameObject prefab = ownerPd.GetFodderPrefab();
            string targetName = prefab != null ? StripCloneSuffix(prefab.name) : string.Empty;

            GameObject spawnedObj = null;
            List<GameObject> spawned = Singleton<SystemLevel>.Instance.GetMonstersSpawned();
            if (spawned != null)
            {
                float bestDistSq = 36f * 36f;
                for (int i = spawned.Count - 1; i >= 0; i--)
                {
                    GameObject m = spawned[i];
                    if (m == null || !m.activeInHierarchy) continue;
                    Player p = m.GetComponent<Player>();
                    if (p == null || p.GetPlayerData() != null) continue;
                    if (!string.IsNullOrEmpty(targetName) && StripCloneSuffix(m.name) != targetName) continue;
                    float dx = m.transform.position.x - position.x;
                    float dy = m.transform.position.y - position.y;
                    float d2 = dx * dx + dy * dy;
                    if (d2 < bestDistSq)
                    {
                        bestDistSq = d2;
                        spawnedObj = m;
                    }
                }
            }

            int entityKey = 0;
            if (spawnedObj != null)
            {
                RegisterMonster(spawnedObj);
                entityKey = GetEnemyKey(spawnedObj);
                if (string.IsNullOrEmpty(targetName))
                {
                    targetName = StripCloneSuffix(spawnedObj.name);
                }
            }

            byte[] pkt = NetProtocol.WriteSpawnFodder((byte)ownerPd.Id, entityKey, targetName, position.x, position.y);
            _session.Transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
            CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Broadcast fodder spawn: owner=P" + (ownerPd.Id + 1) + " key=" + entityKey + " prefab=" + targetName);
        }

        public void BroadcastRoomState(Room room, bool encounterEnded)
        {
            if (!_session.IsHost || _session.State != SessionState.InGame) return;
            int roomHash = room != null ? GetRoomHash(room) : 0;
            bool locked = room != null && room.GetDoorsLocked();
            byte[] pkt = NetProtocol.WriteRoomStateSync(roomHash, locked, encounterEnded);
            _session.Transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
        }

        public void BroadcastStatsSync()
        {
            if (!_session.IsHost || !Singleton<SystemPlayers>.HasInstance()) return;
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                PlayerData pd = SystemPlayers.GetPlayer(i);
                if (pd == null || !pd.IsActive)
                {
                    _statsSnaps[i] = new PlayerStatsSnapshot { SlotIndex = (byte)i, Active = false };
                    continue;
                }
                PlayerStats st = pd.StatsGame;
                _statsSnaps[i] = new PlayerStatsSnapshot
                {
                    SlotIndex = (byte)i,
                    Active = true,
                    IsHero = pd.IsHero,
                    IsAlive = pd.IsAlive,
                    GoldEarned = st.GetStat(PlayerStats.eStat.GoldEarned),
                    GoldSpent = st.GetStat(PlayerStats.eStat.GoldSpent),
                    VitaeEarned = st.GetStat(PlayerStats.eStat.VitaeEarned),
                    VitaeSpent = st.GetStat(PlayerStats.eStat.VitaeSpent),
                    FavourEarned = st.GetStat(PlayerStats.eStat.FavourEarned),
                    FavourSpent = st.GetStat(PlayerStats.eStat.FavourSpent),
                    EctoplasmEarned = st.GetStat(PlayerStats.eStat.EctoplasmEarned),
                    EctoplasmSpent = st.GetStat(PlayerStats.eStat.EctoplasmSpent),
                    XPEarned = st.GetStat(PlayerStats.eStat.XPEarned),
                    XPSpent = st.GetStat(PlayerStats.eStat.XPSpent),
                    Level = st.GetStat(PlayerStats.eStat.Level),
                    BossAttempts = st.GetStat(PlayerStats.eStat.BossAttempts),
                    Vitality = st.GetStat(PlayerStats.eStat.HeroVitality),
                    Strength = st.GetStat(PlayerStats.eStat.HeroStrength),
                    Dexterity = st.GetStat(PlayerStats.eStat.HeroDexterity),
                    Wisdom = st.GetStat(PlayerStats.eStat.HeroWisdom),
                    Charisma = st.GetStat(PlayerStats.eStat.HeroCharisma)
                };
            }
            byte[] pkt = NetProtocol.WritePlayerStatsSync(_statsSnaps);
            _session.Transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
        }

        private void BroadcastSnapshot()
        {
            _snapshotTick++;
            Room curRoom = SystemLevel.GetCurrentRoom();
            int roomHash = curRoom != null ? GetRoomHash(curRoom) : 0;

            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                PlayerData pd = SystemPlayers.GetPlayer(i);
                if (pd == null || !pd.IsActive || pd.GameObject == null)
                {
                    _playerSnaps[i] = new PlayerSnapshot { SlotIndex = (byte)i, Active = false };
                    continue;
                }
                GameObject go = pd.GameObject;
                Vector3 pos = go.transform.position;
                Vector2 vel = Vector2.zero;
                float faceAngle = 0f;
                PlayerMovement pm = go.GetComponent<PlayerMovement>();
                if (pm != null)
                {
                    vel = pm.GetVelocity();
                    faceAngle = pm.GetFaceAngle();
                }
                Health hp = go.GetComponent<Health>();
                _playerSnaps[i] = new PlayerSnapshot
                {
                    SlotIndex = (byte)i,
                    Active = true,
                    IsHero = pd.IsHero,
                    IsAlive = pd.IsAlive,
                    IsInhabiting = pd.IsInhabitingFodder,
                    PosX = pos.x,
                    PosY = pos.y,
                    VelX = vel.x,
                    VelY = vel.y,
                    FaceAngle = faceAngle,
                    Hp = hp != null ? hp.GetHealthCurrent() : 0f,
                    MaxHp = hp != null ? hp.GetHealthMax() : 0f
                };
            }

            _enemySnaps.Clear();
            List<GameObject> spawned = Singleton<SystemLevel>.Instance.GetMonstersSpawned();
            if (spawned != null)
            {
                for (int i = 0; i < spawned.Count && _enemySnaps.Count < NetConstants.MAX_SNAPSHOT_ENEMIES; i++)
                {
                    GameObject m = spawned[i];
                    if (m == null || !m.activeInHierarchy) continue;
                    // Skip player-controlled monsters (already in player snapshots)
                    Player p = m.GetComponent<Player>();
                    if (p != null && p.GetPlayerData() != null) continue;

                    RegisterMonster(m);
                    Health h = m.GetComponent<Health>();
                    Vector3 mp = m.transform.position;
                    _enemySnaps.Add(new EnemySnapshot
                    {
                        EntityKey = GetEnemyKey(m),
                        PrefabName = m.name,
                        PosX = mp.x,
                        PosY = mp.y,
                        Hp = h != null ? h.GetHealthCurrent() : 0f,
                        MaxHp = h != null ? h.GetHealthMax() : 0f
                    });
                }
            }

            byte[] pkt = NetProtocol.WriteWorldSnapshot(_snapshotTick, roomHash, _playerSnaps, _enemySnaps);
            _session.Transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_UNRELIABLE, false);
        }

        private void HandleWorldPacket(PacketType type, ulong senderPeerId, NetReader r)
        {
            if (!_session.IsClient) return;

            switch (type)
            {
                case PacketType.S2C_WorldSnapshot:
                    {
                        uint tick; int roomHash; PlayerSnapshot[] players; EnemySnapshot[] enemies;
                        NetProtocol.ReadWorldSnapshot(r, out tick, out roomHash, out players, out enemies);
                        ApplySnapshot(roomHash, players, enemies);
                    }
                    break;

                case PacketType.S2C_HealthEvent:
                    {
                        bool isPlayer; int targetId; string prefab; float px; float py; float newHp; float maxHp; bool isKill; int attacker;
                        NetProtocol.ReadHealthEvent(r, out isPlayer, out targetId, out prefab, out px, out py, out newHp, out maxHp, out isKill, out attacker);
                        ApplyHealthEvent(isPlayer, targetId, prefab, px, py, newHp, maxHp, isKill, attacker);
                    }
                    break;

                case PacketType.S2C_PlayerStatsSync:
                    {
                        PlayerStatsSnapshot[] stats = NetProtocol.ReadPlayerStatsSync(r);
                        ApplyStatsSync(stats);
                    }
                    break;

                case PacketType.S2C_MapBlueprint:
                    {
                        _pendingBlueprint = NetProtocol.ReadMapBlueprint(r);
                        TryApplyPendingBlueprint();
                    }
                    break;

                case PacketType.S2C_MapCheck:
                    {
                        int levelIdx; int hostRooms; int hostHash;
                        NetProtocol.ReadMapCheck(r, out levelIdx, out hostRooms, out hostHash);
                        int curLevel = Singleton<SystemGame>.HasInstance() ? SystemGame.GetLevel() : 0;
                        if (levelIdx > 0 && curLevel > 0 && levelIdx != curLevel)
                        {
                            CrawlOnlinePlugin.Log.LogWarning("[WorldSync] Ignoring stale S2C_MapCheck for level " + levelIdx + " (local level=" + curLevel + ")");
                            break;
                        }
                        if (!Singleton<SystemLevel>.HasInstance() || SystemLevel.MapGenerator == null || !SystemLevel.MapGenerator.GetFinished())
                        {
                            _hasPendingMapCheck = true;
                            _pendingCheckRooms = hostRooms;
                            _pendingCheckHash = hostHash;
                        }
                        else
                        {
                            VerifyMapCheck(hostRooms, hostHash);
                        }
                    }
                    break;

                case PacketType.S2C_HeroChanged:
                    {
                        byte heroSlot = NetProtocol.ReadHeroChanged(r);
                        CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Host hero changed -> slot P" + (heroSlot + 1));
                    }
                    break;

                case PacketType.S2C_RoomStateSync:
                    {
                        int roomHash; bool locked; bool encEnded;
                        NetProtocol.ReadRoomStateSync(r, out roomHash, out locked, out encEnded);
                        ApplyRoomStateSync(roomHash, locked, encEnded);
                    }
                    break;

                case PacketType.S2C_SpawnMonster:
                    {
                        byte slot; string prefabName; float px; float py; bool flip;
                        NetProtocol.ReadSpawnMonster(r, out slot, out prefabName, out px, out py, out flip);
                        ApplyMonsterSpawn(slot, prefabName, px, py, flip);
                    }
                    break;

                case PacketType.S2C_EvolveSync:
                    {
                        EvolvePlayerSync[] evolvePlayers = NetProtocol.ReadEvolveSync(r);
                        ApplyEvolveSync(evolvePlayers);
                    }
                    break;

                case PacketType.S2C_SpawnFodder:
                    {
                        byte ownerSlot; int entityKey; string prefabName; float px; float py;
                        NetProtocol.ReadSpawnFodder(r, out ownerSlot, out entityKey, out prefabName, out px, out py);
                        ApplyFodderSpawn(ownerSlot, entityKey, prefabName, px, py);
                    }
                    break;
            }
        }

        private void ApplySnapshot(int roomHash, PlayerSnapshot[] players, EnemySnapshot[] enemies)
        {
            if (!Singleton<SystemPlayers>.HasInstance()) return;

            float now = Time.realtimeSinceStartup;
            float rttSec = _session.GetHostRttSeconds();
            Room hostRoom = FindRoomByHash(roomHash);
            Room curRoom = Singleton<SystemLevel>.HasInstance() ? SystemLevel.GetCurrentRoom() : null;

            // Keep client's active room/camera aligned with the host's room
            if (roomHash != 0 && hostRoom != null && curRoom != hostRoom && Singleton<SystemLevel>.HasInstance())
            {
                if (_hostRoomMismatchHash != roomHash)
                {
                    _hostRoomMismatchHash = roomHash;
                    _hostRoomMismatchStart = now;
                }
                else if (now - _hostRoomMismatchStart >= 0.4f)
                {
                    _hostRoomMismatchStart = now;
                    PlayerData heroPd = SystemPlayers.GetHeroPlayerData();
                    if (heroPd != null && heroPd.GameObject != null && !hostRoom.IsPointInRoom(heroPd.GameObject.transform.position))
                    {
                        for (int i = 0; i < players.Length; i++)
                        {
                            if (players[i].Active && players[i].IsHero)
                            {
                                ReleasePlayerFromTrapsIfFar(heroPd, players[i].PosX, players[i].PosY);
                                TeleportObject(heroPd.GameObject, players[i].PosX, players[i].PosY);
                                _reconErrors.Remove(heroPd.GameObject);
                                break;
                            }
                        }
                    }
                    Singleton<SystemLevel>.Get.OnHeroTouchedRoom(hostRoom);
                    CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Synced client room/camera to host room (hash=" + roomHash + ")");
                }
            }
            else
            {
                _hostRoomMismatchHash = 0;
                _hostRoomMismatchStart = 0f;
            }

            for (int i = 0; i < players.Length; i++)
            {
                PlayerSnapshot ps = players[i];
                if (!ps.Active) continue;
                PlayerData pd = SystemPlayers.GetPlayer(ps.SlotIndex);
                if (pd == null) continue;

                // Recover non-hero players stuck alive on client after dying on host
                if (pd.IsAlive != ps.IsAlive)
                {
                    if (!pd.IsHero && !ps.IsHero && pd.IsAlive && !ps.IsAlive && Singleton<SystemLevel>.HasInstance())
                    {
                        if (_stateMismatchStart[ps.SlotIndex] <= 0f)
                        {
                            _stateMismatchStart[ps.SlotIndex] = now;
                        }
                        else if (now - _stateMismatchStart[ps.SlotIndex] >= 1.2f)
                        {
                            _stateMismatchStart[ps.SlotIndex] = 0f;
                            _applyingHostAuth = true;
                            try
                            {
                                if (pd.GameObject != null)
                                {
                                    ReleasePlayerFromTrapsIfFar(pd, ps.PosX, ps.PosY);
                                    pd.GameObject.Despawn();
                                    pd.OnGameObjectUnassigned();
                                }
                                if (FiPlayerDataAlive != null) FiPlayerDataAlive.SetValue(pd, false);
                                Singleton<SystemLevel>.Get.SpawnGhost(pd, new Vector2(ps.PosX, ps.PosY), 0f);
                                CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Recovered stuck alive->ghost state for P" + (ps.SlotIndex + 1));
                            }
                            finally
                            {
                                _applyingHostAuth = false;
                            }
                        }
                    }
                    continue;
                }
                _stateMismatchStart[ps.SlotIndex] = 0f;

                if (pd.GameObject == null || pd.IsHero != ps.IsHero) continue;

                if (hostRoom != null && hostRoom.IsPointInRoom(new Vector2(ps.PosX, ps.PosY)) && !hostRoom.IsPointInRoom(pd.GameObject.transform.position))
                {
                    ReleasePlayerFromTrapsIfFar(pd, ps.PosX, ps.PosY);
                    TeleportObject(pd.GameObject, ps.PosX, ps.PosY);
                    _reconErrors.Remove(pd.GameObject);
                }
                else
                {
                    bool isLocalPred = (ps.SlotIndex == _session.LocalSlot && _session.IsLocalPredictionActiveNow);
                    float lead = isLocalPred
                        ? Mathf.Clamp(rttSec, 0f, MAX_LOCAL_EXTRAP_SEC)
                        : Mathf.Clamp(rttSec * 0.5f, 0f, MAX_REMOTE_EXTRAP_SEC);
                    float targetX = ps.PosX + ps.VelX * lead;
                    float targetY = ps.PosY + ps.VelY * lead;
                    float deadband = isLocalPred
                        ? Mathf.Lerp(LOCAL_DEADBAND_MIN, LOCAL_DEADBAND_MAX, Mathf.Clamp01(rttSec / 0.18f))
                        : REMOTE_DEADBAND_DIST;
                    float snapDist = isLocalPred ? LOCAL_SNAP_DIST : REMOTE_SNAP_DIST;
                    float rate = isLocalPred ? LOCAL_BLEND_RATE : REMOTE_BLEND_RATE;

                    QueuePositionReconciliation(pd.GameObject, targetX, targetY, deadband, snapDist, rate);
                }

                if (ps.SlotIndex != _session.LocalSlot)
                {
                    PlayerMovement pm = pd.GameObject.GetComponent<PlayerMovement>();
                    if (pm != null && Mathf.Abs(Mathf.DeltaAngle(pm.GetFaceAngle(), ps.FaceAngle)) > 20f)
                    {
                        float rad = ps.FaceAngle * Mathf.Deg2Rad;
                        Vector2 dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                        pm.SetDirection(dir);
                        if (Mathf.Abs(dir.x) > 0.15f)
                        {
                            Vector3 scale = pd.GameObject.transform.localScale;
                            if (Mathf.Sign(scale.x) != Mathf.Sign(dir.x))
                            {
                                scale.x = -scale.x;
                                pd.GameObject.transform.localScale = scale;
                            }
                        }
                    }
                }
                if (ps.MaxHp > 0f)
                {
                    Health h = pd.GameObject.GetComponent<Health>();
                    if (h != null && Mathf.Abs(h.GetHealthCurrent() - ps.Hp) > 0.25f)
                    {
                        SetHealthCurrentDirect(h, Mathf.Max(ps.IsAlive ? 0.01f : 0f, ps.Hp));
                    }
                }
            }

            if (enemies != null)
            {
                for (int i = 0; i < enemies.Length; i++)
                {
                    EnemySnapshot es = enemies[i];
                    GameObject target = FindEnemyObject(es.EntityKey, es.PrefabName, es.PosX, es.PosY);
                    if (target == null && es.EntityKey != 0 && es.Hp > 0f)
                    {
                        target = SpawnMissingAiEnemy(es.EntityKey, es.PrefabName, es.PosX, es.PosY);
                    }
                    if (target == null) continue;
                    _enemyLastHostSeenTime[target] = now;
                    QueuePositionReconciliation(target, es.PosX, es.PosY, REMOTE_DEADBAND_DIST, REMOTE_SNAP_DIST, REMOTE_BLEND_RATE);
                    if (es.MaxHp > 0f)
                    {
                        Health h = target.GetComponent<Health>();
                        if (h != null && Mathf.Abs(h.GetHealthCurrent() - es.Hp) > 0.25f)
                        {
                            SetHealthCurrentDirect(h, Mathf.Max(0.01f, es.Hp));
                        }
                    }
                }

                // Clean up phantom AI enemies (e.g. unsynced fodder) that don't exist on the host
                if (enemies.Length < NetConstants.MAX_SNAPSHOT_ENEMIES && _lastSnapshotReceivedTime > 0f && now - _lastSnapshotReceivedTime < 1.0f && Singleton<SystemLevel>.HasInstance())
                {
                    List<GameObject> spawned = Singleton<SystemLevel>.Instance.GetMonstersSpawned();
                    if (spawned != null)
                    {
                        _phantomCleanupList.Clear();
                        for (int i = 0; i < spawned.Count; i++)
                        {
                            GameObject m = spawned[i];
                            if (m == null || !m.activeInHierarchy) continue;
                            Player p = m.GetComponent<Player>();
                            if (p == null || p.GetPlayerData() != null) continue;
                            float lastSeen;
                            if (!_enemyLastHostSeenTime.TryGetValue(m, out lastSeen))
                            {
                                _enemyLastHostSeenTime[m] = now;
                            }
                            else if (now - lastSeen > 1.5f)
                            {
                                _phantomCleanupList.Add(m);
                            }
                        }
                        for (int i = 0; i < _phantomCleanupList.Count; i++)
                        {
                            GameObject phantom = _phantomCleanupList[i];
                            _enemyLastHostSeenTime.Remove(phantom);
                            UnregisterMonster(phantom);
                            _reconErrors.Remove(phantom);
                            if (phantom != null && phantom.activeInHierarchy)
                            {
                                CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Despawned phantom AI entity not on host: " + phantom.name);
                                phantom.Despawn();
                            }
                        }
                    }
                }
            }

            _lastSnapshotReceivedTime = now;
        }

        private void ApplyHealthEvent(bool isPlayer, int targetId, string prefabName, float px, float py, float newHp, float maxHp, bool isKill, int attackerSlot)
        {
            GameObject target = null;
            if (isPlayer)
            {
                PlayerData pd = SystemPlayers.GetPlayer(targetId);
                if (isKill && (pd == null || !pd.IsAlive)) return;
                if (pd != null) target = pd.GameObject;
            }
            else
            {
                target = FindHealthTarget(targetId, prefabName, px, py);
            }
            if (target == null)
            {
                if (isKill)
                {
                    CrawlOnlinePlugin.Log.LogWarning("[WorldSync] Could not find kill target id=" + targetId + " prefab=" + prefabName + " pos=(" + px.ToString("F1") + "," + py.ToString("F1") + ")");
                }
                return;
            }

            Health h = target.GetComponent<Health>();
            if (h == null) return;

            _applyingHostAuth = true;
            try
            {
                if (isKill)
                {
                    if (h.IsAlive())
                    {
                        PlayerData attackerPd = (attackerSlot >= 0 && Singleton<SystemPlayers>.HasInstance())
                            ? SystemPlayers.GetPlayer(attackerSlot)
                            : null;
                        GameObject attackerGo = (attackerPd != null && attackerPd.GameObject != null)
                            ? attackerPd.GameObject
                            : target;
                        h.InstaKill(new DamageInfo(9999f, 0f, 0f, Vector2.right, new DamageSource(attackerGo, attackerGo, attackerPd)));
                    }
                }
                else
                {
                    SetHealthCurrentDirect(h, Mathf.Max(0.01f, newHp));
                }
            }
            finally
            {
                _applyingHostAuth = false;
            }
        }

        private void ApplyMonsterSpawn(byte slot, string prefabName, float posX, float posY, bool flip)
        {
            if (!Singleton<SystemPlayers>.HasInstance() || !Singleton<SystemLevel>.HasInstance()) return;
            PlayerData pd = SystemPlayers.GetPlayer(slot);
            if (pd == null || pd.IsHero) return;

            string targetName = StripCloneSuffix(prefabName);
            if (pd.GameObject != null)
            {
                if (pd.IsAlive && StripCloneSuffix(pd.GameObject.name) == targetName)
                {
                    Vector3 cur = pd.GameObject.transform.position;
                    pd.GameObject.transform.position = new Vector3(posX, posY, cur.z);
                    return;
                }

                Ghost g = pd.GameObject.GetComponent<Ghost>();
                if (g != null && FiGhostSuckyEffect != null)
                {
                    GameObject suck = FiGhostSuckyEffect.GetValue(g) as GameObject;
                    if (suck != null)
                    {
                        suck.Despawn();
                        FiGhostSuckyEffect.SetValue(g, null);
                    }
                }

                pd.GameObject.Despawn();
                pd.OnGameObjectUnassigned();
                if (pd.IsAlive && FiPlayerDataAlive != null)
                {
                    FiPlayerDataAlive.SetValue(pd, false);
                }
            }

            int monsterIdx;
            GameObject prefab = ResolveMonsterPrefab(pd, targetName, out monsterIdx);
            if (prefab == null)
            {
                CrawlOnlinePlugin.Log.LogWarning("[WorldSync] Could not resolve monster prefab '" + targetName + "' for slot P" + (slot + 1));
                return;
            }

            PropSpawner[] spawners = SystemBot.GetSpawners();
            if (spawners == null || spawners.Length == 0)
            {
                spawners = UnityEngine.Object.FindObjectsOfType<PropSpawner>();
            }
            if (spawners != null)
            {
                PropSpawner best = null;
                float bestDistSq = 400f; // 20 pixel units
                Vector2 spawnPos = new Vector2(posX, posY);
                for (int i = 0; i < spawners.Length; i++)
                {
                    PropSpawner s = spawners[i];
                    if (s == null || !s.CanSpawn()) continue;
                    float d2 = ((Vector2)s.transform.position - spawnPos).sqrMagnitude;
                    if (d2 < bestDistSq)
                    {
                        bestDistSq = d2;
                        best = s;
                    }
                }
                if (best != null)
                {
                    best.CustomUseUp();
                }
            }

            _applyingHostAuth = true;
            try
            {
                Singleton<SystemLevel>.Get.SpawnMonster(pd, prefab, new Vector2(posX, posY), flip);
            }
            finally
            {
                _applyingHostAuth = false;
            }

            if (monsterIdx >= 0 && MiSetCurrentMonster != null)
            {
                MiSetCurrentMonster.Invoke(pd.GameData, new object[] { monsterIdx });
            }
            CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Spawned host-authoritative monster '" + targetName + "' for P" + (slot + 1));
        }

        private void ApplyFodderSpawn(byte ownerSlot, int entityKey, string prefabName, float posX, float posY)
        {
            if (!Singleton<SystemLevel>.HasInstance()) return;

            GameObject existing;
            if (entityKey != 0 && _keyToEnemy.TryGetValue(entityKey, out existing) && existing != null && existing.activeInHierarchy)
            {
                TeleportObject(existing, posX, posY);
                _enemyLastHostSeenTime[existing] = Time.realtimeSinceStartup;
                return;
            }

            PlayerData ownerPd = Singleton<SystemPlayers>.HasInstance() ? SystemPlayers.GetPlayer(ownerSlot) : null;
            GameObject prefab = ownerPd != null ? ownerPd.GetFodderPrefab() : null;
            if (prefab == null)
            {
                int ignoredIdx;
                prefab = ResolveMonsterPrefab(ownerPd, StripCloneSuffix(prefabName), out ignoredIdx);
            }
            if (prefab == null)
            {
                CrawlOnlinePlugin.Log.LogWarning("[WorldSync] Could not resolve fodder prefab '" + prefabName + "' for P" + (ownerSlot + 1));
                return;
            }

            _applyingHostAuth = true;
            try
            {
                GameObject obj = prefab.Spawn(new Vector3(posX, posY, 0f), Quaternion.identity);
                if (obj == null) return;
                Player plr = obj.GetComponent<Player>();
                if (plr != null)
                {
                    plr.InitAsAI(ownerPd != null ? ownerPd.GameObject : null);
                }
                if (entityKey != 0)
                {
                    _keyToEnemy[entityKey] = obj;
                    _enemyToKey[obj] = entityKey;
                }
                _enemyLastHostSeenTime[obj] = Time.realtimeSinceStartup;

                if (ownerPd != null)
                {
                    ownerPd.OnFodderSpawned();
                    if (ownerPd.GameObject != null && MiGhostDespawnFodderIndicator != null)
                    {
                        Ghost g = ownerPd.GameObject.GetComponent<Ghost>();
                        if (g != null)
                        {
                            List<exSprite> indicators = g.GetFodderIndicators();
                            if (indicators != null && indicators.Count > 0)
                            {
                                MiGhostDespawnFodderIndicator.Invoke(g, new object[] { 0 });
                            }
                        }
                    }
                }

                Room curRoom = SystemLevel.GetCurrentRoom();
                if (curRoom != null && curRoom.IsPointInRoom(new Vector2(posX, posY)))
                {
                    curRoom.CloseDoors(false);
                }
                CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Spawned host-authoritative fodder '" + StripCloneSuffix(prefab.name) + "' key=" + entityKey + " for P" + (ownerSlot + 1));
            }
            finally
            {
                _applyingHostAuth = false;
            }
        }

        private GameObject SpawnMissingAiEnemy(int entityKey, string prefabName, float posX, float posY)
        {
            if (!Singleton<SystemLevel>.HasInstance()) return null;
            string targetName = StripCloneSuffix(prefabName);
            if (string.IsNullOrEmpty(targetName)) return null;

            int ignoredIdx;
            GameObject prefab = ResolveMonsterPrefab(null, targetName, out ignoredIdx);
            if (prefab == null) return null;

            _applyingHostAuth = true;
            try
            {
                GameObject obj = prefab.Spawn(new Vector3(posX, posY, 0f), Quaternion.identity);
                if (obj == null) return null;
                Player plr = obj.GetComponent<Player>();
                if (plr != null)
                {
                    plr.InitAsAI(null);
                }
                _keyToEnemy[entityKey] = obj;
                _enemyToKey[obj] = entityKey;
                _enemyLastHostSeenTime[obj] = Time.realtimeSinceStartup;
                CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Spawned missing AI entity '" + targetName + "' key=" + entityKey + " from host snapshot.");
                return obj;
            }
            finally
            {
                _applyingHostAuth = false;
            }
        }

        private static GameObject ResolveMonsterPrefab(PlayerData pd, string targetName, out int monsterIdx)
        {
            monsterIdx = -1;
            if (string.IsNullOrEmpty(targetName)) return null;

            if (pd != null && pd.GameData != null)
            {
                PlayerMonsterData[] md = pd.GameData.GetMonsterData();
                if (md != null)
                {
                    for (int i = 0; i < md.Length; i++)
                    {
                        if (md[i] == null) continue;
                        GameObject p = md[i].GetPrefab();
                        if (p != null && StripCloneSuffix(p.name) == targetName)
                        {
                            monsterIdx = i;
                            return p;
                        }
                    }
                }
            }

            if (Singleton<SystemDeity>.HasInstance())
            {
                List<Deity> deities = SystemDeity.GetDeities();
                if (deities != null)
                {
                    HashSet<Player> visited = new HashSet<Player>();
                    for (int i = 0; i < deities.Count; i++)
                    {
                        if (deities[i] == null) continue;
                        GameObject[] starters = deities[i].GetStartingMonsters();
                        if (starters == null) continue;
                        for (int j = 0; j < starters.Length; j++)
                        {
                            GameObject found = SearchEvolutionTree(starters[j], targetName, visited);
                            if (found != null) return found;
                        }
                    }
                }
            }

            Player[] allPlayers = Resources.FindObjectsOfTypeAll<Player>();
            GameObject activeFallback = null;
            for (int i = 0; i < allPlayers.Length; i++)
            {
                Player p = allPlayers[i];
                if (p == null || p.gameObject == null) continue;
                if (StripCloneSuffix(p.gameObject.name) == targetName)
                {
                    if (!p.gameObject.activeInHierarchy)
                    {
                        return p.gameObject;
                    }
                    if (activeFallback == null) activeFallback = p.gameObject;
                }
            }
            return activeFallback;
        }

        private static GameObject SearchEvolutionTree(GameObject node, string targetName, HashSet<Player> visited)
        {
            if (node == null) return null;
            if (StripCloneSuffix(node.name) == targetName) return node;
            Player plr = node.GetComponent<Player>();
            if (plr == null || !visited.Add(plr)) return null;
            Player[] evolves = plr.GetEvolveTo();
            if (evolves != null)
            {
                for (int i = 0; i < evolves.Length; i++)
                {
                    if (evolves[i] == null) continue;
                    GameObject found = SearchEvolutionTree(evolves[i].gameObject, targetName, visited);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static string StripCloneSuffix(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            const string suffix = "(Clone)";
            return name.EndsWith(suffix) ? name.Substring(0, name.Length - suffix.Length) : name;
        }

        private void ApplyStatsSync(PlayerStatsSnapshot[] stats)
        {
            if (!Singleton<SystemPlayers>.HasInstance()) return;
            for (int i = 0; i < stats.Length; i++)
            {
                PlayerStatsSnapshot s = stats[i];
                if (!s.Active) continue;
                PlayerData pd = SystemPlayers.GetPlayer(s.SlotIndex);
                if (pd == null || !pd.IsActive) continue;
                PlayerStats st = pd.StatsGame;
                st.SetStat(PlayerStats.eStat.GoldEarned, s.GoldEarned);
                st.SetStat(PlayerStats.eStat.GoldSpent, s.GoldSpent);
                st.SetStat(PlayerStats.eStat.VitaeEarned, s.VitaeEarned);
                st.SetStat(PlayerStats.eStat.VitaeSpent, s.VitaeSpent);
                st.SetStat(PlayerStats.eStat.FavourEarned, s.FavourEarned);
                st.SetStat(PlayerStats.eStat.FavourSpent, s.FavourSpent);
                st.SetStat(PlayerStats.eStat.EctoplasmEarned, s.EctoplasmEarned);
                st.SetStat(PlayerStats.eStat.EctoplasmSpent, s.EctoplasmSpent);
                st.SetStat(PlayerStats.eStat.XPEarned, s.XPEarned);
                st.SetStat(PlayerStats.eStat.XPSpent, s.XPSpent);
                st.SetStat(PlayerStats.eStat.Level, s.Level);
                st.SetStat(PlayerStats.eStat.BossAttempts, s.BossAttempts);
                st.SetStat(PlayerStats.eStat.HeroVitality, s.Vitality);
                st.SetStat(PlayerStats.eStat.HeroStrength, s.Strength);
                st.SetStat(PlayerStats.eStat.HeroDexterity, s.Dexterity);
                st.SetStat(PlayerStats.eStat.HeroWisdom, s.Wisdom);
                st.SetStat(PlayerStats.eStat.HeroCharisma, s.Charisma);
            }
        }

        private void QueuePositionReconciliation(GameObject go, float targetX, float targetY, float deadband, float snapDist, float rate)
        {
            Vector3 cur = go.transform.position;
            float dx = targetX - cur.x;
            float dy = targetY - cur.y;
            float distSq = dx * dx + dy * dy;
            if (distSq < deadband * deadband)
            {
                _reconErrors.Remove(go);
                return;
            }

            if (distSq > snapDist * snapDist)
            {
                _reconErrors.Remove(go);
                Player p = go.GetComponent<Player>();
                if (p != null && p.GetPlayerData() != null)
                {
                    ReleasePlayerFromTrapsIfFar(p.GetPlayerData(), targetX, targetY);
                }
                TeleportObject(go, targetX, targetY);
                return;
            }

            ReconError re;
            re.ErrX = dx;
            re.ErrY = dy;
            re.Rate = rate;
            _reconErrors[go] = re;
        }

        private static void TeleportObject(GameObject go, float targetX, float targetY)
        {
            if (go == null) return;
            Vector3 cur = go.transform.position;
            Vector3 next = new Vector3(targetX, targetY, cur.z);
            go.transform.position = next;
            Rigidbody rb = go.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.position = next;
                if (!rb.isKinematic)
                {
                    rb.velocity = Vector3.zero;
                }
            }
        }

        private static void ReleasePlayerFromTrapsIfFar(PlayerData pd, float targetX, float targetY)
        {
            if (pd == null) return;
            const float maxDistSq = 64f * 64f;

            if (FiPropTrapInside != null && FiPropTrapData != null && MiPropTrapRelease != null)
            {
                PropTrap[] traps = UnityEngine.Object.FindObjectsOfType<PropTrap>();
                for (int i = 0; i < traps.Length; i++)
                {
                    PropTrap trap = traps[i];
                    if (trap == null) continue;
                    bool inside = (bool)FiPropTrapInside.GetValue(trap);
                    if (!inside) continue;
                    PlayerData holder = FiPropTrapData.GetValue(trap) as PlayerData;
                    if (holder != pd) continue;
                    float dx = trap.transform.position.x - targetX;
                    float dy = trap.transform.position.y - targetY;
                    if (dx * dx + dy * dy > maxDistSq)
                    {
                        MiPropTrapRelease.Invoke(trap, null);
                        CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Released P" + (pd.Id + 1) + " from distant PropTrap.");
                    }
                }
            }

            if (FiPropFodderInside != null && FiPropFodderData != null && MiPropFodderRelease != null)
            {
                PropFodder[] fodders = UnityEngine.Object.FindObjectsOfType<PropFodder>();
                for (int i = 0; i < fodders.Length; i++)
                {
                    PropFodder fodder = fodders[i];
                    if (fodder == null) continue;
                    bool inside = (bool)FiPropFodderInside.GetValue(fodder);
                    if (!inside) continue;
                    PlayerData holder = FiPropFodderData.GetValue(fodder) as PlayerData;
                    if (holder != pd) continue;
                    float dx = fodder.transform.position.x - targetX;
                    float dy = fodder.transform.position.y - targetY;
                    if (dx * dx + dy * dy > maxDistSq)
                    {
                        MiPropFodderRelease.Invoke(fodder, null);
                        CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Released P" + (pd.Id + 1) + " from distant PropFodder.");
                    }
                }
            }
        }

        private void ApplySmoothReconciliation(float dt)
        {
            if (_reconErrors.Count == 0) return;
            float clampedDt = Mathf.Min(Mathf.Max(dt, 0f), 0.05f);
            if (clampedDt <= 0f) return;

            _reconKeys.Clear();
            foreach (KeyValuePair<GameObject, ReconError> kv in _reconErrors)
            {
                _reconKeys.Add(kv.Key);
            }

            for (int i = 0; i < _reconKeys.Count; i++)
            {
                GameObject go = _reconKeys[i];
                if (go == null || !go.activeInHierarchy)
                {
                    _reconErrors.Remove(go);
                    continue;
                }

                ReconError re = _reconErrors[go];
                float t = 1f - Mathf.Exp(-re.Rate * clampedDt);
                float stepX = re.ErrX * t;
                float stepY = re.ErrY * t;

                Vector3 cur = go.transform.position;
                Vector3 next = new Vector3(cur.x + stepX, cur.y + stepY, cur.z);
                go.transform.position = next;
                Rigidbody rb = go.GetComponent<Rigidbody>();
                if (rb != null && !rb.isKinematic)
                {
                    rb.MovePosition(next);
                }

                re.ErrX -= stepX;
                re.ErrY -= stepY;
                if (re.ErrX * re.ErrX + re.ErrY * re.ErrY < 0.04f)
                {
                    _reconErrors.Remove(go);
                }
                else
                {
                    _reconErrors[go] = re;
                }
            }
        }

        private void ApplyRoomStateSync(int roomHash, bool locked, bool encEnded)
        {
            if (!Singleton<SystemLevel>.HasInstance()) return;

            if (encEnded)
            {
                SystemLevel.OnEncounterEnded();
            }

            if (locked) return;

            Room room = FindRoomByHash(roomHash);
            if (room == null || !room.GetDoorsLocked() || FiRoomDoorLocks == null) return;

            List<IDoorLock> locks = FiRoomDoorLocks.GetValue(room) as List<IDoorLock>;
            if (locks == null || locks.Count == 0) return;

            int reconciled = 0;
            _applyingHostAuth = true;
            try
            {
                for (int i = 0; i < locks.Count; i++)
                {
                    IDoorLock dl = locks[i];
                    if (dl == null || !dl.GetLocked()) continue;

                    PropDoorLockBreakable breakable = dl as PropDoorLockBreakable;
                    if (breakable != null)
                    {
                        Health h = breakable.GetComponent<Health>();
                        if (h != null && h.IsAlive())
                        {
                            h.InstaKill(new DamageInfo(9999f, 0f, 0f, Vector2.right, new DamageSource(breakable.gameObject, breakable.gameObject, null)));
                        }
                        if (breakable.GetLocked())
                        {
                            if (FiBreakableLocked != null) FiBreakableLocked.SetValue(breakable, false);
                            Collider col = breakable.GetComponent<Collider>();
                            if (col != null) col.enabled = false;
                        }
                        reconciled++;
                        continue;
                    }

                    PropDoorLockPlate plate = dl as PropDoorLockPlate;
                    if (plate != null)
                    {
                        if (FiPlateLocked != null) FiPlateLocked.SetValue(plate, false);
                        Collider col = plate.GetComponent<Collider>();
                        if (col != null) col.enabled = false;
                        AnimStateMachine asm = plate.GetComponent<AnimStateMachine>();
                        if (asm != null) asm.SetStateIfFound("Activate");
                        reconciled++;
                        continue;
                    }

                    PropDoorLockActionable actionable = dl as PropDoorLockActionable;
                    if (actionable != null)
                    {
                        if (FiActionableLocked != null) FiActionableLocked.SetValue(actionable, false);
                        Collider col = actionable.GetComponent<Collider>();
                        if (col != null) col.enabled = false;
                        AnimStateMachine asm = actionable.GetComponent<AnimStateMachine>();
                        if (asm != null) asm.SetStateIfFound("Depleted");
                        reconciled++;
                    }
                }
            }
            finally
            {
                _applyingHostAuth = false;
            }

            if (reconciled > 0)
            {
                CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Reconciled host room unlock (hash=" + roomHash + ", locks=" + reconciled + ")");
            }
        }

        private static Room FindRoomByHash(int roomHash)
        {
            if (roomHash == 0) return null;
            Room cur = SystemLevel.GetCurrentRoom();
            if (cur != null && GetRoomHash(cur) == roomHash) return cur;

            Room[] rooms = UnityEngine.Object.FindObjectsOfType<Room>();
            for (int i = 0; i < rooms.Length; i++)
            {
                Room r = rooms[i];
                if (r != null && GetRoomHash(r) == roomHash) return r;
            }
            return null;
        }

        private GameObject FindHealthTarget(int key, string prefabName, float px, float py)
        {
            GameObject enemy = FindEnemyObject(key, prefabName, px, py);
            if (enemy != null) return enemy;

            string targetName = StripCloneSuffix(prefabName);
            Health[] roomHealths = null;
            if (Singleton<SystemLevel>.HasInstance())
            {
                Room curRoom = SystemLevel.GetCurrentRoom();
                if (curRoom != null)
                {
                    roomHealths = curRoom.GetComponentsInChildren<Health>(false);
                    GameObject inRoom = FindBestHealthInArray(roomHealths, targetName, px, py, 32f * 32f);
                    if (inRoom != null) return inRoom;
                }
            }

            Health[] allHealths = UnityEngine.Object.FindObjectsOfType<Health>();
            GameObject inScene = FindBestHealthInArray(allHealths, targetName, px, py, 32f * 32f);
            if (inScene != null) return inScene;

            if (roomHealths != null)
            {
                return FindBestHealthInArray(roomHealths, targetName, px, py, 160f * 160f);
            }
            return null;
        }

        private static GameObject FindBestHealthInArray(Health[] candidates, string targetName, float px, float py, float maxDistSq)
        {
            if (candidates == null || candidates.Length == 0) return null;
            GameObject best = null;
            float bestDistSq = maxDistSq;
            for (int i = 0; i < candidates.Length; i++)
            {
                Health h = candidates[i];
                if (h == null || h.gameObject == null || !h.gameObject.activeInHierarchy || !h.IsAlive()) continue;
                GameObject go = h.gameObject;
                if (FindPlayerSlotByGameObject(go) >= 0) continue;
                Player p = go.GetComponent<Player>();
                if (p != null && p.GetPlayerData() != null) continue;
                if (!string.IsNullOrEmpty(targetName) && StripCloneSuffix(go.name) != targetName) continue;

                float dx = go.transform.position.x - px;
                float dy = go.transform.position.y - py;
                float d2 = dx * dx + dy * dy;
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    best = go;
                }
            }
            return best;
        }

        private GameObject FindEnemyObject(int key, string prefabName, float px, float py)
        {
            GameObject found;
            if (key != 0 && _keyToEnemy.TryGetValue(key, out found) && found != null && found.activeInHierarchy)
            {
                return found;
            }
            if (!Singleton<SystemLevel>.HasInstance()) return null;
            List<GameObject> spawned = Singleton<SystemLevel>.Instance.GetMonstersSpawned();
            if (spawned == null) return null;

            string targetName = StripCloneSuffix(prefabName);
            GameObject best = null;
            float bestDistSq = REMOTE_SNAP_DIST * REMOTE_SNAP_DIST;
            for (int i = 0; i < spawned.Count; i++)
            {
                GameObject m = spawned[i];
                if (m == null || !m.activeInHierarchy) continue;
                Health h = m.GetComponent<Health>();
                if (h != null && !h.IsAlive()) continue;
                if (!string.IsNullOrEmpty(targetName) && StripCloneSuffix(m.name) != targetName) continue;
                float dx = m.transform.position.x - px;
                float dy = m.transform.position.y - py;
                float d2 = dx * dx + dy * dy;
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    best = m;
                }
            }
            if (best != null && key != 0)
            {
                _keyToEnemy[key] = best;
                _enemyToKey[best] = key;
            }
            return best;
        }

        private static int FindPlayerSlotByGameObject(GameObject go)
        {
            if (go == null || !Singleton<SystemPlayers>.HasInstance()) return -1;
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                PlayerData pd = SystemPlayers.GetPlayer(i);
                if (pd != null && pd.GameObject == go) return i;
            }
            return -1;
        }

        public static void SetHealthCurrentDirect(Health h, float value)
        {
            if (h == null || FiHealthCurrent == null) return;
            float max = FiHealthMaxFinal != null ? (float)FiHealthMaxFinal.GetValue(h) : h.GetHealthMax();
            if (max > 0f && value > max) value = max;
            FiHealthCurrent.SetValue(h, value);
        }

        public static int GetRoomHash(Room room)
        {
            if (room == null) return 0;
            Vector3 p = room.transform.position;
            unchecked
            {
                int h = 17;
                h = h * 31 + Mathf.RoundToInt(p.x * 10f);
                h = h * 31 + Mathf.RoundToInt(p.y * 10f);
                h = h * 31 + (room.m_doors != null ? room.m_doors.Count : 0);
                return h;
            }
        }

        private void VerifyMapCheck(int hostRooms, int hostHash)
        {
            int localRooms; int localHash;
            ComputeMapFingerprint(out localRooms, out localHash);
            if (localRooms == hostRooms && localHash == hostHash)
            {
                _mapCheckStatus = "Synced (" + localRooms + " rooms)";
                CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Map layout MATCHED host (" + localRooms + " rooms, hash=" + localHash + ")");
            }
            else
            {
                _mapCheckStatus = "Drift (" + localRooms + "/" + hostRooms + ")";
                CrawlOnlinePlugin.Log.LogWarning("[WorldSync] Map layout mismatch: local=" + localRooms + "/" + localHash + " vs host=" + hostRooms + "/" + hostHash);
            }
        }

        private MapBlueprintData BuildHostBlueprint()
        {
            MapGenerator mg = SystemLevel.MapGenerator;
            if (mg == null) return null;
            Room root = mg.GetRootRoom();
            if (root == null) return null;

            Environment env = SystemGame.GetEnvironment();
            Environment nextEnv = SystemGame.GetEnvironmentNext();
            MapBlueprintData bp = new MapBlueprintData();
            bp.LevelIndex = SystemGame.GetLevel();
            bp.EnvName = env != null ? env.GetDisplayName() : string.Empty;
            bp.NextEnvName = nextEnv != null ? nextEnv.GetDisplayName() : bp.EnvName;

            List<MapRoomEntry> entries = new List<MapRoomEntry>();
            Dictionary<Room, int> visited = new Dictionary<Room, int>();
            Queue<Room> q = new Queue<Room>();

            visited[root] = 0;
            q.Enqueue(root);
            entries.Add(CreateRoomEntry(root, -1, -1));

            while (q.Count > 0)
            {
                Room cur = q.Dequeue();
                int curIdx = visited[cur];
                if (cur.m_doors == null) continue;
                for (int d = 0; d < cur.m_doors.Count; d++)
                {
                    Room next = cur.m_doors[d].m_room;
                    if (next == null || visited.ContainsKey(next)) continue;
                    int nextIdx = entries.Count;
                    visited[next] = nextIdx;
                    q.Enqueue(next);
                    entries.Add(CreateRoomEntry(next, (short)curIdx, (short)d));
                }
            }

            bp.Rooms = entries.ToArray();
            return bp;
        }

        private MapRoomEntry CreateRoomEntry(Room room, short parentIndex, short parentDoorIndex)
        {
            MapRoomEntry entry = new MapRoomEntry();
            entry.ParentIndex = parentIndex;
            entry.ParentDoorIndex = parentDoorIndex;
            entry.Depth = (byte)Mathf.Clamp(room.Depth, 0, 255);
            entry.PrefabName = ResolveRecordedRoomPrefabName(room);
            entry.IsPortal = room.m_isPortalRoom;
            entry.IsStore = room.m_isPowerupRoom;
            entry.IsStairs = room.HasStairs();
            if (entry.IsStairs && FiRoomStairs != null)
            {
                Component stairsComp = FiRoomStairs.GetValue(room) as Component;
                if (stairsComp != null)
                {
                    entry.StairsX = stairsComp.transform.position.x;
                    entry.StairsY = stairsComp.transform.position.y;
                }
            }
            return entry;
        }

        private string ResolveRecordedRoomPrefabName(Room room)
        {
            string recorded;
            if (_roomPrefabNames.TryGetValue(room, out recorded) && !string.IsNullOrEmpty(recorded))
            {
                return StripCloneSuffix(recorded);
            }
            string n = room.name ?? string.Empty;
            int idx = n.LastIndexOf(") ");
            if (idx >= 0 && idx + 2 < n.Length)
            {
                n = n.Substring(idx + 2);
            }
            if (n.EndsWith(" Stairs"))
            {
                n = n.Substring(0, n.Length - " Stairs".Length);
            }
            return StripCloneSuffix(n);
        }

        private void TryApplyPendingBlueprint()
        {
            if (_pendingBlueprint == null || !_clientManualMapReady) return;
            if (!Singleton<SystemLevel>.HasInstance() || SystemLevel.MapGenerator == null) return;
            MapGenerator mg = SystemLevel.MapGenerator;
            if (mg.GetFinished()) return;

            int curLevel = Singleton<SystemGame>.HasInstance() ? SystemGame.GetLevel() : 0;
            if (_pendingBlueprint.LevelIndex > 0 && curLevel > 0 && _pendingBlueprint.LevelIndex != curLevel)
            {
                CrawlOnlinePlugin.Log.LogWarning("[WorldSync] Discarding stale map blueprint for level " + _pendingBlueprint.LevelIndex + " (local level=" + curLevel + ")");
                _pendingBlueprint = null;
                return;
            }

            MapBlueprintData bp = _pendingBlueprint;
            _pendingBlueprint = null;
            _clientManualMapReady = false;

            if (bp.Rooms == null || bp.Rooms.Length == 0)
            {
                CrawlOnlinePlugin.Log.LogWarning("[WorldSync] Received empty map blueprint from host.");
                return;
            }

            Environment env = FindEnvironmentByName(bp.EnvName) ?? SystemGame.GetEnvironment();
            Environment nextEnv = FindEnvironmentByName(bp.NextEnvName) ?? SystemGame.GetEnvironmentNext() ?? env;
            if (env == null)
            {
                CrawlOnlinePlugin.Log.LogWarning("[WorldSync] Could not resolve environment '" + bp.EnvName + "'.");
                return;
            }

            if (Singleton<SystemGame>.HasInstance())
            {
                if (FiGameEnvCurr != null) FiGameEnvCurr.SetValue(Singleton<SystemGame>.Instance, env);
                if (FiGameEnvNext != null) FiGameEnvNext.SetValue(Singleton<SystemGame>.Instance, nextEnv);
            }
            if (FiLevelEnv != null) FiLevelEnv.SetValue(Singleton<SystemLevel>.Instance, env);
            if (FiMgEnv != null) FiMgEnv.SetValue(mg, env);

            GameObject roomFolder = FiMgRoomFolder != null ? FiMgRoomFolder.GetValue(mg) as GameObject : null;
            if (roomFolder == null)
            {
                roomFolder = new GameObject("Rooms");
                if (FiMgRoomFolder != null) FiMgRoomFolder.SetValue(mg, roomFolder);
            }

            List<Room> builtRooms = new List<Room>(bp.Rooms.Length);
            Room rootPrefab = FindRoomPrefab(env, bp.Rooms[0].PrefabName, true, false, false);
            if (rootPrefab == null)
            {
                CrawlOnlinePlugin.Log.LogWarning("[WorldSync] Could not resolve root room prefab '" + bp.Rooms[0].PrefabName + "'.");
                return;
            }

            GameObject rootObj = rootPrefab.gameObject.Spawn(new Vector3(0f, 0f, 100f));
            rootObj.transform.parent = roomFolder.transform;
            rootObj.name = "Room (0, 0) RoomRoot";
            Room rootRoom = rootObj.GetComponent<Room>();
            rootRoom.Depth = 0;
            builtRooms.Add(rootRoom);

            if (FiMgRootRoom != null) FiMgRootRoom.SetValue(mg, rootRoom);
            if (FiMgNumRooms != null) FiMgNumRooms.SetValue(mg, 1);
            if (FiMgNumUnusedDoors != null) FiMgNumUnusedDoors.SetValue(mg, rootRoom.m_doors != null ? rootRoom.m_doors.Count : 0);

            for (int i = 1; i < bp.Rooms.Length; i++)
            {
                MapRoomEntry entry = bp.Rooms[i];
                if (entry.ParentIndex < 0 || entry.ParentIndex >= builtRooms.Count)
                {
                    builtRooms.Add(null);
                    continue;
                }
                Room parent = builtRooms[entry.ParentIndex];
                if (parent == null || parent.m_doors == null || entry.ParentDoorIndex < 0 || entry.ParentDoorIndex >= parent.m_doors.Count)
                {
                    builtRooms.Add(null);
                    continue;
                }
                Room childPrefab = FindRoomPrefab(env, entry.PrefabName, false, entry.IsStore, entry.IsPortal);
                if (childPrefab == null)
                {
                    CrawlOnlinePlugin.Log.LogWarning("[WorldSync] Could not resolve room prefab '" + entry.PrefabName + "' (index " + i + ")");
                    builtRooms.Add(null);
                    continue;
                }

                Room child = mg.SpawnFromDoor(childPrefab, parent, parent.m_doors[entry.ParentDoorIndex]);
                if (child == null)
                {
                    CrawlOnlinePlugin.Log.LogWarning("[WorldSync] SpawnFromDoor returned null for '" + entry.PrefabName + "' (index " + i + ")");
                    builtRooms.Add(null);
                    continue;
                }

                child.Depth = entry.Depth;
                builtRooms.Add(child);

                if (entry.IsPortal)
                {
                    mg.SetupPortalRoom(child);
                }
                if (entry.IsStairs && nextEnv != null && nextEnv.GetStairs() != null)
                {
                    GameObject stairsObj = child.SpawnInRoom(nextEnv.GetStairs(), new Vector3(entry.StairsX, entry.StairsY, 0f));
                    if (stairsObj == null)
                    {
                        stairsObj = child.SpawnInRoom(nextEnv.GetStairs());
                    }
                    if (stairsObj != null)
                    {
                        child.SetStairs(stairsObj.GetComponent<Stairs>());
                    }
                    if (FiMgFinalRoom != null) FiMgFinalRoom.SetValue(mg, child);
                    child.OnRoomConnected();
                    child.name += " Stairs";
                }
                if (entry.IsStore)
                {
                    bool storeOk = mg.SpawnPowerupRoom(child);
                    if (FiMgHasPowerupRoom != null) FiMgHasPowerupRoom.SetValue(mg, storeOk);
                }
            }

            for (int i = 0; i < builtRooms.Count; i++)
            {
                if (builtRooms[i] != null)
                {
                    builtRooms[i].OnRoomConnected();
                    builtRooms[i].BuildWalls();
                }
            }

            GameObject swept = FiMgSweptObject != null ? FiMgSweptObject.GetValue(mg) as GameObject : null;
            if (swept != null)
            {
                swept.Despawn();
            }

            mg.OnManualGenerationComplete();

            Action onFirstRoom = FiMgActionOnFirstRoom != null ? FiMgActionOnFirstRoom.GetValue(mg) as Action : null;
            if (onFirstRoom != null) onFirstRoom();
            Action onFinish = FiMgActionOnFinish != null ? FiMgActionOnFinish.GetValue(mg) as Action : null;
            if (onFinish != null) onFinish();

            int validCount = 0;
            for (int i = 0; i < builtRooms.Count; i++) if (builtRooms[i] != null) validCount++;
            CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Built host blueprint: level=" + bp.LevelIndex + ", env=" + env.GetDisplayName() + ", rooms=" + validCount);

            if (_hasPendingMapCheck)
            {
                _hasPendingMapCheck = false;
                VerifyMapCheck(_pendingCheckRooms, _pendingCheckHash);
            }
        }

        private static Environment FindEnvironmentByName(string displayName)
        {
            if (string.IsNullOrEmpty(displayName) || !Singleton<Constants>.HasInstance()) return null;
            Environment[] envs = Singleton<Constants>.Get.m_environments;
            if (envs == null) return null;
            for (int i = 0; i < envs.Length; i++)
            {
                if (envs[i] != null && envs[i].GetDisplayName() == displayName)
                {
                    return envs[i];
                }
            }
            return null;
        }

        private static Room FindRoomPrefab(Environment env, string prefabName, bool isRoot, bool isStore, bool isPortal)
        {
            if (isStore && env != null && env.GetRoomStore() != null) return env.GetRoomStore();
            if (isPortal && env != null && env.GetRoomPortal() != null) return env.GetRoomPortal();

            string target = StripCloneSuffix(prefabName);
            if (!string.IsNullOrEmpty(target) && env != null)
            {
                Room found = SearchSpawnGroupForRoom(env.GetRoomGroupHeroBattle(), target)
                    ?? SearchSpawnGroupForRoom(env.GetRoomGroupStarting(), target)
                    ?? SearchSpawnGroupForRoom(env.GetRoomGroup2p(), target)
                    ?? SearchSpawnGroupForRoom(env.GetRoomGroup3p(), target)
                    ?? SearchSpawnGroupForRoom(env.GetRoomGroup4p(), target);
                if (found != null) return found;
            }

            if (!string.IsNullOrEmpty(target))
            {
                Room[] allRooms = Resources.FindObjectsOfTypeAll<Room>();
                Room fallback = null;
                for (int i = 0; i < allRooms.Length; i++)
                {
                    Room r = allRooms[i];
                    if (r == null || r.gameObject == null) continue;
                    if (StripCloneSuffix(r.gameObject.name) == target)
                    {
                        if (!r.gameObject.activeInHierarchy) return r;
                        if (fallback == null) fallback = r;
                    }
                }
                if (fallback != null) return fallback;
            }

            if (isRoot && env != null)
            {
                SpawnGroup sg = SystemLevel.GetHeroBattleActive() ? env.GetRoomGroupHeroBattle() : env.GetRoomGroupStarting();
                if (sg != null)
                {
                    GameObject obj = sg.GetObject();
                    if (obj != null) return obj.GetComponent<Room>();
                }
            }
            return null;
        }

        private static Room SearchSpawnGroupForRoom(SpawnGroup sg, string targetName)
        {
            if (sg == null || sg.m_items == null) return null;
            for (int i = 0; i < sg.m_items.Count; i++)
            {
                SpawnItem item = sg.m_items[i];
                if (item != null && item.m_object != null && StripCloneSuffix(item.m_object.name) == targetName)
                {
                    Room r = item.m_object.GetComponent<Room>();
                    if (r != null) return r;
                }
            }
            return null;
        }

        private void BroadcastEvolveSync()
        {
            if (!_session.IsHost || !Singleton<SystemPlayers>.HasInstance()) return;

            MenuEvolvePlayer[] mepBySlot = GetMenuEvolvePlayersBySlot();
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                PlayerData pd = SystemPlayers.GetPlayer(i);
                if (pd == null || !pd.IsActive || pd.GameData == null)
                {
                    _evolveSnaps[i] = new EvolvePlayerSync { SlotIndex = (byte)i, Active = false };
                    continue;
                }

                EvolvePlayerSync ep = new EvolvePlayerSync();
                ep.SlotIndex = (byte)i;
                ep.Active = true;
                ep.StateName = string.Empty;
                ep.MainMenuItem = -1;
                ep.EvolveMenuItem = -1;

                MenuEvolvePlayer mep = mepBySlot != null ? mepBySlot[i] : null;
                if (mep != null)
                {
                    ep.StateName = mep.GetStateName() ?? string.Empty;
                    MenuButtonMenu mainMenu = FiEvolvePlayerMenu != null ? FiEvolvePlayerMenu.GetValue(mep) as MenuButtonMenu : null;
                    if (mainMenu != null)
                    {
                        ep.MainMenuItem = (short)mainMenu.GetSelectedId();
                    }
                    MenuEvolvePlayerEvolve sub = FiEvolvePlayerSub != null ? FiEvolvePlayerSub.GetValue(mep) as MenuEvolvePlayerEvolve : null;
                    if (sub != null)
                    {
                        MenuButtonMenu subMenu = sub.GetMenu();
                        if (subMenu != null)
                        {
                            ep.EvolveMenuItem = (short)subMenu.GetSelectedId();
                        }
                    }
                }

                PlayerMonsterData[] md = pd.GameData.GetMonsterData();
                ep.Monster0 = GetMonsterSlotName(md, 0);
                ep.Monster1 = GetMonsterSlotName(md, 1);
                ep.Monster2 = GetMonsterSlotName(md, 2);
                _evolveSnaps[i] = ep;
            }

            byte[] pkt = NetProtocol.WriteEvolveSync(_evolveSnaps);
            _session.Transport.Broadcast(pkt, pkt.Length, NetConstants.CHANNEL_RELIABLE, true);
        }

        private void ApplyEvolveSync(EvolvePlayerSync[] players)
        {
            if (players == null || !Singleton<SystemPlayers>.HasInstance()) return;

            MenuEvolvePlayer[] mepBySlot = GetMenuEvolvePlayersBySlot();
            for (int i = 0; i < players.Length; i++)
            {
                EvolvePlayerSync ep = players[i];
                if (!ep.Active || ep.SlotIndex >= NetConstants.MAX_PLAYERS) continue;
                PlayerData pd = SystemPlayers.GetPlayer(ep.SlotIndex);
                if (pd == null || !pd.IsActive || pd.GameData == null) continue;

                // 1. Reconcile evolved monster prefabs
                bool monsterChanged = false;
                PlayerMonsterData[] md = pd.GameData.GetMonsterData();
                if (md != null)
                {
                    if (ReconcileMonsterSlot(pd, md, 0, ep.Monster0)) monsterChanged = true;
                    if (ReconcileMonsterSlot(pd, md, 1, ep.Monster1)) monsterChanged = true;
                    if (ReconcileMonsterSlot(pd, md, 2, ep.Monster2)) monsterChanged = true;
                }

                // 2. Reconcile MenuEvolvePlayer state & cursors
                MenuEvolvePlayer mep = mepBySlot != null ? mepBySlot[ep.SlotIndex] : null;
                if (mep == null) continue;

                if (monsterChanged)
                {
                    if (MiEvolveInitMonsterButtons != null) MiEvolveInitMonsterButtons.Invoke(mep, null);
                    if (MiEvolveUpdateWrathText != null) MiEvolveUpdateWrathText.Invoke(mep, null);
                }

                string hostState = ep.StateName ?? string.Empty;
                string localState = mep.GetStateName() ?? string.Empty;
                if (string.IsNullOrEmpty(hostState)) continue;

                MenuButtonMenu mainMenu = FiEvolvePlayerMenu != null ? FiEvolvePlayerMenu.GetValue(mep) as MenuButtonMenu : null;
                MenuEvolvePlayerEvolve sub = FiEvolvePlayerSub != null ? FiEvolvePlayerSub.GetValue(mep) as MenuEvolvePlayerEvolve : null;
                MenuButtonMenu evolveMenu = sub != null ? sub.GetMenu() : null;

                if (IsEvolveReadyState(localState) && IsEvolveShoppingState(hostState))
                {
                    CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Evolve desync fix P" + (ep.SlotIndex + 1) + ": client=" + localState + " host=" + hostState + " -> MenuIn");
                    mep.SetState("MenuIn");
                }
                else if (IsEvolveReadyState(hostState) && (localState == "Menu" || localState == "Evolve"))
                {
                    CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Evolve desync fix P" + (ep.SlotIndex + 1) + ": client=" + localState + " host=" + hostState + " -> MenuToReady");
                    mep.SetState("MenuToReady");
                }
                else if (hostState == "Menu" && localState == "Menu")
                {
                    if (mainMenu != null && ep.MainMenuItem >= 0 && mainMenu.GetSelectedId() != ep.MainMenuItem)
                    {
                        mainMenu.SetSelectedItem(ep.MainMenuItem, false);
                    }
                }
                else if (hostState == "Evolve" && localState == "Menu")
                {
                    if (mainMenu != null && ep.MainMenuItem >= 0 && mainMenu.GetSelectedId() != ep.MainMenuItem)
                    {
                        mainMenu.SetSelectedItem(ep.MainMenuItem, false);
                    }
                    mep.SetState("MenuToEvolve");
                }
                else if (hostState == "Menu" && localState == "Evolve")
                {
                    mep.SetState("EvolveOutFast");
                }
                else if (hostState == "Evolve" && localState == "Evolve")
                {
                    if (evolveMenu != null && ep.EvolveMenuItem >= 0 && evolveMenu.GetSelectedId() != ep.EvolveMenuItem)
                    {
                        evolveMenu.SetSelectedItem(ep.EvolveMenuItem, false);
                    }
                }
            }
        }

        private MenuEvolvePlayer[] GetMenuEvolvePlayersBySlot()
        {
            if (_cachedMenuEvolve == null)
            {
                _cachedMenuEvolve = UnityEngine.Object.FindObjectOfType<MenuEvolve>();
            }
            if (_cachedMenuEvolve == null || FiMenuEvolvePlayers == null) return null;
            MenuEvolvePlayer[] arr = FiMenuEvolvePlayers.GetValue(_cachedMenuEvolve) as MenuEvolvePlayer[];
            if (arr == null) return null;

            MenuEvolvePlayer[] bySlot = new MenuEvolvePlayer[NetConstants.MAX_PLAYERS];
            for (int i = 0; i < arr.Length; i++)
            {
                MenuEvolvePlayer mep = arr[i];
                if (mep == null) continue;
                int pid = FiEvolvePlayerId != null ? (int)FiEvolvePlayerId.GetValue(mep) : i;
                if (pid >= 0 && pid < NetConstants.MAX_PLAYERS)
                {
                    bySlot[pid] = mep;
                }
            }
            return bySlot;
        }

        private static string GetMonsterSlotName(PlayerMonsterData[] md, int idx)
        {
            if (md == null || idx < 0 || idx >= md.Length || md[idx] == null) return string.Empty;
            GameObject p = md[idx].GetPrefab();
            return p != null ? StripCloneSuffix(p.name) : string.Empty;
        }

        private static bool ReconcileMonsterSlot(PlayerData pd, PlayerMonsterData[] md, int idx, string targetName)
        {
            if (string.IsNullOrEmpty(targetName) || md == null || idx < 0 || idx >= md.Length || md[idx] == null) return false;
            string currentName = GetMonsterSlotName(md, idx);
            if (currentName == targetName) return false;

            int ignoredIdx;
            GameObject resolved = ResolveMonsterPrefab(pd, targetName, out ignoredIdx);
            if (resolved == null) return false;
            Player plr = resolved.GetComponent<Player>();
            if (plr == null) return false;

            md[idx].Evolve(plr);
            CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Synced P" + (pd.Id + 1) + " monster slot " + idx + ": " + currentName + " -> " + targetName);
            return true;
        }

        private static bool IsEvolveReadyState(string state)
        {
            return state == "MenuToReady" || state == "ReadyIn" || state == "ReadyInWait" || state == "Ready" || state == "Finished";
        }

        private static bool IsEvolveShoppingState(string state)
        {
            return state == "Menu" || state == "MenuToEvolve" || state == "EvolveIn" || state == "Evolve" || state == "EvolveAction" || state == "EvolveOut" || state == "EvolveOutFast";
        }

        private static void ComputeMapFingerprint(out int roomCount, out int layoutHash)
        {
            roomCount = 0;
            layoutHash = 0;
            if (!Singleton<SystemLevel>.HasInstance() || SystemLevel.MapGenerator == null) return;
            MapGenerator mg = SystemLevel.MapGenerator;
            roomCount = mg.GetNumRooms();
            Room root = mg.GetRootRoom();
            if (root == null) return;

            unchecked
            {
                int h = 17;
                HashSet<Room> visited = new HashSet<Room>();
                Queue<Room> q = new Queue<Room>();
                q.Enqueue(root);
                visited.Add(root);
                while (q.Count > 0)
                {
                    Room cur = q.Dequeue();
                    h = h * 31 + GetRoomHash(cur);
                    if (cur.m_doors == null) continue;
                    for (int i = 0; i < cur.m_doors.Count; i++)
                    {
                        Room next = cur.m_doors[i].m_room;
                        if (next != null && visited.Add(next))
                        {
                            q.Enqueue(next);
                        }
                    }
                }
                layoutHash = h;
            }
        }
    }
}
