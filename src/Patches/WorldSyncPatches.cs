using System;
using System.Reflection;
using CrawlOnline.Sync;
using HarmonyLib;
using UnityEngine;

namespace CrawlOnline.Patches
{
    [HarmonyPatch(typeof(Health), "Damage", new Type[] { typeof(DamageInfo), typeof(bool) })]
    public static class HealthDamagePatch
    {
        public struct DamagePatchState
        {
            public bool PrevDelayDeath;
            public HealthTargetIdentity Target;
        }

        private static readonly FieldInfo FiDelayDeath = AccessTools.Field(typeof(Health), "m_delayDeath");
        private static readonly FieldInfo FiDelayedDeathInfo = AccessTools.Field(typeof(Health), "m_delayedDeathInfo");

        [HarmonyPrefix]
        public static void Prefix(Health __instance, out DamagePatchState __state)
        {
            __state = new DamagePatchState();
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || mgr.Session.State != SessionState.InGame || mgr.WorldSync.ApplyingHostAuth) return;

            if (mgr.Session.IsClient && FiDelayDeath != null)
            {
                __state.PrevDelayDeath = (bool)FiDelayDeath.GetValue(__instance);
                FiDelayDeath.SetValue(__instance, true);
            }
            else if (mgr.Session.IsHost)
            {
                __state.Target = mgr.WorldSync.CaptureHealthTarget(__instance);
            }
        }

