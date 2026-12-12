using DotAgeCoop.Lobby;
using DotAgeCoop.Net;
using UnityEngine;
using UnityEngine.EventSystems;

namespace DotAgeCoop.UI
{
    public sealed class LobbyOverlay
    {
        private readonly SteamLobbyService _steam;
        private readonly LocalLobbyService _local;
        private readonly CoopSession _session;
        private string _joinCode = string.Empty;
        private string _chatDraft = string.Empty;
        private Vector2 _chatScroll;
        private Rect _window = new Rect(40, 40, 460, 580);
        private bool _wasActive;

        private GUIStyle _windowStyle;
        private GUIStyle _labelStyle;
        private Texture2D _windowBg;
        private Texture2D _cursorTex;
        private bool _cursorWasVisible = true;
        private bool _hidingGameCursor;

        private const int LobbyWindowId = 0xDA6E;

        public static bool BlocksGameInput { get; private set; }

        public bool Visible { get; set; }

        public LobbyOverlay(SteamLobbyService steam, LocalLobbyService local, CoopSession session)
        {
            _steam = steam;
            _local = local;
            _session = session;
            Visible = false;
        }

        public void UpdateInputBlock()
        {
            if (_wasActive != _session.Active)
            {
                _wasActive = _session.Active;
                _inviting = _tools = _confirmLeave = false;
                _filter = _chatDraft = string.Empty;
                _bodyScroll = _friendsScroll = Vector2.zero;
            }
            _steam.BrowseFriends = Visible && !_local.IsActive && (_steam.IsInLobby ? _inviting : _tab == 0);
            if (!Visible)
            {
                _confirmLeave = false;
                SetBlocking(false);
                return;
            }

            Vector2 screenMouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            SetBlocking(_window.Contains(screenMouse));
        }

        public void Draw()
        {
            if (!Visible)
            {
                RestoreGameCursor();
                SetBlocking(false);
                return;
            }

            EnsureStyles();
            _window.width = Mathf.Min(Screen.width - 8, 460);
            _window.height = Mathf.Min(Screen.height - 8, 580);
            _window.x = Mathf.Clamp(_window.x, 0, Screen.width - _window.width);
            _window.y = Mathf.Clamp(_window.y, 0, Screen.height - _window.height);

            Vector2 screenMouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            bool overLobby = _window.Contains(screenMouse);
            SetBlocking(overLobby);

            if (overLobby)
                HideGameCursor();
            else
                RestoreGameCursor();

            int prevDepth = GUI.depth;
            GUI.depth = -1000;

            Color prevBg = GUI.backgroundColor;
            Color prevContent = GUI.contentColor;
            GUI.backgroundColor = Color.white;
            GUI.contentColor = Color.white;

            _window = GUI.ModalWindow(LobbyWindowId, _window, DrawWindow, "DotAgeCoop Lobby (F8 to hide)", _windowStyle);
            GUI.BringWindowToFront(LobbyWindowId);

            GUI.backgroundColor = prevBg;
            GUI.contentColor = prevContent;
            GUI.depth = prevDepth;
        }

        private static void SetBlocking(bool block)
        {
            BlocksGameInput = block;
            if (!block)
                EnsureEventSystemEnabled();
        }

        private static void EnsureEventSystemEnabled()
        {
            try
            {
                EventSystem es = EventSystem.current;
                if (es != null && !es.enabled)
                    es.enabled = true;
            }
            catch
            {
            }
        }

        private static readonly string[] Tabs = { "Steam friends", "Lobby code", "Local" };
        private int _tab;
        private bool _inviting, _tools, _confirmLeave;
        private string _filter = string.Empty;
        private Vector2 _bodyScroll, _friendsScroll;
        private GUIStyle _heading, _primary;

