using System;
using System.Collections.Generic;
using CrawlOnline.Net;
using CrawlOnline.Sync;
using UnityEngine;

namespace CrawlOnline.UI
{
    /// <summary>
    /// Unity IMGUI lobby, Steam Friends invite list, local UDP test controls, and compact in-game HUD.
    /// Zero external asset bundles required; works identically on Linux and Windows.
    /// </summary>
    public sealed class OnlineUI : MonoBehaviour
    {
        private OnlineManager _manager;
        private bool _windowVisible = true;
        private Rect _windowRect = new Rect(24, 24, 460, 620);
        private Vector2 _mainScroll = Vector2.zero;
        private bool _showLocalSection;
        private bool _showFriendsList = true;
        private string _joinLobbyIdText = string.Empty;
        private string _localIpText = "127.0.0.1";
        private string _localPortText = "27055";
        private string _localPlayerName = "Player";
        private Vector2 _friendsScroll = Vector2.zero;
        private List<FriendInfo> _cachedFriends = new List<FriendInfo>();
        private float _lastFriendRefreshTime = -10f;
        private string _inviteFeedback = string.Empty;
        private float _inviteFeedbackUntil;
        private bool _pointerOverUi;
        private bool _stylesReady;
        private bool _guiErrorLogged;

        private GUIStyle _headerStyle;
        private GUIStyle _boxStyle;
        private GUIStyle _badgeStyle;
        private GUIStyle _statusStyle;
        private GUIStyle _warnStyle;
        private Texture2D _darkTex;
        private Texture2D _cursorTex;

        public bool IsWindowVisible
        {
            get { return _windowVisible; }
            set { _windowVisible = value; }
        }

        public string LocalPlayerName
        {
            get { return _localPlayerName; }
            set { _localPlayerName = value ?? "Player"; }
        }

        public bool ShouldBlockGameInput
        {
            get { return _windowVisible && (_pointerOverUi || GUIUtility.keyboardControl != 0); }
        }

        public void Initialize(OnlineManager manager)
        {
            _manager = manager;
            _windowVisible = CrawlOnlinePlugin.AutoOpenLobbyOnMainMenu.Value;
            _localPortText = CrawlOnlinePlugin.DefaultLocalPort.Value.ToString();
            _localPlayerName = "Player_" + new System.Random().Next(10, 99);
        }

        public void ToggleWindow()
        {
            _windowVisible = !_windowVisible;
        }

        private void EnsureStyles()
        {
            if (_stylesReady) return;
            _stylesReady = true;

            _darkTex = new Texture2D(1, 1);
            _darkTex.SetPixel(0, 0, new Color(0.08f, 0.08f, 0.11f, 0.94f));
            _darkTex.Apply();

            _cursorTex = BuildArrowCursorTexture();

            _headerStyle = new GUIStyle(GUI.skin.label);
            _headerStyle.fontStyle = FontStyle.Bold;
            _headerStyle.fontSize = 14;
            _headerStyle.normal.textColor = new Color(0.95f, 0.80f, 0.40f);

            _boxStyle = new GUIStyle(GUI.skin.box);
            _boxStyle.normal.background = _darkTex;
            _boxStyle.padding = new RectOffset(8, 8, 8, 8);

            _badgeStyle = new GUIStyle(GUI.skin.label);
            _badgeStyle.fontStyle = FontStyle.Bold;
            _badgeStyle.fontSize = 11;
            _badgeStyle.normal.textColor = new Color(0.55f, 0.92f, 0.65f);

            _statusStyle = new GUIStyle(GUI.skin.label);
            _statusStyle.wordWrap = true;
            _statusStyle.fontSize = 11;
            _statusStyle.normal.textColor = new Color(0.85f, 0.85f, 0.92f);

            _warnStyle = new GUIStyle(_statusStyle);
            _warnStyle.fontStyle = FontStyle.Bold;
            _warnStyle.normal.textColor = new Color(1f, 0.65f, 0.35f);
        }

