using System;
using HarmonyLib;
using Steamworks;

namespace CrawlOnline.Patches
{
    /// <summary>
    /// Prevents Steam Overlay and window focus loss from silently pausing one player
    /// during an active online lobby or multiplayer match.
    /// </summary>
    [HarmonyPatch(typeof(SystemSteam), "GameOverlayActivated", new Type[] { typeof(GameOverlayActivated_t) })]
    public static class SteamOverlayNoPausePatch
    {
        [HarmonyPrefix]
        public static bool Prefix()
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.IsInLobbyOrGame)
            {
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SystemLevel), "OnApplicationFocus", new Type[] { typeof(bool) })]
    public static class SystemLevelNoFocusPausePatch
    {
        [HarmonyPrefix]
        public static bool Prefix()
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.IsInLobbyOrGame)
            {
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Keeps our OnlineManager MonoBehaviour enabled even if SystemTime.PauseGame() disables
    /// scene MonoBehaviours, so network packets, lobby invites, and pings keep flowing.
    /// </summary>
    [HarmonyPatch(typeof(SystemTime), "PauseGame", new Type[0])]
    public static class SystemTimeKeepModAlivePatch
    {
        [HarmonyPostfix]
        public static void Postfix()
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null)
            {
                if (!mgr.enabled) mgr.enabled = true;
                if (mgr.UI != null && !mgr.UI.enabled) mgr.UI.enabled = true;
            }
        }
    }
}
