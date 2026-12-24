using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using CrawlOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace CrawlOnline
{
    [BepInPlugin(PLUGIN_GUID, PLUGIN_NAME, NetConstants.MOD_VERSION)]
    public sealed class CrawlOnlinePlugin : BaseUnityPlugin
    {
        public const string PLUGIN_GUID = "com.crawl.online";
        public const string PLUGIN_NAME = "Crawl Online";

        public static ManualLogSource Log { get; private set; }
        public static ConfigEntry<KeyCode> ToggleUiKey { get; private set; }
        public static ConfigEntry<int> DefaultLocalPort { get; private set; }
        public static ConfigEntry<float> SnapshotRateHz { get; private set; }
        public static ConfigEntry<bool> AutoOpenLobbyOnMainMenu { get; private set; }
        public static ConfigEntry<bool> EnableDebugOverlay { get; private set; }

        private Harmony _harmony;

        private void Awake()
        {
            Log = Logger;
            Log.LogInfo("Initializing " + PLUGIN_NAME + " v" + NetConstants.MOD_VERSION + "...");

            ToggleUiKey = Config.Bind("General", "ToggleUiKey", KeyCode.F9, "Key to show/hide the Crawl Online lobby window.");
            DefaultLocalPort = Config.Bind("LocalTest", "DefaultLocalPort", NetConstants.DEFAULT_LOCAL_PORT, "Default UDP port for local/LAN test mode.");
            SnapshotRateHz = Config.Bind("Network", "SnapshotRateHz", 20f, "Host world-state snapshot rate in Hz (5-30).");
            AutoOpenLobbyOnMainMenu = Config.Bind("General", "AutoOpenLobbyOnMainMenu", true, "Open the online lobby window automatically on launch.");
            EnableDebugOverlay = Config.Bind("Debug", "EnableDebugOverlay", false, "Show extra sync diagnostics.");

            _harmony = new Harmony(PLUGIN_GUID);
            List<Type> patchTypes = new List<Type>();
            Type[] asmTypes = typeof(CrawlOnlinePlugin).Assembly.GetTypes();
            for (int i = 0; i < asmTypes.Length; i++)
            {
                Type t = asmTypes[i];
                if (t.GetCustomAttributes(typeof(HarmonyPatch), false).Length > 0)
                {
                    patchTypes.Add(t);
                }
            }
            patchTypes.Sort(delegate(Type a, Type b) { return StringComparer.Ordinal.Compare(a.Name, b.Name); });
            int patchedCount = 0;
            for (int i = 0; i < patchTypes.Count; i++)
            {
                if (ApplyPatchGroup(patchTypes[i].Name, patchTypes[i]))
                {
                    patchedCount++;
                }
            }
            Log.LogInfo("[Harmony] Applied " + patchedCount + "/" + patchTypes.Count + " patch classes.");

            gameObject.AddComponent<OnlineManager>();

            Log.LogInfo(PLUGIN_NAME + " loaded successfully.");
        }

        private bool ApplyPatchGroup(string label, Type patchType)
        {
            try
            {
                _harmony.CreateClassProcessor(patchType).Patch();
                Log.LogInfo("[Harmony] Patched " + label);
                return true;
            }
            catch (Exception ex)
            {
                Log.LogError("[Harmony] Failed patching " + label + ": " + ex);
                return false;
            }
        }
    }
}
