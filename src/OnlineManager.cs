using System;
using System.Reflection;
using CrawlOnline.Net;
using CrawlOnline.Sync;
using CrawlOnline.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CrawlOnline
{
    /// <summary>
    /// Persistent DontDestroyOnLoad coordinator owning the active network transport,
    /// SessionManager, WorldSyncManager, and IMGUI overlay.
    /// </summary>
    public sealed class OnlineManager : MonoBehaviour
    {
        public static OnlineManager Instance { get; private set; }

        public SessionManager Session { get; private set; }
        public WorldSyncManager WorldSync { get; private set; }
        public OnlineUI UI { get; private set; }
        public SteamTransport SteamTransport { get; private set; }
        public UdpLocalTransport UdpTransport { get; private set; }

        private bool _cliProcessed;
        private bool _firstUpdateLogged;
        private bool _updateErrorLogged;
        private bool _lastUiVisible;

        // Present on Linux Crawl build, absent on Windows Crawl build
        private static readonly MethodInfo MiSetCursorLockOverride = AccessTools.Method(typeof(SystemInput), "SetCursorLockOverride", new Type[] { typeof(bool) });

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;

            Session = new SessionManager();
            Session.LocalPredictionEnabled = CrawlOnlinePlugin.ClientLocalPrediction.Value;
            Session.BotDifficulty = CrawlOnlinePlugin.BotDifficulty.Value;
            WorldSync = new WorldSyncManager(Session);
            SteamTransport = new SteamTransport();
            UdpTransport = new UdpLocalTransport();
            UdpTransport.LogCallback = delegate(string msg) { CrawlOnlinePlugin.Log.LogInfo(msg); };

            // Default to Steam transport so +connect_lobby and friend invites work immediately
            Session.SetTransport(SteamTransport);

            UI = gameObject.AddComponent<OnlineUI>();
            UI.Initialize(this);

            CrawlOnlinePlugin.Log.LogInfo("[OnlineManager] Initialized.");
        }

        private void OnEnable()
        {
            SceneManager.sceneLoaded += HandleUnitySceneLoaded;
        }

        private void OnDisable()
        {
            SceneManager.sceneLoaded -= HandleUnitySceneLoaded;
        }

        private void Start()
        {
            Application.runInBackground = true;
            CrawlOnlinePlugin.Log.LogInfo("[OnlineManager] Start (scene=" + SceneManager.GetActiveScene().name + ")");
        }

        private void HandleUnitySceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (Session == null || !Session.IsInGameOrLoading) return;
            WorldSync.ResetForScene();
            Session.OnLocalSceneLoaded(scene.name);
        }

        public void UseSteamTransport()
        {
            if (Session.Transport != SteamTransport)
            {
                Session.SetTransport(SteamTransport);
            }
        }

        public void HostSteamLobby(bool friendsOnly)
        {
            UseSteamTransport();
            SteamTransport.CreateLobby(friendsOnly, NetConstants.MAX_PLAYERS);
        }

        public void JoinSteamLobby(ulong lobbyId)
        {
            UseSteamTransport();
            SteamTransport.JoinLobby(lobbyId);
        }

        public void HostLocalUdp(int port, string playerName)
        {
            if (Session.Transport != UdpTransport)
            {
                Session.SetTransport(UdpTransport);
            }
            UdpTransport.HostLocal(port, playerName, NetConstants.MAX_PLAYERS);
        }

        public void JoinLocalUdp(string ip, int port, string playerName)
        {
            if (Session.Transport != UdpTransport)
            {
                Session.SetTransport(UdpTransport);
            }
            Session.SetStatus("Connecting to " + ip + ":" + port + "...");
            UdpTransport.JoinLocal(ip, port, playerName);
        }

        private void Update()
        {
            try
            {
                if (!_firstUpdateLogged)
                {
                    _firstUpdateLogged = true;
                    CrawlOnlinePlugin.Log.LogInfo("[OnlineManager] First Update frame (scene=" + SceneManager.GetActiveScene().name + ")");
                }

                if (!_cliProcessed)
                {
                    _cliProcessed = true;
                    ProcessCliLaunchArgs();
                }

                if (Session.IsInLobbyOrGame || (UdpTransport != null && UdpTransport.IsConnecting))
                {
                    Application.runInBackground = true;
                }

                // Always tick SteamTransport so incoming friend invites work even if idle
                if (Session.Transport != SteamTransport && SteamTransport != null)
                {
                    SteamTransport.Tick();
                }

                Session.Tick();
                WorldSync.Tick(CrawlOnlinePlugin.SnapshotRateHz.Value);

                if (Input.GetKeyDown(CrawlOnlinePlugin.ToggleUiKey.Value))
                {
                    UI.ToggleWindow();
                }

                // Keep cursor lock override synced on UI visibility transitions (optional on Windows Crawl build)
                bool uiVisible = UI != null && UI.IsWindowVisible;
                if (uiVisible != _lastUiVisible)
                {
                    _lastUiVisible = uiVisible;
                    if (MiSetCursorLockOverride != null && Singleton<SystemInput>.HasInstance())
                    {
                        MiSetCursorLockOverride.Invoke(Singleton<SystemInput>.Get, new object[] { !uiVisible });
                    }
                    if (uiVisible)
                    {
                        Cursor.lockState = CursorLockMode.None;
                        Cursor.visible = false;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_updateErrorLogged)
                {
                    _updateErrorLogged = true;
                    CrawlOnlinePlugin.Log.LogError("[OnlineManager] Update error: " + ex);
                }
            }
        }

        private void LateUpdate()
        {
            if (UI != null && UI.IsWindowVisible)
            {
                if (Cursor.lockState != CursorLockMode.None)
                {
                    Cursor.lockState = CursorLockMode.None;
                }
                if (Cursor.visible)
                {
                    Cursor.visible = false;
                }
            }
        }

        private void ProcessCliLaunchArgs()
        {
            try
            {
                string[] args = System.Environment.GetCommandLineArgs();
                string customName = null;
                bool localHost = false;
                string localJoin = null;
                int port = CrawlOnlinePlugin.DefaultLocalPort.Value;

                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--name" && i + 1 < args.Length)
                    {
                        customName = args[++i];
                    }
                    else if (args[i] == "--local-host")
                    {
                        localHost = true;
                    }
                    else if (args[i] == "--local-join" && i + 1 < args.Length)
                    {
                        localJoin = args[++i];
                    }
                    else if (args[i] == "--port" && i + 1 < args.Length)
                    {
                        int parsed;
                        if (int.TryParse(args[++i], out parsed) && parsed > 0 && parsed < 65536) port = parsed;
                    }
                }

                if (!string.IsNullOrEmpty(customName))
                {
                    UI.LocalPlayerName = customName;
                }

                if (localHost)
                {
                    CrawlOnlinePlugin.Log.LogInfo("[CLI] Auto-hosting local UDP lobby on port " + port);
                    HostLocalUdp(port, UI.LocalPlayerName);
                    UI.IsWindowVisible = true;
                }
                else if (!string.IsNullOrEmpty(localJoin))
                {
                    string ip = localJoin;
                    int joinPort = port;
                    int colon = localJoin.LastIndexOf(':');
                    if (colon > 0)
                    {
                        ip = localJoin.Substring(0, colon);
                        int parsed;
                        if (int.TryParse(localJoin.Substring(colon + 1), out parsed)) joinPort = parsed;
                    }
                    CrawlOnlinePlugin.Log.LogInfo("[CLI] Auto-joining local UDP lobby " + ip + ":" + joinPort);
                    JoinLocalUdp(ip, joinPort, UI.LocalPlayerName);
                    UI.IsWindowVisible = true;
                }
            }
            catch (Exception ex)
            {
                CrawlOnlinePlugin.Log.LogWarning("[CLI] Error parsing launch args: " + ex.Message);
            }
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                if (Session != null) Session.LeaveSession();
                Instance = null;
            }
        }

        private void OnApplicationQuit()
        {
            if (Session != null) Session.LeaveSession();
        }
    }
}