        private void OnGUI()
        {
            if (_manager == null) return;
            try
            {
                EnsureStyles();

                // Always show compact HUD when in an online game
                if (_manager.Session.IsInGameOrLoading)
                {
                    DrawInGameHud();
                }

                if (!_windowVisible)
                {
                    _pointerOverUi = false;
                    return;
                }

                // Clamp window inside screen bounds
                _windowRect.width = Mathf.Min(460f, Mathf.Max(340f, Screen.width - 32f));
                _windowRect.height = Mathf.Min(620f, Mathf.Max(360f, Screen.height - 32f));
                _windowRect.x = Mathf.Clamp(_windowRect.x, 0, Mathf.Max(0, Screen.width - _windowRect.width));
                _windowRect.y = Mathf.Clamp(_windowRect.y, 0, Mathf.Max(0, Screen.height - _windowRect.height));

                _windowRect = GUI.Window(293780, _windowRect, DrawWindowContents, "Crawl Online v" + NetConstants.MOD_VERSION + "  [" + CrawlOnlinePlugin.ToggleUiKey.Value + " to hide]");

                Vector2 mousePos = Event.current.mousePosition;
                _pointerOverUi = _windowRect.Contains(mousePos);

                // Draw crisp software cursor outside the window (window-internal cursor is drawn at end of DrawWindowContents)
                if (Event.current.type == EventType.Repaint && _cursorTex != null && !_pointerOverUi)
                {
                    GUI.DrawTexture(new Rect(mousePos.x, mousePos.y, 18f, 18f), _cursorTex);
                }
            }
            catch (Exception ex)
            {
                if (!_guiErrorLogged)
                {
                    _guiErrorLogged = true;
                    CrawlOnlinePlugin.Log.LogError("[OnlineUI] OnGUI error: " + ex);
                }
            }
        }

        private void DrawInGameHud()
        {
            SessionManager s = _manager.Session;
            Rect hud = new Rect(Screen.width - 266, 10, 256, 62);
            GUI.Box(hud, GUIContent.none, _boxStyle);
            GUILayout.BeginArea(new Rect(hud.x + 8, hud.y + 6, hud.width - 16, hud.height - 12));
            string role = s.IsHost ? "HOST" : "CLIENT";
            int ping = s.GetAveragePingMs();
            GUILayout.Label("ONLINE " + role + " v" + NetConstants.MOD_VERSION + "  |  " + s.GetOccupiedCount() + "P  |  " + ping + "ms", _badgeStyle);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Map: " + _manager.WorldSync.MapCheckStatus, _statusStyle);
            if (GUILayout.Button(_windowVisible ? "Hide" : "Menu", GUILayout.Width(52), GUILayout.Height(18)))
            {
                ToggleWindow();
            }
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void DrawWindowContents(int id)
        {
            SessionManager s = _manager.Session;
            INetworkTransport t = s.Transport;

            GUILayout.BeginVertical();

            // Steam status header
            bool steamReady = _manager.SteamTransport != null && _manager.SteamTransport.IsAvailable;
            GUILayout.BeginHorizontal(_boxStyle);
            if (steamReady)
            {
                GUILayout.Label("Steam Online: " + _manager.SteamTransport.LocalDisplayName, _badgeStyle);
            }
            else
            {
                GUILayout.Label("Steam Offline (Use Steam or Local UDP)", _warnStyle);
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label(CrawlOnlinePlugin.BuildTag ?? ("v" + NetConstants.MOD_VERSION), _headerStyle);
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(s.StatusMessage))
            {
                string low = s.StatusMessage.ToLowerInvariant();
                bool isWarn = low.Contains("mismatch") || low.Contains("outdated") || low.Contains("rejected") || low.Contains("failed");
                GUILayout.Label(s.StatusMessage, isWarn ? _warnStyle : _statusStyle);
            }
            if (!string.IsNullOrEmpty(_inviteFeedback) && Time.realtimeSinceStartup < _inviteFeedbackUntil)
            {
                GUILayout.Label(_inviteFeedback, _badgeStyle);
            }

            GUILayout.Space(6);

            _mainScroll = GUILayout.BeginScrollView(_mainScroll, GUILayout.ExpandHeight(true));
            if (!s.IsInLobbyOrGame)
            {
                DrawOfflinePanel(steamReady);
            }
            else
            {
                DrawLobbyPanel(s, t);
            }
            GUILayout.EndScrollView();

            bool pred = CrawlOnlinePlugin.ClientLocalPrediction.Value;
            bool nextPred = GUILayout.Toggle(pred, "Low-latency input prediction (non-host)");
            if (nextPred != pred)
            {
                CrawlOnlinePlugin.ClientLocalPrediction.Value = nextPred;
                _manager.Session.LocalPredictionEnabled = nextPred;
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label((CrawlOnlinePlugin.BuildTag ?? ("v" + NetConstants.MOD_VERSION)) + "  |  Press " + CrawlOnlinePlugin.ToggleUiKey.Value + " to toggle", _statusStyle);
            if (GUILayout.Button("Close", GUILayout.Width(60)))
            {
                _windowVisible = false;
            }
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0, 0, 10000, 24));

            // Draw crisp software arrow cursor on top of all window controls so Windows fullscreen always shows a pointer
            if (Event.current.type == EventType.Repaint && _cursorTex != null)
            {
                Vector2 localMouse = Event.current.mousePosition;
                GUI.DrawTexture(new Rect(localMouse.x, localMouse.y, 18f, 18f), _cursorTex);
            }
        }