        private void DrawWindow(int id)
        {
            bool enabled = GUI.enabled;
            GUI.enabled = true;
            GUILayout.BeginHorizontal();
            GUILayout.Label(_session.Active ? (_session.IsHost ? "Your lobby" : "Joined lobby") : "Play together", _heading);
            if (GUILayout.Button("Close", GUILayout.Width(68), GUILayout.Height(26)))
            {
                Visible = false;
                ForceRestoreCursor();
            }
            GUILayout.EndHorizontal();
            _bodyScroll = GUILayout.BeginScrollView(_bodyScroll, false, false);
            if (_session.Active) DrawSession();
            else DrawStart();
            GUILayout.EndScrollView();
            GUI.enabled = enabled;
            GUI.DragWindow(new Rect(0, 0, 10000, 24));

            if (_cursorTex != null)
            {
                Vector2 localMouse = Event.current.mousePosition;
                Color prev = GUI.color;
                GUI.color = Color.white;
                GUI.DrawTexture(new Rect(localMouse.x, localMouse.y, 22f, 22f), _cursorTex);
                GUI.color = prev;
            }
        }

        private void DrawStart()
        {
            GUI.enabled = !_steam.Busy;
            _tab = GUILayout.Toolbar(_tab, Tabs, GUILayout.Height(32));
            GUILayout.Space(8);
            if (_tab == 2)
            {
                GUILayout.Label("Test with two copies on this computer. Host on one copy and join on the other.", _labelStyle);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Host Local", GUILayout.Height(32))) _local.StartHost();
                if (GUILayout.Button("Join Local", GUILayout.Height(32))) _local.JoinLocalhost();
                GUILayout.EndHorizontal();
                GUILayout.Label(_local.Status, _labelStyle);
                GUI.enabled = true;
                return;
            }
            GUILayout.Label(_steam.Status, _labelStyle);
            GUI.enabled = _steam.IsReady && !_steam.Busy;
            if (_tab == 0)
            {
                if (GUILayout.Button("Host a friends-only lobby", _primary, GUILayout.Height(40)))
                    _steam.CreateLobby();
                GUILayout.Label("Steam friends can join directly. You can also invite someone once the lobby is open.", _labelStyle);
                GUILayout.Space(10);
                DrawFriends(false);
            }
            else
            {
                GUILayout.Label("Join by code", _heading);
                GUILayout.BeginHorizontal();
                _joinCode = GUILayout.TextField(_joinCode, 24, GUILayout.Height(28));
                if (GUILayout.Button("Paste", GUILayout.Width(66), GUILayout.Height(28)))
                    _joinCode = (GUIUtility.systemCopyBuffer ?? string.Empty).Trim();
                GUILayout.EndHorizontal();
                if (GUILayout.Button("Join lobby", _primary, GUILayout.Height(36)))
                    _steam.JoinLobby(_joinCode);
                GUILayout.Space(14);
                GUILayout.Label("Hosting for someone outside your friends list?", _heading);
                GUILayout.Label("Code lobbies can appear in Steam matchmaking searches. Share the code with the players you want to join.", _labelStyle);
                if (GUILayout.Button("Host a code lobby", GUILayout.Height(32)))
                    _steam.CreateLobby(4, byCode: true);
            }
            GUI.enabled = true;
            GUILayout.Space(10);
            GUILayout.Label("Use the same mod version and Steam App ID on both devices. Configured ID " + _steam.AppId, _labelStyle);
        }

