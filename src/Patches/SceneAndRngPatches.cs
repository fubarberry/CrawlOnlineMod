using System;
using System.Reflection;
using CrawlOnline.Sync;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CrawlOnline.Patches
{
    [HarmonyPatch(typeof(SystemMain), "LoadLevel", new Type[] { typeof(string) })]
    public static class SystemMainLoadLevelStringPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(string levelName)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsInGameOrLoading) return true;
            if (mgr.Session.IsHostInitiatedSceneLoad) return true;

            if (mgr.Session.IsHost)
            {
                mgr.Session.HostBroadcastSceneLoad(levelName, SystemGame.GetLevel() + 1);
                return true;
            }

            // Clients wait for Host's S2C_LoadScene packet
            CrawlOnlinePlugin.Log.LogInfo("[ScenePatch] Blocked client-initiated LoadLevel(" + levelName + ")");
            return false;
        }
    }

    [HarmonyPatch(typeof(SystemMain), "LoadLevel", new Type[] { typeof(int) })]
    public static class SystemMainLoadLevelIntPatch
    {
        // Crawl build indices from globalgamemanagers (Unity 5.4 lacks SceneUtility.GetScenePathByBuildIndex)
        private static readonly string[] BuildSceneNames = new string[]
        {
            "SceneMenuMain",
            "SceneMenuIntroAnimatic",
            "SceneGame",
            "SceneMenuEvolve",
            "SceneMenuBoss",
            "SceneMenuBossHydra",
            "SceneMenuBossBuriedStatue",
            "SceneMenuLose",
            "SceneMenuWin",
            "SceneMenuUnlock"
        };

        [HarmonyPrefix]
        public static bool Prefix(int levelid)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsInGameOrLoading) return true;
            if (mgr.Session.IsHostInitiatedSceneLoad) return true;

            if (mgr.Session.IsHost)
            {
                if (levelid >= 0 && levelid < BuildSceneNames.Length)
                {
                    mgr.Session.HostBroadcastSceneLoad(BuildSceneNames[levelid], SystemGame.GetLevel() + 1);
                }
                return true;
            }

            CrawlOnlinePlugin.Log.LogInfo("[ScenePatch] Blocked client-initiated LoadLevel(" + levelid + ")");
            return false;
        }
    }

    [HarmonyPatch(typeof(MapGenerator), "CoroutineBuildMap")]
    public static class MapGeneratorSeedPatch
    {
        [HarmonyPrefix]
        public static void Prefix()
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsInGameOrLoading) return;
            int seed = SessionManager.ComputeLevelSeed(mgr.Session.MasterSeed, 9001 + SystemGame.GetLevel());
            UnityEngine.Random.InitState(seed);
            CrawlOnlinePlugin.Log.LogInfo("[RNG] Seeded MapGenerator with " + seed + " (level " + SystemGame.GetLevel() + ")");
        }
    }

    [HarmonyPatch(typeof(SystemMenu), "StartAttractMode", new Type[0])]
    public static class SystemMenuBlockAttractModePatch
    {
        [HarmonyPrefix]
        public static bool Prefix()
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null) return true;
            if (mgr.Session.IsInLobbyOrGame || (mgr.UI != null && mgr.UI.IsWindowVisible))
            {
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SystemTutorial), "GetActive", new Type[0])]
    public static class SystemTutorialDisableOnlinePatch
    {
        [HarmonyPrefix]
        public static bool Prefix(ref bool __result)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.IsInGameOrLoading)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(HeroBattleManager), "StartHeroBattle", new Type[] { typeof(GameObject), typeof(Room), typeof(EffectFlicker), typeof(GameObject) })]
    public static class HeroBattleSeedPatch
    {
        public struct RngSave
        {
            public bool Saved;
            public UnityEngine.Random.State State;
        }

        [HarmonyPrefix]
        public static void Prefix(out RngSave __state)
        {
            __state = new RngSave();
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsInGameOrLoading) return;
            __state.Saved = true;
            __state.State = UnityEngine.Random.state;
            int seed = SessionManager.ComputeLevelSeed(mgr.Session.MasterSeed, 7777);
            UnityEngine.Random.InitState(seed);
            CrawlOnlinePlugin.Log.LogInfo("[RNG] Seeded HeroBattleManager with " + seed);
        }

        [HarmonyPostfix]
        public static void Postfix(RngSave __state)
        {
            if (__state.Saved)
            {
                UnityEngine.Random.state = __state.State;
            }
        }
    }

    [HarmonyPatch(typeof(SystemGame), "OnLevelLoad", new Type[] { typeof(bool), typeof(bool) })]
    public static class SystemGameOnLevelLoadSeedPatch
    {
        [HarmonyPrefix]
        public static void Prefix(bool isGameScene)
        {
            if (!isGameScene) return;
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsInGameOrLoading) return;
            int seed = SessionManager.ComputeLevelSeed(mgr.Session.MasterSeed, 31337 + SystemGame.GetLevel());
            UnityEngine.Random.InitState(seed);
            CrawlOnlinePlugin.Log.LogInfo("[RNG] Seeded SystemGame.OnLevelLoad with " + seed + " (level " + SystemGame.GetLevel() + ")");
        }
    }

    [HarmonyPatch(typeof(SystemLevel), "SpawnRoomContent", new Type[] { typeof(Room) })]
    public static class SystemLevelSpawnRoomContentSeedPatch
    {
        [HarmonyPrefix]
        public static void Prefix(Room room)
        {
            if (room == null) return;
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsInGameOrLoading) return;
            int seed = SessionManager.ComputeLevelSeed(mgr.Session.MasterSeed, WorldSyncManager.GetRoomHash(room) ^ (SystemGame.GetLevel() * 7919));
            UnityEngine.Random.InitState(seed);
        }
    }

    [HarmonyPatch(typeof(PowerupRoomManager), "SpawnPowerupRoom", new Type[] { typeof(Room) })]
    public static class PowerupRoomSeedPatch
    {
        [HarmonyPrefix]
        public static void Prefix()
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsInGameOrLoading) return;
            int seed = SessionManager.ComputeLevelSeed(mgr.Session.MasterSeed, 55555 + SystemGame.GetLevel());
            UnityEngine.Random.InitState(seed);
        }
    }

    [HarmonyPatch(typeof(MapGenerator), "Start", new Type[] { typeof(Environment), typeof(Action), typeof(Action), typeof(bool) })]
    public static class MapGeneratorStartPatch
    {
        [HarmonyPrefix]
        public static void Prefix(ref bool manualGeneration)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.IsInGameOrLoading && mgr.Session.IsClient && !manualGeneration)
            {
                manualGeneration = true;
                CrawlOnlinePlugin.Log.LogInfo("[WorldSync] Client waiting for host S2C_MapBlueprint instead of running local CoroutineBuildMap.");
            }
        }

        [HarmonyPostfix]
        public static void Postfix(MapGenerator __instance)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.IsInGameOrLoading && mgr.Session.IsClient)
            {
                mgr.WorldSync.OnClientMapGeneratorReady(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(MapGenerator), "SpawnFromDoor", new Type[] { typeof(Room), typeof(Room), typeof(DoorData) })]
    public static class MapGeneratorSpawnFromDoorRecordPatch
    {
        [HarmonyPostfix]
        public static void Postfix(Room prefab, Room __result)
        {
            if (__result == null || prefab == null) return;
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.IsInGameOrLoading && mgr.Session.IsHost)
            {
                mgr.WorldSync.RecordRoomPrefab(__result, prefab.name);
            }
        }
    }

    [HarmonyPatch(typeof(Room), "Awake", new Type[0])]
    public static class RoomAwakeRecordPrefabPatch
    {
        [HarmonyPostfix]
        public static void Postfix(Room __instance)
        {
            if (__instance == null) return;
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.IsInGameOrLoading && mgr.Session.IsHost)
            {
                mgr.WorldSync.RecordRoomPrefabIfMissing(__instance, __instance.gameObject.name);
            }
        }
    }

    [HarmonyPatch(typeof(MenuMain), "OnUpdateState", new Type[] { typeof(int), typeof(string) })]
    public static class MenuMainBlockAttractTimerPatch
    {
        private static readonly FieldInfo FiAttractTimer = AccessTools.Field(typeof(MenuMain), "m_attractModeTimer");

        [HarmonyPrefix]
        public static void Prefix(MenuMain __instance)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null) return;
            if (mgr.Session.IsInLobbyOrGame || (mgr.UI != null && mgr.UI.IsWindowVisible))
            {
                if (FiAttractTimer != null)
                {
                    FiAttractTimer.SetValue(__instance, 0f);
                }
            }
        }
    }

    [HarmonyPatch(typeof(LevelTitle), "Start", new Type[0])]
    public static class LevelTitleStartSeedPatch
    {
        [HarmonyPrefix]
        public static void Prefix(out HeroBattleSeedPatch.RngSave __state)
        {
            __state = new HeroBattleSeedPatch.RngSave();
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsInGameOrLoading) return;
            __state.Saved = true;
            __state.State = UnityEngine.Random.state;
            UnityEngine.Random.InitState(SessionManager.ComputeLevelSeed(mgr.Session.MasterSeed, 44444 + SystemGame.GetLevel()));
        }

        [HarmonyPostfix]
        public static void Postfix(HeroBattleSeedPatch.RngSave __state)
        {
            if (__state.Saved)
            {
                UnityEngine.Random.state = __state.State;
            }
        }
    }

    [HarmonyPatch(typeof(SpawnGroup), "Start", new Type[0])]
    public static class SpawnGroupStartSeedPatch
    {
        [HarmonyPrefix]
        public static void Prefix(SpawnGroup __instance, out HeroBattleSeedPatch.RngSave __state)
        {
            __state = new HeroBattleSeedPatch.RngSave();
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsInGameOrLoading || __instance == null) return;
            __state.Saved = true;
            __state.State = UnityEngine.Random.state;
            Vector3 p = __instance.transform.position;
            unchecked
            {
                int key = 61231 + SystemGame.GetLevel() * 131;
                string n = __instance.name ?? string.Empty;
                for (int i = 0; i < n.Length; i++) key = key * 31 + n[i];
                key = key * 31 + Mathf.RoundToInt(p.x * 10f);
                key = key * 31 + Mathf.RoundToInt(p.y * 10f);
                UnityEngine.Random.InitState(SessionManager.ComputeLevelSeed(mgr.Session.MasterSeed, key));
            }
        }

        [HarmonyPostfix]
        public static void Postfix(HeroBattleSeedPatch.RngSave __state)
        {
            if (__state.Saved)
            {
                UnityEngine.Random.state = __state.State;
            }
        }
    }
}