        private static Texture2D BuildArrowCursorTexture()
        {
            // 16x16 pixel-art arrow (black outline, bright white fill; top-left hotspot)
            string[] rows = new string[]
            {
                "X...............",
                "XX..............",
                "XWX.............",
                "XWWX............",
                "XWWWX...........",
                "XWWWWX..........",
                "XWWWWWX.........",
                "XWWWWWWX........",
                "XWWWWWWWX.......",
                "XWWWWWWWWX......",
                "XWWWWWXXXXX.....",
                "XWWXWWX.........",
                "XWX.XWWX........",
                "XX..XWWX........",
                "X....XWWX.......",
                ".....XXXX......."
            };
            Texture2D tex = new Texture2D(16, 16, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Point;
            Color clear = new Color(0f, 0f, 0f, 0f);
            Color black = new Color(0.05f, 0.05f, 0.05f, 1f);
            Color white = new Color(1f, 0.98f, 0.92f, 1f);
            for (int y = 0; y < 16; y++)
            {
                // Texture2D y=0 is bottom row
                string row = rows[15 - y];
                for (int x = 0; x < 16; x++)
                {
                    char c = row[x];
                    tex.SetPixel(x, y, c == 'W' ? white : (c == 'X' ? black : clear));
                }
            }
            tex.Apply();
            return tex;
        }

        private void DrawOfflinePanel(bool steamReady)
        {
            GUILayout.Label("Steam Lobbies", _headerStyle);
            GUI.enabled = steamReady;
            if (GUILayout.Button("Host Steam Lobby (Friends Only)", GUILayout.Height(30)))
            {
                _manager.HostSteamLobby(true);
            }
            if (GUILayout.Button("Host Steam Lobby (Public)", GUILayout.Height(26)))
            {
                _manager.HostSteamLobby(false);
            }
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Lobby ID:", GUILayout.Width(64));
            _joinLobbyIdText = GUILayout.TextField(_joinLobbyIdText);
            if (GUILayout.Button("Join", GUILayout.Width(60)))
            {
                ulong lobbyId;
                if (ulong.TryParse(_joinLobbyIdText.Trim(), out lobbyId) && lobbyId != 0)
                {
                    _manager.JoinSteamLobby(lobbyId);
                }
                else
                {
                    _manager.Session.SetStatus("Enter a valid numeric Steam Lobby ID.");
                }
            }
            GUILayout.EndHorizontal();
            GUI.enabled = true;

            GUILayout.Space(10);
            if (GUILayout.Button(_showLocalSection ? "▼ Local / LAN Test Mode (UDP)" : "▶ Local / LAN Test Mode (UDP)"))
            {
                _showLocalSection = !_showLocalSection;
            }

            if (_showLocalSection)
            {
                GUILayout.BeginVertical(_boxStyle);
                GUILayout.BeginHorizontal();
                GUILayout.Label("Name:", GUILayout.Width(50));
                _localPlayerName = GUILayout.TextField(_localPlayerName);
                GUILayout.EndHorizontal();

                GUILayout.BeginHorizontal();
                GUILayout.Label("IP:", GUILayout.Width(50));
                _localIpText = GUILayout.TextField(_localIpText, GUILayout.Width(140));
                GUILayout.Label("Port:", GUILayout.Width(36));
                _localPortText = GUILayout.TextField(_localPortText, GUILayout.Width(68));
                GUILayout.EndHorizontal();

                int port = NetConstants.DEFAULT_LOCAL_PORT;
                int.TryParse(_localPortText, out port);

                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Host Local"))
                {
                    _manager.HostLocalUdp(port, _localPlayerName);
                }
                if (GUILayout.Button("Join Local"))
                {
                    _manager.JoinLocalUdp(_localIpText.Trim(), port, _localPlayerName);
                }
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
            }
        }

        private void DrawLobbyPanel(SessionManager s, INetworkTransport t)
        {
            string mode = t != null ? t.TransportName : "Offline";
            GUILayout.Label(mode + " Lobby — " + (s.IsHost ? "HOST" : "CLIENT"), _headerStyle);

            // Lobby ID / LAN IP & copy button
            if (t != null && t.LobbyId != 0)
            {
                GUILayout.BeginHorizontal();
                if (t is UdpLocalTransport)
                {
                    string lanAddr = UdpLocalTransport.GetLocalLanAddress() + ":" + t.LobbyId;
                    GUILayout.Label("LAN Address: " + lanAddr, _statusStyle);
                    if (GUILayout.Button("Copy IP", GUILayout.Width(72)))
                    {
                        GUIUtility.systemCopyBuffer = UdpLocalTransport.GetLocalLanAddress();
                        ShowFeedback("Copied LAN IP to clipboard.");
                    }
                }
                else
                {
                    GUILayout.Label("ID: " + t.LobbyId, _statusStyle);
                    if (GUILayout.Button("Copy ID", GUILayout.Width(72)))
                    {
                        GUIUtility.systemCopyBuffer = t.LobbyId.ToString();
                        ShowFeedback("Copied Lobby ID to clipboard.");
                    }
                }
                GUILayout.EndHorizontal();
            }

            // Steam Friend invite controls
            if (t != null && t.SupportsSteamFriends)
            {
                GUILayout.Space(4);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Invite Steam Friends (Overlay)", GUILayout.Height(26)))
                {
                    t.OpenInviteOverlay();
                }
                if (GUILayout.Button(_showFriendsList ? "Hide List" : "Friends List", GUILayout.Width(86), GUILayout.Height(26)))
                {
                    _showFriendsList = !_showFriendsList;
                }
                GUILayout.EndHorizontal();

                if (_showFriendsList)
                {
                    if (Time.realtimeSinceStartup - _lastFriendRefreshTime > 3f)
                    {
                        _lastFriendRefreshTime = Time.realtimeSinceStartup;
                        _cachedFriends = t.GetOnlineFriends();
                    }
                    GUILayout.BeginVertical(_boxStyle);
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("Online Steam Friends (" + _cachedFriends.Count + ")", _badgeStyle);
                    if (GUILayout.Button("Refresh", GUILayout.Width(64), GUILayout.Height(18)))
                    {
                        _lastFriendRefreshTime = Time.realtimeSinceStartup;
                        _cachedFriends = t.GetOnlineFriends();
                    }
                    GUILayout.EndHorizontal();

                    _friendsScroll = GUILayout.BeginScrollView(_friendsScroll, GUILayout.Height(100));
                    if (_cachedFriends.Count == 0)
                    {
                        GUILayout.Label("No online Steam friends found.", _statusStyle);
                    }
                    else
                    {
                        for (int i = 0; i < _cachedFriends.Count; i++)
                        {
                            FriendInfo f = _cachedFriends[i];
                            GUILayout.BeginHorizontal();
                            string label = f.IsPlayingCrawl ? (f.Name + " [Crawl]") : f.Name;
                            GUILayout.Label(label, _statusStyle);
                            if (GUILayout.Button("Invite", GUILayout.Width(58), GUILayout.Height(20)))
                            {
                                bool ok = t.InviteFriend(f.SteamId);
                                ShowFeedback(ok ? ("Invited " + f.Name) : ("Failed inviting " + f.Name));
                            }
                            GUILayout.EndHorizontal();
                        }
                    }
                    GUILayout.EndScrollView();
                    GUILayout.EndVertical();
                }
            }

            GUILayout.Space(6);
            GUILayout.Label("Players (Slots 1–4)", _headerStyle);
            GUILayout.BeginVertical(_boxStyle);
            for (int i = 0; i < NetConstants.MAX_PLAYERS; i++)
            {
                RosterSlotData slot = s.GetSlot(i);
                GUILayout.BeginHorizontal();
                string slotLabel = "P" + (i + 1) + ": ";
                if (!slot.Occupied)
                {
                    slotLabel += "<empty>";
                }
                else
                {
                    slotLabel += slot.DisplayName;
                    if (slot.IsHost) slotLabel += " [HOST]";
                    else if (slot.IsBot) slotLabel += " [BOT]";
                    else slotLabel += " [" + slot.PingMs + "ms]";
                }
                GUILayout.Label(slotLabel, _statusStyle);

                if (slot.Occupied)
                {
                    GUILayout.Label(slot.IsReady ? "READY" : "...", _badgeStyle, GUILayout.Width(48));
                }

                if (s.IsHost && i > 0 && (!slot.Occupied || slot.IsBot))
                {
                    if (GUILayout.Button(slot.IsBot ? "Remove" : "+Bot", GUILayout.Width(62), GUILayout.Height(20)))
                    {
                        s.ToggleBotSlot(i);
                    }
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndVertical();

            GUILayout.Space(4);
            GUILayout.BeginVertical(_boxStyle);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Bot Difficulty:", _badgeStyle, GUILayout.Width(96));
            if (s.IsHost)
            {
                if (GUILayout.Button("<", GUILayout.Width(28), GUILayout.Height(20)))
                {
                    s.SetBotDifficulty(BotDifficultyTuning.Step(s.BotDifficulty, -1));
                }
                GUILayout.Label(BotDifficultyTuning.GetDisplayName(s.BotDifficulty), _statusStyle);
                if (GUILayout.Button(">", GUILayout.Width(28), GUILayout.Height(20)))
                {
                    s.SetBotDifficulty(BotDifficultyTuning.Step(s.BotDifficulty, 1));
                }
            }
            else
            {
                GUILayout.Label(BotDifficultyTuning.GetDisplayName(s.BotDifficulty) + " (Host)", _statusStyle);
            }
            GUILayout.EndHorizontal();
            GUILayout.Label(BotDifficultyTuning.GetSummary(s.BotDifficulty) + " — also applies to disconnect bots", _statusStyle);
            GUILayout.EndVertical();

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (!s.IsInGameOrLoading)
            {
                if (!s.IsHost)
                {
                    RosterSlotData mine = s.GetSlot(s.LocalSlot);
                    if (GUILayout.Button(mine.IsReady ? "Unready" : "Ready Up", GUILayout.Height(28)))
                    {
                        s.ToggleLocalReady();
                    }
                }
                else
                {
                    GUI.enabled = s.CanStartMatch();
                    if (GUILayout.Button("Start Match", GUILayout.Height(28)))
                    {
                        s.StartMatchFromLobby();
                        _windowVisible = false;
                    }
                    GUI.enabled = true;
                }
            }
            if (s.IsInGameOrLoading && s.IsHost)
            {
                if (GUILayout.Button("Return to Lobby", GUILayout.Height(28)))
                {
                    s.ReturnToLobby();
                }
            }
            if (GUILayout.Button("Leave Lobby", GUILayout.Width(100), GUILayout.Height(28)))
            {
                s.LeaveSession();
            }
            GUILayout.EndHorizontal();
        }

        private void ShowFeedback(string msg)
        {
            _inviteFeedback = msg;
            _inviteFeedbackUntil = Time.realtimeSinceStartup + 4f;
        }
    }
}