        private void DrawFriends(bool invite)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(invite ? "Online friends" : "Friends in co-op", _heading);
            if (GUILayout.Button("Refresh", GUILayout.Width(86), GUILayout.Height(26)))
                _steam.RefreshFriends();
            GUILayout.EndHorizontal();
            if (_steam.FriendsError != null)
            {
                GUILayout.Label(_steam.FriendsError, _labelStyle);
                return;
            }
            if (_steam.Friends.Count == 0)
            {
                GUILayout.Label(invite ? "No other friends online." :
                    "No joinable lobbies yet. Ask a friend to host or send you a Steam invite. This list updates automatically.", _labelStyle);
                return;
            }
            if (invite)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Search", _labelStyle, GUILayout.Width(54));
                _filter = GUILayout.TextField(_filter, 64, GUILayout.Height(24));
                GUILayout.EndHorizontal();
            }
            _friendsScroll = GUILayout.BeginScrollView(_friendsScroll, GUILayout.Height(invite ? 114 : 180));
            int count = 0;
            foreach (var friend in _steam.Friends)
            {
                if (invite && friend.Name.IndexOf(_filter, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                count++;
                GUILayout.BeginHorizontal();
                GUILayout.Label(friend.Name, _labelStyle, GUILayout.ExpandWidth(true));
                if (GUILayout.Button(invite ? "Invite" : "Join", GUILayout.Width(82), GUILayout.Height(30)))
                {
                    if (invite) _steam.InviteFriend(friend);
                    else _steam.JoinFriend(friend);
                }
                GUILayout.EndHorizontal();
            }
            if (count == 0) GUILayout.Label("No matching friends.", _labelStyle);
            GUILayout.EndScrollView();
        }

        private void DrawSession()
        {
            bool steam = _steam.IsInLobby;
            GUILayout.Label(steam ? _steam.Status : _local.Status, _labelStyle);
            GUILayout.Label("Players  ·  " + _session.MemberCount, _heading);
            if (steam)
            {
                var owner = _steam.GetLobbyOwner();
                for (int i = 0; i < _steam.GetMemberCount(); i++)
                {
                    var player = _steam.GetMember(i);
                    GUILayout.Label(_steam.PlayerName(player) + (player == owner ? "   (host)" : ""), _labelStyle);
                }
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(_inviting ? "Hide friends" : "Invite friends", _primary, GUILayout.Height(34)))
                {
                    _inviting = !_inviting;
                    _steam.RefreshFriends();
                }
                if (GUILayout.Button("Steam overlay", GUILayout.Height(34)))
                {
                    _inviting = true;
                    _steam.OpenInviteDialog();
                }
                GUILayout.EndHorizontal();
                if (_inviting) DrawFriends(true);
                GUILayout.BeginHorizontal();
                GUILayout.Label("Code   " + _steam.LobbyCode, _labelStyle);
                if (GUILayout.Button("Copy code", GUILayout.Width(100), GUILayout.Height(26)))
                    _steam.CopyLobbyCodeToClipboard();
                GUILayout.EndHorizontal();
            }
            GUILayout.Space(6);
            GUILayout.Label(_session.IsHost ? "When everyone is here, close this panel and start or load a game." :
                "The host starts or loads the shared game. You can close this panel.", _labelStyle);
            if (ModMain.Instance?.Bootstrap != null)
                GUILayout.Label(ModMain.Instance.Bootstrap.Status, _labelStyle);
            GUILayout.Label("Chat", _heading);
            _chatScroll = GUILayout.BeginScrollView(_chatScroll, GUILayout.Height(76));
            foreach (var message in _session.ChatLog) GUILayout.Label(message, _labelStyle);
            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            _chatDraft = GUILayout.TextField(_chatDraft, 512, GUILayout.Height(26));
            if (GUILayout.Button("Send", GUILayout.Width(70), GUILayout.Height(26)) && !string.IsNullOrWhiteSpace(_chatDraft))
            {
                _session.SendChat(_chatDraft.Trim());
                _chatDraft = string.Empty;
                _chatScroll.y = float.MaxValue;
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(10);
            GUILayout.BeginHorizontal();
            if (_session.IsHost && GUILayout.Button("Host tools", GUILayout.Height(28))) _tools = !_tools;
            if (GUILayout.Button(_confirmLeave ? "Stay" : "Leave lobby", GUILayout.Height(28)))
                _confirmLeave = !_confirmLeave;
            GUILayout.EndHorizontal();
            if (_confirmLeave && GUILayout.Button("Confirm leave", GUILayout.Height(30)))
            {
                if (steam) _steam.LeaveLobby();
                else _local.Leave();
                return;
            }
            if (_tools && _session.IsHost)
            {
                GUILayout.Label("Pause everyone and resend the full world.", _labelStyle);
                var sync = ModMain.Instance?.HardSync;
                GUI.enabled = sync != null && !sync.IsActive && Game.I != null && Game.I.GameIsStarted();
                if (GUILayout.Button("Hard Sync", GUILayout.Height(28))) sync.RequestHostHardSync();
                GUI.enabled = true;
            }
        }

        private void HideGameCursor()
        {
            if (_hidingGameCursor)
                return;

            _cursorWasVisible = Cursor.visible;
            Cursor.visible = false;
            _hidingGameCursor = true;
        }

        public void ForceRestoreCursor()
        {
            RestoreGameCursor();
            SetBlocking(false);
            EnsureEventSystemEnabled();
        }

        private void RestoreGameCursor()
        {
            if (!_hidingGameCursor)
                return;

            Cursor.visible = _cursorWasVisible;
            _hidingGameCursor = false;
        }

        private void EnsureStyles()
        {
            if (_windowStyle != null && _windowBg != null && _cursorTex != null)
                return;

            _windowBg = MakeSolid(8, 8, new Color(0.08f, 0.09f, 0.11f, 0.98f));
            _cursorTex = MakeCursorTexture();

            _windowStyle = new GUIStyle(GUI.skin.window);
            ApplyWindowBackground(_windowStyle, _windowBg);
            ApplyWindowTitleColor(_windowStyle, Color.white);
            _windowStyle.padding = new RectOffset(12, 12, 28, 12);
            _windowStyle.border = new RectOffset(8, 8, 8, 8);
            _windowStyle.alignment = TextAnchor.UpperCenter;
            _windowStyle.fontStyle = FontStyle.Bold;

            _labelStyle = new GUIStyle(GUI.skin.label);
            _labelStyle.normal.textColor = Color.white;
            _labelStyle.hover.textColor = Color.white;
            _labelStyle.active.textColor = Color.white;
            _labelStyle.focused.textColor = Color.white;
            _labelStyle.wordWrap = true;
            _labelStyle.richText = false;
            _labelStyle.fontSize = 14;
            _heading = new GUIStyle(_labelStyle) { fontSize = 16, fontStyle = FontStyle.Bold };
            ApplyWindowTitleColor(_heading, new Color(1f, 0.83f, 0.5f));
            _primary = new GUIStyle(GUI.skin.button) { fontSize = 15, fontStyle = FontStyle.Bold };
            ApplyWindowBackground(_primary, MakeSolid(16, 16, new Color(0.09f, 0.36f, 0.32f)));
            _primary.hover.background = MakeSolid(16, 16, new Color(0.12f, 0.46f, 0.4f));
            ApplyWindowTitleColor(_primary, Color.white);
        }

        private static void ApplyWindowBackground(GUIStyle style, Texture2D bg)
        {
            style.normal.background = bg;
            style.onNormal.background = bg;
            style.hover.background = bg;
            style.onHover.background = bg;
            style.active.background = bg;
            style.onActive.background = bg;
            style.focused.background = bg;
            style.onFocused.background = bg;
        }

        private static void ApplyWindowTitleColor(GUIStyle style, Color color)
        {
            style.normal.textColor = color;
            style.onNormal.textColor = color;
            style.hover.textColor = color;
            style.onHover.textColor = color;
            style.active.textColor = color;
            style.onActive.textColor = color;
            style.focused.textColor = color;
            style.onFocused.textColor = color;
        }

        private static Texture2D MakeSolid(int width, int height, Color color)
        {
            Color[] pixels = new Color[width * height];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = color;

            Texture2D tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            tex.SetPixels(pixels);
            tex.Apply();
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Point;
            tex.hideFlags = HideFlags.HideAndDontSave;
            return tex;
        }

        private static Texture2D MakeCursorTexture()
        {
            const int s = 22;
            Texture2D tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
            Color clear = new Color(0, 0, 0, 0);
            Color fill = new Color(1f, 1f, 1f, 1f);
            Color outline = new Color(0f, 0f, 0f, 1f);

            for (int y = 0; y < s; y++)
            for (int x = 0; x < s; x++)
                tex.SetPixel(x, y, clear);

            for (int y = 0; y < 18; y++)
            {
                int maxX = y < 12 ? y : (18 - y);
                if (maxX < 1) maxX = 1;
                for (int x = 0; x <= maxX; x++)
                {
                    bool edge = x == 0 || x == maxX || y == 0;
                    tex.SetPixel(x, s - 1 - y, edge ? outline : fill);
                }
            }

            for (int y = 12; y < 20; y++)
            {
                tex.SetPixel(1, s - 1 - y, outline);
                tex.SetPixel(2, s - 1 - y, fill);
                tex.SetPixel(3, s - 1 - y, outline);
            }

            tex.Apply();
            tex.filterMode = FilterMode.Point;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.hideFlags = HideFlags.HideAndDontSave;
            return tex;
        }
    }
}
