using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The screens before a match:
    ///   MAIN MENU    — the game's name, and Play, Collection and Heroes in a row
    ///                  along the bottom.
    ///   PLAY         — one big tile per way to play (see Modes).
    ///   PLAY ONLINE  — two columns: HOST A GAME, and JOIN A GAME (the games on
    ///                  your network, found automatically — see LanBrowser — or
    ///                  a room code / IP).
    /// The "Playing as" chip in the corner of the first and last renames you.
    /// The other menu screens are their own views: LocalLobbyView, CollectionView,
    /// HeroesView, and RoomView for the online room.
    ///
    /// Layout rule that keeps text from ever overlapping: the screens are cards
    /// built from UiKit flow rows — every label is as tall as its text needs
    /// (wrapping pushes what's below it down), and single-line names in fixed
    /// spots are shortened with "…" (UiKit.SetFitted).
    ///
    /// Pure view: renders and forwards clicks; GameController owns the servers
    /// and your name (SetPlayerName — every name field shows the same one).
    /// </summary>
    public class LobbyView
    {
        const string PrefJoin = "ucg.joinText";
        const int MaxListedGames = 5;
        const float GameNameW = 380f;   // a listed game's name, stopping short of its Join button

        // Layout (easily changeable)
        const int TitleSize = 130;
        const float TitleY = 75f, TitleLineH = 150f;          // the middle of the two lines, up from screen centre
        const float PlayW = 460f, PlayH = 110f;
        const float MenuButtonW = 340f, MenuButtonH = 94f, MenuButtonGap = 28f;
        const float MenuRowY = 135f;                          // the row's middle, up from the bottom edge
        const float MenuStatusY = 214f;                       // the message's bottom edge, likewise
        const float ModeW = 420f, ModeH = 300f, ModeGap = 32f;
        const float ChipW = 390f, ChipH = 54f;
        const float HostCardW = 440f, JoinCardW = 640f, CardGap = 24f;
        const float CardsTop = 330f;   // the cards' top edge, up from screen centre

        GameController _controller;
        GameObject _canvasRoot;
        GameObject _mainMenu, _play, _online;

        // The name chips (main menu and Play Online show the same name)
        readonly List<InputField> _nameFields = new List<InputField>();
        readonly List<Text> _nameInitials = new List<Text>();

        // Main menu
        Text _menuStatus;

        // Play Online
        Text _onlineBackLabel;
        Button _hostButton;
        Text _searching;
        readonly List<GameRow> _rows = new List<GameRow>();
        Text _noGames;
        Text _lanProblem;
        InputField _codeInput;
        Button _codeJoin;
        Text _onlineStatus;
        bool _connecting;
        IReadOnlyList<LanGame> _games = Array.Empty<LanGame>();

        class GameRow
        {
            public GameObject Root;
            public Image Avatar;
            public Text Initial, Name, Status;
            public Button Join;
        }

        // ------------------------------------------------------------------
        // Build (once)
        // ------------------------------------------------------------------

        public void Build(GameController controller)
        {
            _controller = controller;

            _canvasRoot = UiKit.NewCanvas("LobbyCanvas", 60);   // above any match screen left behind it
            EnsureEventSystem();

            UiKit.MenuBackground(_canvasRoot.transform);

            UiKit.Label(_canvasRoot.transform, "Build", $"Online version {NetProtocol.Version}", 12, UiKit.InkDim,
                        new Vector2(0f, 0f), new Vector2(24f, 16f), new Vector2(300f, 20f));

            BuildMainMenu();
            BuildPlay();
            BuildOnline();

            ShowMainMenu();
        }

        static void EnsureEventSystem()
        {
            if (UnityEngine.Object.FindAnyObjectByType<UnityEngine.EventSystems.EventSystem>() != null) return;
#if ENABLE_INPUT_SYSTEM
            new GameObject("EventSystem",
                typeof(UnityEngine.EventSystems.EventSystem),
                typeof(UnityEngine.InputSystem.UI.InputSystemUIInputModule));
#else
            new GameObject("EventSystem",
                typeof(UnityEngine.EventSystems.EventSystem),
                typeof(UnityEngine.EventSystems.StandaloneInputModule));
#endif
        }

        /// <summary>A whole screen: a full-size, initially hidden container.</summary>
        GameObject Screen(string name) => UiKit.Fill(_canvasRoot.transform, name).gameObject;

        static void SectionLabel(Transform card, string text)
        {
            UiKit.FlowLabel(card, "Section", text, 13, UiKit.InkDim, FontStyle.Bold);
        }

        /// <summary>"Playing as": an avatar and your name, which a click edits
        /// (it commits on Enter or click-away).</summary>
        void NameChip(Transform screen, Vector2 corner, Vector2 pos)
        {
            var chip = UiKit.Rect(screen, "PlayingAs", corner, pos, new Vector2(ChipW, ChipH));
            UiKit.Rounded(chip, UiKit.Panel, 14f, raycast: true);
            _nameInitials.Add(UiKit.Avatar(chip, "Avatar", new Vector2(0f, 0.5f), new Vector2(10f, 0f), 38f, UiKit.You, out _));
            UiKit.Label(chip, "Caption", "PLAYING AS", 11, UiKit.InkDim, new Vector2(0f, 1f), new Vector2(58f, -4f),
                        new Vector2(200f, 16f), TextAnchor.MiddleLeft, FontStyle.Bold);
            var field = UiKit.Input(chip, "Name", "Your name", new Vector2(0f, 0f), new Vector2(54f, 4f),
                                    new Vector2(ChipW - 54f - 8f, 28f), 18);
            field.characterLimit = RoomState.MaxNameLength;
            field.onEndEdit.AddListener(text => _controller.SetPlayerName(text));
            _nameFields.Add(field);
        }

        // ------------------------------------------------------------------
        // Main menu
        // ------------------------------------------------------------------

        void BuildMainMenu()
        {
            _mainMenu = Screen("MainMenu");
            var screen = _mainMenu.transform;

            TitleLine(screen, "UNNAMED", TitleY + TitleLineH * 0.5f);
            TitleLine(screen, "CARD GAME", TitleY - TitleLineH * 0.5f);
            NameChip(screen, new Vector2(0f, 1f), new Vector2(40f, -36f));

            // The row, centred as a whole although Play is wider than the others.
            float left = -(PlayW + 2f * (MenuButtonGap + MenuButtonW)) * 0.5f;
            MenuButton(screen, "PLAY", UiKit.Primary, ref left, PlayW, PlayH, 48, () => _controller.OnPlayClicked());
            MenuButton(screen, "COLLECTION", UiKit.Quiet, ref left, MenuButtonW, MenuButtonH, 32,
                       () => _controller.OnCollectionClicked());
            MenuButton(screen, "HEROES", UiKit.Quiet, ref left, MenuButtonW, MenuButtonH, 32,
                       () => _controller.OnHeroesClicked());

            UiKit.Button(screen, "Quit", "Quit", new Color(0.13f, 0.14f, 0.18f), new Vector2(1f, 0f), new Vector2(-24f, 16f),
                         new Vector2(110f, 40f), () => _controller.OnQuitClicked(), 16);

            // News such as a lost connection. It grows upwards, away from the buttons.
            _menuStatus = UiKit.FlowLabel(screen, "Status", "", 22, UiKit.Bad, FontStyle.Bold, TextAnchor.LowerCenter);
            var status = _menuStatus.rectTransform;
            status.anchorMin = status.anchorMax = status.pivot = new Vector2(0.5f, 0f);
            status.anchoredPosition = new Vector2(0f, MenuStatusY);
            status.sizeDelta = new Vector2(1100f, 30f);
            status.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _mainMenu.SetActive(false);
        }

        static void TitleLine(Transform screen, string text, float y) =>
            UiKit.Label(screen, "Title", text, TitleSize, UiKit.Ink, new Vector2(0.5f, 0.5f), new Vector2(0f, y),
                        new Vector2(1600f, TitleLineH), TextAnchor.MiddleCenter, FontStyle.Bold);

        /// <summary>One button of the bottom row; moves <paramref name="left"/> on to where the next one starts.</summary>
        static void MenuButton(Transform screen, string label, Color color, ref float left, float width, float height,
                               int fontSize, Action onClick)
        {
            var button = UiKit.Button(screen, label, label, color, new Vector2(0.5f, 0f), Vector2.zero,
                                      new Vector2(width, height), onClick, fontSize, 18f);
            var rect = (RectTransform)button.transform;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(left + width * 0.5f, MenuRowY);
            left += width + MenuButtonGap;
        }

        // ------------------------------------------------------------------
        // Play
        // ------------------------------------------------------------------

        /// <summary>Every way to play, left to right. A new one is one more line here.</summary>
        (string Title, string Body, Color Color, Action Open)[] Modes() => new (string, string, Color, Action)[]
        {
            ("Local Match", "Two players take turns on this computer.", UiKit.Go, () => _controller.OnLocalMatchClicked()),
            ("Play Online", "Play a friend who is on another computer.", UiKit.Primary, () => _controller.OnPlayOnlineClicked()),
        };

        void BuildPlay()
        {
            _play = Screen("Play");
            var screen = _play.transform;
            UiKit.ScreenTitle(screen, "PLAY", "How do you want to play?");
            UiKit.BackButton(screen, () => _controller.OnBackToMainMenuClicked());

            var modes = Modes();
            float step = ModeW + ModeGap;
            for (int i = 0; i < modes.Length; i++)
                BuildModeTile(screen, modes[i].Title, modes[i].Body, modes[i].Color, modes[i].Open,
                              (i - (modes.Length - 1) * 0.5f) * step);
            _play.SetActive(false);
        }

        static void BuildModeTile(Transform screen, string title, string body, Color color, Action open, float x)
        {
            var tile = UiKit.Button(screen, title, "", color, new Vector2(0.5f, 0.5f), new Vector2(x, 0f),
                                    new Vector2(ModeW, ModeH), open, radius: 22f);
            // A centred column, so a longer sentence takes the room it needs.
            var column = UiKit.Fill(tile.transform, "Text", 32f);
            var layout = column.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 16f;
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            UiKit.FlowLabel(column, "Title", title, 42, UiKit.Ink, FontStyle.Bold, TextAnchor.MiddleCenter);
            UiKit.FlowLabel(column, "Body", body, 20, UiKit.Ink, FontStyle.Normal, TextAnchor.MiddleCenter);
        }

        // ------------------------------------------------------------------
        // Play Online
        // ------------------------------------------------------------------

        void BuildOnline()
        {
            _online = Screen("PlayOnline");
            var screen = _online.transform;

            UiKit.ScreenTitle(screen, "PLAY ONLINE", "Host a room, or join a friend's.");
            _onlineBackLabel = UiKit.LabelOf(UiKit.BackButton(screen, () => _controller.OnOnlineBackClicked()));

            NameChip(screen, new Vector2(1f, 1f), new Vector2(-40f, -36f));

            float total = HostCardW + CardGap + JoinCardW;
            BuildHostCard(screen, -total * 0.5f + HostCardW * 0.5f);
            BuildJoinCard(screen, total * 0.5f - JoinCardW * 0.5f);
            _online.SetActive(false);
        }

        void BuildHostCard(Transform screen, float centerX)
        {
            var card = UiKit.Card(screen, "Host", new Vector2(0.5f, 0.5f), new Vector2(centerX, CardsTop), HostCardW, 28, 10f);
            card.pivot = new Vector2(0.5f, 1f);

            SectionLabel(card, "HOST A GAME");
            UiKit.FlowLabel(card, "Headline", "Open a room", 26, UiKit.Ink, FontStyle.Bold);
            UiKit.FlowLabel(card, "Body",
                "Friends on your network see your room automatically. Anyone else joins with the code it shows, wherever they are.",
                16, UiKit.InkDim);
            UiKit.FlowLabel(card, "Body2", "The room stays open between matches, so rematches are one click.", 16, UiKit.InkDim);
            UiKit.FlowGap(card, 8f);
            _hostButton = UiKit.FlowButton(card, "HostButton", "Host a Game", UiKit.Primary, 60f, () => _controller.OnHostClicked(), 22);
        }

        void BuildJoinCard(Transform screen, float centerX)
        {
            var card = UiKit.Card(screen, "Join", new Vector2(0.5f, 0.5f), new Vector2(centerX, CardsTop), JoinCardW, 28, 10f);
            card.pivot = new Vector2(0.5f, 1f);

            // Section header with a live "searching" note on the right.
            var header = UiKit.FlowRow(card, "Header", 20f);
            UiKit.Label(header, "Section", "GAMES ON YOUR NETWORK", 13, UiKit.InkDim, new Vector2(0f, 0.5f), Vector2.zero,
                        new Vector2(360f, 20f), TextAnchor.MiddleLeft, FontStyle.Bold);
            _searching = UiKit.Label(header, "Searching", "Searching", 13, UiKit.InkDim, new Vector2(1f, 0.5f), Vector2.zero,
                                     new Vector2(200f, 20f), TextAnchor.MiddleRight);

            for (int i = 0; i < MaxListedGames; i++) _rows.Add(BuildGameRow(card, i));
            _noGames = UiKit.FlowLabel(card, "NoGames",
                "No games found yet. When a friend on your network presses Host a Game, it shows up here.",
                15, UiKit.InkDim, FontStyle.Italic, TextAnchor.UpperCenter);
            _lanProblem = UiKit.FlowLabel(card, "LanProblem", "", 13, UiKit.Warn);

            UiKit.FlowGap(card, 10f);
            SectionLabel(card, "JOIN WITH A CODE");
            var codeRow = UiKit.FlowRow(card, "CodeRow", 52f);
            _codeInput = UiKit.Input(codeRow, "Code", "Paste the room code", new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, 20);
            UiKit.Stretch((RectTransform)_codeInput.transform, 0f, 132f);
            _codeInput.text = PlayerPrefs.GetString(PrefJoin, "");
            _codeInput.onEndEdit.AddListener(_ => { if (UiKit.EnterPressed()) JoinWithCode(); });
            _codeJoin = UiKit.Button(codeRow, "Join", "Join", UiKit.Primary, new Vector2(1f, 0.5f), Vector2.zero,
                                     new Vector2(120f, 52f), JoinWithCode, 20);
            UiKit.FlowLabel(card, "CodeHint", "Your friend's room shows the code. An address like 192.168.1.12:7777 works too.",
                            13, UiKit.InkDim);
            _onlineStatus = UiKit.FlowLabel(card, "Status", "", 16, UiKit.Bad);
        }

        GameRow BuildGameRow(Transform card, int index)
        {
            var row = new GameRow();
            var rect = UiKit.FlowRow(card, $"Game{index}", 62f);
            UiKit.Rounded(rect, new Color(1f, 1f, 1f, 0.05f), 14f);
            row.Root = rect.gameObject;

            row.Initial = UiKit.Avatar(rect, "Avatar", new Vector2(0f, 0.5f), new Vector2(14f, 0f), 38f, UiKit.Them, out row.Avatar);
            row.Name = UiKit.Label(rect, "Name", "", 19, UiKit.Ink, new Vector2(0f, 0.5f), new Vector2(64f, 10f),
                                   new Vector2(GameNameW, 26f), TextAnchor.MiddleLeft, FontStyle.Bold);
            row.Status = UiKit.Label(rect, "Status", "", 14, UiKit.InkDim, new Vector2(0f, 0.5f), new Vector2(64f, -13f),
                                     new Vector2(420f, 22f), TextAnchor.MiddleLeft);
            int slot = index;
            row.Join = UiKit.Button(rect, "Join", "Join", UiKit.Go, new Vector2(1f, 0.5f), new Vector2(-12f, 0f),
                                    new Vector2(112f, 40f), () =>
                                    {
                                        if (slot < _games.Count) _controller.OnJoinLanClicked(_games[slot]);
                                    }, 17, 10f);
            row.Root.SetActive(false);
            return row;
        }

        void JoinWithCode()
        {
            if (_connecting) return;
            string text = _codeInput.text.Trim();
            PlayerPrefs.SetString(PrefJoin, text);
            PlayerPrefs.Save();
            _controller.OnJoinCodeClicked(text);
        }

        void RefreshGameRows()
        {
            _noGames.gameObject.SetActive(_games.Count == 0);
            for (int i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                bool shown = i < _games.Count;
                row.Root.SetActive(shown);
                if (!shown) continue;

                var game = _games[i];
                row.Initial.text = UiKit.Initial(game.HostName);
                UiKit.SetFitted(row.Name, $"{game.HostName}'s game", GameNameW);
                row.Status.text = !game.SameVersion ? "Different game version — update to join"
                                : game.Status == "open" ? "Open — waiting for a player"
                                : game.Status == "full" ? "Full"
                                : game.Status == "rejoin" ? "Match in progress — holding a seat for a rejoin"
                                : "Match in progress";
                row.Status.color = game.Joinable ? UiKit.Good : UiKit.InkDim;
                row.Join.interactable = game.Joinable && !_connecting;
                row.Avatar.color = game.Joinable ? UiKit.Them : UiKit.Quiet;
            }
        }

        // ------------------------------------------------------------------
        // Screen transitions (called by GameController)
        // ------------------------------------------------------------------

        void ShowOnly(GameObject screen)
        {
            _canvasRoot.SetActive(true);   // Hide() (entering a match / the room) may have switched it off
            _mainMenu.SetActive(screen == _mainMenu);
            _play.SetActive(screen == _play);
            _online.SetActive(screen == _online);
            RefreshName();
        }

        public void ShowMainMenu(string status = null)
        {
            ShowOnly(_mainMenu);
            _menuStatus.text = status ?? "";
            _menuStatus.gameObject.SetActive(!string.IsNullOrEmpty(status));
        }

        public void ShowPlay() => ShowOnly(_play);

        /// <summary>The Play Online screen, ready to host or join — optionally with
        /// a message (an error in red, or news in grey).</summary>
        public void ShowOnline(string status = null, bool error = true)
        {
            ShowOnly(_online);
            SetConnectingState(false);
            SetOnlineStatus(status, error ? UiKit.Bad : UiKit.InkDim);
        }

        /// <summary>The Play Online screen while a join is in flight: the join
        /// buttons hold, and Back becomes Cancel.</summary>
        public void SetConnecting(string text)
        {
            ShowOnly(_online);
            SetConnectingState(true);
            SetOnlineStatus(text, UiKit.InkDim);
        }

        void SetOnlineStatus(string text, Color color)
        {
            _onlineStatus.text = text ?? "";
            _onlineStatus.color = color;
            _onlineStatus.gameObject.SetActive(!string.IsNullOrEmpty(text));
        }

        void SetConnectingState(bool connecting)
        {
            _connecting = connecting;
            _hostButton.interactable = !connecting;
            _codeJoin.interactable = !connecting;
            _onlineBackLabel.text = connecting ? "‹  Cancel" : "‹  Back";
            RefreshGameRows();
        }

        /// <summary>The games heard on the network (and why listening failed, if it did).</summary>
        public void SetLanGames(IReadOnlyList<LanGame> games, string problem)
        {
            _games = games ?? Array.Empty<LanGame>();
            _lanProblem.text = problem ?? "";
            _lanProblem.gameObject.SetActive(!string.IsNullOrEmpty(problem));
            RefreshGameRows();
        }

        /// <summary>Puts the current name in every name field (except one being typed in).</summary>
        public void RefreshName()
        {
            string name = _controller.PlayerName;
            foreach (var field in _nameFields)
                if (!field.isFocused) field.text = name;
            foreach (var initial in _nameInitials) initial.text = UiKit.Initial(name);
        }

        /// <summary>Per frame: the "Searching..." dots on Play Online.</summary>
        public void Tick()
        {
            if (_online == null || !_online.activeInHierarchy) return;
            int dots = 1 + (int)(Time.unscaledTime * 2.5f) % 3;
            _searching.text = "Searching" + new string('.', dots);
        }

        public void Hide() => _canvasRoot.SetActive(false);
    }
}
