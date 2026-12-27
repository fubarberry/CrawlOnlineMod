using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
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
        public static ConfigEntry<bool> ClientLocalPrediction { get; private set; }
        public static ConfigEntry<bool> AutoOpenLobbyOnMainMenu { get; private set; }
        public static ConfigEntry<bool> EnableDebugOverlay { get; private set; }
        public static ConfigEntry<BotDifficulty> BotDifficulty { get; private set; }
        public static string BuildTag { get; private set; }

        private Harmony _harmony;

        private void Awake()
        {
            Log = Logger;
            BuildTag = ResolveBuildTag();
            Log.LogInfo("Initializing " + PLUGIN_NAME + " " + BuildTag + "...");

            ToggleUiKey = Config.Bind("General", "ToggleUiKey", KeyCode.F9, "Key to show/hide the Crawl Online lobby window.");
            DefaultLocalPort = Config.Bind("LocalTest", "DefaultLocalPort", NetConstants.DEFAULT_LOCAL_PORT, "Default UDP port for local/LAN test mode.");
            SnapshotRateHz = Config.Bind("Network", "SnapshotRateHz", 20f, "Host world-state snapshot rate in Hz (5-30).");
            ClientLocalPrediction = Config.Bind("Network", "ClientLocalPrediction", true, "Predict local player movement/actions immediately on clients to hide network latency.");
            AutoOpenLobbyOnMainMenu = Config.Bind("General", "AutoOpenLobbyOnMainMenu", true, "Open the online lobby window automatically on launch.");
            EnableDebugOverlay = Config.Bind("Debug", "EnableDebugOverlay", false, "Show extra sync diagnostics.");
            BotDifficulty = Config.Bind("Gameplay", "BotDifficulty", Net.BotDifficulty.Easy, "Bot difficulty preset for lobby bots and disconnect-takeover bots (Host setting).");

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

        private static string ResolveBuildTag()
        {
            string suffix = string.Empty;
            try
            {
                string loc = typeof(CrawlOnlinePlugin).Assembly.Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    string dir = Path.GetDirectoryName(loc);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        string verFile = Path.Combine(dir, ".version");
                        if (File.Exists(verFile))
                        {
                            string[] lines = File.ReadAllLines(verFile);
                            if (lines.Length > 0)
                            {
                                string raw = lines[0].Trim();
                                if (IsHexString(raw, 7, 40))
                                {
                                    suffix = raw.Substring(0, 7);
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore IO errors reading .version
            }

            if (string.IsNullOrEmpty(suffix))
            {
                try
                {
                    object[] attrs = typeof(CrawlOnlinePlugin).Assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                    if (attrs != null && attrs.Length > 0)
                    {
                        AssemblyInformationalVersionAttribute attr = attrs[0] as AssemblyInformationalVersionAttribute;
                        if (attr != null && !string.IsNullOrEmpty(attr.InformationalVersion))
                        {
                            int plus = attr.InformationalVersion.IndexOf('+');
                            if (plus >= 0 && plus + 1 < attr.InformationalVersion.Length)
                            {
                                suffix = attr.InformationalVersion.Substring(plus + 1);
                            }
                        }
                    }
                }
                catch
                {
                    // Ignore reflection errors
                }
            }

            string baseTag = "v" + NetConstants.MOD_VERSION + " (p" + NetConstants.PROTOCOL_VERSION;
            if (!string.IsNullOrEmpty(suffix))
            {
                return baseTag + " · " + suffix + ")";
            }
            return baseTag + ")";
        }

        private static bool IsHexString(string s, int minLen, int maxLen)
        {
            if (string.IsNullOrEmpty(s) || s.Length < minLen || s.Length > maxLen) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!isHex) return false;
            }
            return true;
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