        [HarmonyPostfix]
        public static void Postfix(Health __instance, DamageInfo damage, bool hitFriendly, bool __result, DamagePatchState __state)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.State == SessionState.InGame && mgr.Session.IsClient && !mgr.WorldSync.ApplyingHostAuth && FiDelayDeath != null)
            {
                FiDelayDeath.SetValue(__instance, __state.PrevDelayDeath);
                if (!__state.PrevDelayDeath && FiDelayedDeathInfo != null)
                {
                    FiDelayedDeathInfo.SetValue(__instance, null);
                }
            }

            if (!__result) return;
            if (mgr == null || mgr.Session.State != SessionState.InGame) return;
            if (mgr.WorldSync.ApplyingHostAuth) return;

            if (mgr.Session.IsHost)
            {
                int attackerSlot = (damage != null && damage.m_source != null && damage.m_source.m_sourcePlayer != null)
                    ? damage.m_source.m_sourcePlayer.Id
                    : -1;
                mgr.WorldSync.BroadcastHealthEvent(__state.Target, __instance, __instance.IsDead(), attackerSlot);
            }
        }
    }

    [HarmonyPatch(typeof(Health), "DamageNoSource", new Type[] { typeof(float) })]
    public static class HealthDamageNoSourcePatch
    {
        [HarmonyPostfix]
        public static void Postfix(Health __instance, float amount, bool __result)
        {
            if (!__result) return;
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || mgr.Session.State != SessionState.InGame) return;
            if (mgr.WorldSync.ApplyingHostAuth) return;

            if (mgr.Session.IsHost)
            {
                mgr.WorldSync.BroadcastHealthEvent(__instance, __instance.IsDead(), -1);
            }
        }
    }

    [HarmonyPatch(typeof(Health), "Heal", new Type[] { typeof(float) })]
    public static class HealthHealPatch
    {
        [HarmonyPostfix]
        public static void Postfix(Health __instance, float amount)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || mgr.Session.State != SessionState.InGame) return;
            if (mgr.WorldSync.ApplyingHostAuth) return;

            if (mgr.Session.IsHost && amount > 0f)
            {
                mgr.WorldSync.BroadcastHealthEvent(__instance, false, -1);
            }
        }
    }

    [HarmonyPatch(typeof(Health), "InstaKill", new Type[] { typeof(DamageInfo) })]
    public static class HealthInstaKillPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(Health __instance, DamageInfo info, out HealthTargetIdentity __state)
        {
            __state = new HealthTargetIdentity();
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || mgr.Session.State != SessionState.InGame) return true;
            if (mgr.WorldSync.ApplyingHostAuth) return true;

            if (mgr.Session.IsClient)
            {
                // Wait for Host-authoritative kill confirmation
                return false;
            }
            if (mgr.Session.IsHost)
            {
                __state = mgr.WorldSync.CaptureHealthTarget(__instance);
            }
            return true;
        }

        [HarmonyPostfix]
        public static void Postfix(Health __instance, DamageInfo info, HealthTargetIdentity __state)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || mgr.Session.State != SessionState.InGame) return;
            if (mgr.WorldSync.ApplyingHostAuth) return;

            if (mgr.Session.IsHost)
            {
                int attackerSlot = (info != null && info.m_source != null && info.m_source.m_sourcePlayer != null)
                    ? info.m_source.m_sourcePlayer.Id
                    : -1;
                mgr.WorldSync.BroadcastHealthEvent(__state, __instance, true, attackerSlot);
            }
        }
    }

    [HarmonyPatch(typeof(Health), "Suicide", new Type[0])]
    public static class HealthSuicidePatch
    {
        [HarmonyPrefix]
        public static bool Prefix(Health __instance, out HealthTargetIdentity __state)
        {
            __state = new HealthTargetIdentity();
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || mgr.Session.State != SessionState.InGame || mgr.WorldSync.ApplyingHostAuth) return true;

            if (mgr.Session.IsClient)
            {
                return false;
            }
            if (mgr.Session.IsHost)
            {
                __state = mgr.WorldSync.CaptureHealthTarget(__instance);
            }
            return true;
        }

        [HarmonyPostfix]
        public static void Postfix(Health __instance, HealthTargetIdentity __state)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || mgr.Session.State != SessionState.InGame) return;
            if (mgr.WorldSync.ApplyingHostAuth) return;

            if (mgr.Session.IsHost)
            {
                mgr.WorldSync.BroadcastHealthEvent(__state, __instance, true, -1);
            }
        }
    }

    [HarmonyPatch(typeof(PropSpawner), "TrySpawnMonster", new Type[] { typeof(Player) })]
    public static class PropSpawnerTrySpawnPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(ref bool __result)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.State == SessionState.InGame && mgr.Session.IsClient && !mgr.WorldSync.ApplyingHostAuth)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SystemLevel), "SpawnMonster", new Type[] { typeof(PlayerData), typeof(GameObject), typeof(Vector2), typeof(bool) })]
    public static class SystemLevelSpawnMonsterPatch
    {
        [HarmonyPostfix]
        public static void Postfix(PlayerData plrData, GameObject monsterPrefab, Vector2 position, bool flipMonster, bool __result)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || mgr.Session.State != SessionState.InGame || !mgr.Session.IsHost) return;
            if (!__result || plrData == null || monsterPrefab == null) return;
            mgr.WorldSync.BroadcastMonsterSpawn((byte)plrData.Id, monsterPrefab.name, position.x, position.y, flipMonster);
        }
    }

    [HarmonyPatch(typeof(Ghost), "SpawnFodder", new Type[0])]
    public static class GhostSpawnFodderPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(ref bool __result)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.State == SessionState.InGame && mgr.Session.IsClient && !mgr.WorldSync.ApplyingHostAuth)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SystemLevel), "SpawnFodder", new Type[] { typeof(Player), typeof(Vector2) })]
    public static class SystemLevelSpawnFodderPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(ref bool __result)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.State == SessionState.InGame && mgr.Session.IsClient && !mgr.WorldSync.ApplyingHostAuth)
            {
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPostfix]
        public static void Postfix(Player fromPlayer, Vector2 position, bool __result)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || mgr.Session.State != SessionState.InGame || !mgr.Session.IsHost) return;
            if (!__result || fromPlayer == null) return;
            mgr.WorldSync.OnHostFodderSpawned(fromPlayer.GetPlayerData(), position);
        }
    }

    [HarmonyPatch(typeof(Ghost), "OnDisable", new Type[0])]
    public static class GhostOnDisableCleanupPatch
    {
        private static readonly FieldInfo FiGhostSuckyEffect = AccessTools.Field(typeof(Ghost), "m_suckyEffect");
        private static readonly FieldInfo FiGhostSuckTimer = AccessTools.Field(typeof(Ghost), "m_spawnerSuckTimer");
        private static readonly FieldInfo FiGhostSuckSpeed = AccessTools.Field(typeof(Ghost), "m_spawnerSuckSpeed");

        [HarmonyPostfix]
        public static void Postfix(Ghost __instance)
        {
            if (FiGhostSuckyEffect != null)
            {
                GameObject suck = FiGhostSuckyEffect.GetValue(__instance) as GameObject;
                if (suck != null)
                {
                    suck.Despawn();
                    FiGhostSuckyEffect.SetValue(__instance, null);
                }
            }
            if (FiGhostSuckTimer != null) FiGhostSuckTimer.SetValue(__instance, 0f);
            if (FiGhostSuckSpeed != null) FiGhostSuckSpeed.SetValue(__instance, 0f);
        }
    }

    [HarmonyPatch(typeof(Ghost), "UpdateSpawnerSuckage", new Type[0])]
    public static class GhostUpdateSpawnerSuckagePatch
    {
        private static readonly FieldInfo FiGhostSuckyEffect = AccessTools.Field(typeof(Ghost), "m_suckyEffect");

        [HarmonyPrefix]
        public static bool Prefix(Ghost __instance)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.State == SessionState.InGame && mgr.Session.IsClient)
            {
                if (FiGhostSuckyEffect != null)
                {
                    GameObject suck = FiGhostSuckyEffect.GetValue(__instance) as GameObject;
                    if (suck != null)
                    {
                        suck.Despawn();
                        FiGhostSuckyEffect.SetValue(__instance, null);
                    }
                }
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SystemLevel), "OnMonsterSpawned", new Type[] { typeof(GameObject) })]
    public static class SystemLevelOnMonsterSpawnedPatch
    {
        [HarmonyPostfix]
        public static void Postfix(GameObject monster)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsInGameOrLoading) return;
            mgr.WorldSync.RegisterMonster(monster);
        }
    }

    [HarmonyPatch(typeof(SystemLevel), "OnMonsterDespawned", new Type[] { typeof(GameObject) })]
    public static class SystemLevelOnMonsterDespawnedPatch
    {
        [HarmonyPostfix]
        public static void Postfix(GameObject monster)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsInGameOrLoading) return;
            mgr.WorldSync.UnregisterMonster(monster);
        }
    }

    [HarmonyPatch(typeof(SystemLevel), "OnEncounterEnded", new Type[0])]
    public static class SystemLevelOnEncounterEndedPatch
    {
        [HarmonyPostfix]
        public static void Postfix()
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsHost || mgr.Session.State != SessionState.InGame) return;
            mgr.WorldSync.BroadcastRoomState(SystemLevel.GetCurrentRoom(), true);
            mgr.WorldSync.BroadcastStatsSync();
        }
    }

    [HarmonyPatch(typeof(SystemPlayers), "OnHeroChange", new Type[0])]
    public static class SystemPlayersOnHeroChangePatch
    {
        [HarmonyPostfix]
        public static void Postfix()
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || !mgr.Session.IsHost || mgr.Session.State != SessionState.InGame) return;
            mgr.WorldSync.BroadcastHeroChanged();
            mgr.WorldSync.BroadcastStatsSync();
        }
    }
}
