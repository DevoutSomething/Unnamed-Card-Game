using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Heroes;
using Game.Net;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The screens before a match:
    ///   MAIN MENU    — your name (click to edit), Play Online, Local Match,
    ///                  Select Hero (shows your current pick).
    ///   PLAY ONLINE  — two columns: HOST A GAME, and JOIN A GAME (the games on
    ///                  your network, found automatically — see LanBrowser — or
    ///                  an invite code / IP). "Playing as" chip top-right renames you.
    ///   SELECT HERO  — a grid of hero tiles with the classes each drafts, for
    ///                  Player 1 or Player 2 (hot-seat).
    /// The online room itself is RoomView.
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

        // Layout (easily changeable)
        const float MenuW = 520f;
        const float HostCardW = 440f, JoinCardW = 640f, CardGap = 24f;
        const float CardsTop = 330f;   // the cards' top edge, up from screen centre
        const float HeroTileW = 236f, HeroTileH = 96f, HeroGap = 14f;
        // Room for the hero chip's text inside the menu card, so two hero
        // names shorten with an ellipsis instead of spilling off the button.
        const float HeroButtonTextW = MenuW - 2 * 28f - 24f;

        GameController _controller;
        GameObject _canvasRoot;
        GameObject _mainMenu, _online, _heroSelect;

        // Main menu
        InputField _menuName;
        Text _heroButtonLabel;
        Text _menuStatus;

        // Play Online
        InputField _onlineName;
        Image _onlineAvatar;
        Text _onlineInitial;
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

        // Select Hero
        readonly Button[] _playerTabs = new Button[2];
        int _heroFor;   // which player the picker is assigning (0/1)
        readonly List<HeroTile> _heroTiles = new List<HeroTile>();

        class GameRow
        {
            public GameObject Root;
            public Image Avatar;
            public Text Initial, Name, Status;
            public Button Join;
        }

        class HeroTile
        {
            public string HeroId;
            public Image Background, Accent;
            public Text Name;
        }

        // ------------------------------------------------------------------
        // Build (once)
        // ------------------------------------------------------------------

        public void Build(GameController controller)
        {
            _controller = controller;

            _canvasRoot = UiKit.NewCanvas("LobbyCanvas", 60);   // above any match screen left behind it
            EnsureEventSystem();

            var bg = UiKit.Fill(_canvasRoot.transform, "Background");
            var bgImage = bg.gameObject.AddComponent<Image>();
            bgImage.sprite = UiSprites.Load("fx/board_bg");
            bgImage.color = bgImage.sprite != null ? new Color(0.62f, 0.64f, 0.70f) : new Color(0.06f, 0.07f, 0.09f);
            bgImage.raycastTarget = true;

            UiKit.Label(_canvasRoot.transform, "Build", $"Online version {NetProtocol.Version}", 12, UiKit.InkDim,
                        new Vector2(0f, 0f), new Vector2(24f, 16f), new Vector2(300f, 20f));

            BuildMainMenu();
            BuildOnline();
            BuildHeroSelect();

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

        static void ScreenTitle(Transform screen, string text, string subtitle = null)
        {
            UiKit.Label(screen, "Title", text, 40, UiKit.Ink, new Vector2(0.5f, 1f), new Vector2(0f, -40f),
                        new Vector2(1000f, 56f), TextAnchor.MiddleCenter, FontStyle.Bold);
            if (subtitle != null)
                UiKit.Label(screen, "Subtitle", subtitle, 17, UiKit.InkDim, new Vector2(0.5f, 1f), new Vector2(0f, -96f),
                            new Vector2(1000f, 26f), TextAnchor.MiddleCenter);
        }

        Text BackButton(Transform screen, Action onClick)
        {
            var back = UiKit.Button(screen, "Back", "‹  Back", UiKit.Quiet, new Vector2(0f, 1f), new Vector2(40f, -40f),
                                    new Vector2(150f, 46f), onClick, 18);
            return UiKit.LabelOf(back);
        }

        static void SectionLabel(Transform card, string text)
        {
            UiKit.FlowLabel(card, "Section", text, 13, UiKit.InkDim, FontStyle.Bold);
        }

        /// <summary>A name field in a flow row: commits on Enter or click-away.</summary>
        InputField NameField(Transform row, float rightInset = 0f)
        {
            var field = UiKit.Input(row, "Name", "Your name", new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, 20);
            UiKit.Stretch((RectTransform)field.transform, 0f, rightInset);
            field.characterLimit = RoomState.MaxNameLength;
            field.text = _controller.PlayerName;
            field.onEndEdit.AddListener(text => _controller.SetPlayerName(text));
            return field;
        }

        // ------------------------------------------------------------------
        // Main menu
        // ------------------------------------------------------------------

        void BuildMainMenu()
        {
            _mainMenu = Screen("MainMenu");
            var screen = _mainMenu.transform;

            UiKit.Label(screen, "Title", "UNNAMED CARD GAME", 50, UiKit.Ink, new Vector2(0.5f, 0.5f), new Vector2(0f, 300f),
                        new Vector2(1200f, 64f), TextAnchor.MiddleCenter, FontStyle.Bold);
            UiKit.Label(screen, "Tagline", "A lane-battler card game", 18, UiKit.InkDim, new Vector2(0.5f, 0.5f),
                        new Vector2(0f, 252f), new Vector2(800f, 28f), TextAnchor.MiddleCenter);

            var card = UiKit.Card(screen, "Menu", new Vector2(0.5f, 0.5f), new Vector2(0f, 215f), MenuW, 32, 12f);
            card.pivot = new Vector2(0.5f, 1f);

            SectionLabel(card, "YOUR NAME");
            _menuName = NameField(UiKit.FlowRow(card, "NameRow", 54f));
            UiKit.FlowLabel(card, "NameHint", "This is how other players see you — click to change it.", 13, UiKit.InkDim);

            UiKit.FlowGap(card, 6f);
            UiKit.FlowButton(card, "PlayOnline", "Play Online", UiKit.Primary, 64f, () => _controller.OnPlayOnlineClicked(), 24);
            UiKit.FlowButton(card, "LocalMatch", "Local Match (Hot-seat)", UiKit.Quiet, 56f, () => _controller.OnLocalMatchClicked());
            var heroButton = UiKit.FlowButton(card, "SelectHero", "Select Hero", UiKit.Quiet, 56f, ShowHeroSelect);
            _heroButtonLabel = UiKit.LabelOf(heroButton);

            // Dev builds only: what a local match starts on (cycles on click).
            // In the match, F1 opens the full dev tools panel.
            if (_controller.DevToolsAvailable)
            {
                Text devLabel = null;
                var devButton = UiKit.FlowButton(card, "DevStart", "", new Color(0.50f, 0.37f, 0.12f), 40f, () =>
                {
                    _controller.CycleDevStart();
                    devLabel.text = DevStartText();
                }, 15);
                devLabel = UiKit.LabelOf(devButton);
                devLabel.text = DevStartText();
            }

            _menuStatus = UiKit.FlowLabel(card, "Status", "", 16, UiKit.Bad, FontStyle.Normal, TextAnchor.UpperCenter);
            _mainMenu.SetActive(false);
        }

        string DevStartText() => $"Dev start: {_controller.DevStartLabel}    (F1 in a match = dev tools)";

        void RefreshHeroButton()
        {
            // BOTH seats, because a local match plays both and only showing
            // player 1's made an unpicked player 2 (which silently defaults to
            // the first hero on the roster) invisible until the cards looked
            // wrong. Collapses to one name when the two agree.
            string first = HeroName(0), second = HeroName(1);
            string text = "Select Hero";
            if (first != null && second != null)
                text += first == second
                    ? $"   ·   {first}"
                    : $"   ·   P1 {first}   vs   P2 {second}";
            else if (first != null)
                text += $"   ·   {first}";
            UiKit.SetFitted(_heroButtonLabel, text, HeroButtonTextW);
        }

        /// <summary>A player's picked hero by display name, or null if unpicked.</summary>
        string HeroName(int playerId)
        {
            string heroId = _controller.GetSelectedHero(playerId);
            return !string.IsNullOrEmpty(heroId) &&
                   HeroRuntime.Database.TryGet(heroId, out var hero) ? hero.DisplayName : null;
        }

        // ------------------------------------------------------------------
        // Play Online
        // ------------------------------------------------------------------

        void BuildOnline()
        {
            _online = Screen("PlayOnline");
            var screen = _online.transform;

            ScreenTitle(screen, "PLAY ONLINE", "Host a room, or join a friend's.");
            _onlineBackLabel = BackButton(screen, () => _controller.OnOnlineBackClicked());

            // "Playing as" chip, top-right: avatar + the name field.
            var chip = UiKit.Rect(screen, "PlayingAs", new Vector2(1f, 1f), new Vector2(-40f, -36f), new Vector2(390f, 54f));
            UiKit.Rounded(chip, UiKit.Panel, 14f, raycast: true);
            _onlineInitial = UiKit.Avatar(chip, "Avatar", new Vector2(0f, 0.5f), new Vector2(10f, 0f), 38f, UiKit.You, out _onlineAvatar);
            UiKit.Label(chip, "Caption", "PLAYING AS", 11, UiKit.InkDim, new Vector2(0f, 1f), new Vector2(58f, -4f),
                        new Vector2(200f, 16f), TextAnchor.MiddleLeft, FontStyle.Bold);
            var fieldRect = UiKit.Rect(chip, "Field", new Vector2(0f, 0f), new Vector2(54f, 4f), new Vector2(390f - 54f - 8f, 28f));
            _onlineName = UiKit.Input(fieldRect, "Name", "Your name", new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, 18);
            UiKit.Stretch((RectTransform)_onlineName.transform);
            ((RectTransform)_onlineName.transform).offsetMin = Vector2.zero;
            ((RectTransform)_onlineName.transform).offsetMax = Vector2.zero;
            _onlineName.characterLimit = RoomState.MaxNameLength;
            _onlineName.onEndEdit.AddListener(text => _controller.SetPlayerName(text));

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
                "Friends on your network see your room automatically. Anyone else joins with the invite code it shows.",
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
            SectionLabel(card, "JOIN WITH AN INVITE CODE");
            var codeRow = UiKit.FlowRow(card, "CodeRow", 52f);
            _codeInput = UiKit.Input(codeRow, "Code", "Paste an invite code", new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, 20);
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
                                   new Vector2(400f, 26f), TextAnchor.MiddleLeft, FontStyle.Bold);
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
                UiKit.SetFitted(row.Name, $"{game.HostName}'s game", 400f);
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
        // Select Hero
        // ------------------------------------------------------------------

        void BuildHeroSelect()
        {
            _heroSelect = Screen("HeroSelect");
            var screen = _heroSelect.transform;
            ScreenTitle(screen, "SELECT HERO", "Each hero drafts and shops from two classes.");
            BackButton(screen, () => ShowMainMenu());

            float width = 3 * HeroTileW + 2 * HeroGap + 2 * 28;
            var card = UiKit.Card(screen, "Heroes", new Vector2(0.5f, 0.5f), new Vector2(0f, CardsTop), width, 28, 12f);
            card.pivot = new Vector2(0.5f, 1f);

            // Who you're choosing for: a two-way switch.
            var tabs = UiKit.FlowRow(card, "Tabs", 48f);
            for (int p = 0; p < 2; p++)
            {
                int player = p;
                var tab = UiKit.Button(tabs, $"Player{p + 1}", $"Player {p + 1}", UiKit.Quiet,
                                       new Vector2(p == 0 ? 0f : 1f, 0.5f), Vector2.zero,
                                       new Vector2((width - 56f - 10f) * 0.5f, 48f), () =>
                                       {
                                           _heroFor = player;
                                           RefreshHeroSelect();
                                       }, 18);
                _playerTabs[p] = tab;
            }
            UiKit.FlowLabel(card, "TabHint",
                "Online you play Player 1's pick (you can still change it in the room). Player 2 is for local hot-seat.",
                13, UiKit.InkDim);

            var roster = HeroRuntime.Database.All;
            if (roster.Count == 0)
            {
                UiKit.FlowLabel(card, "NoHeroes", "No heroes found — run Cards > Pipeline > Import All.", 16, UiKit.Warn);
            }
            else
            {
                var grid = BoardView.AddRect(card, "Grid", Vector2.zero, Vector2.zero);
                var layout = grid.gameObject.AddComponent<GridLayoutGroup>();
                layout.cellSize = new Vector2(HeroTileW, HeroTileH);
                layout.spacing = new Vector2(HeroGap, HeroGap);
                layout.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
                layout.constraintCount = 3;
                foreach (var hero in roster) _heroTiles.Add(BuildHeroTile(grid, hero));
            }

            UiKit.FlowGap(card, 4f);
            UiKit.FlowButton(card, "Done", "Done", UiKit.Primary, 54f, () => ShowMainMenu(), 20);
            _heroSelect.SetActive(false);
        }

        HeroTile BuildHeroTile(Transform grid, HeroDefinition hero)
        {
            var tile = new HeroTile { HeroId = hero.HeroId };
            string heroId = hero.HeroId;
            var button = UiKit.Button(grid, $"Hero_{heroId}", "", UiKit.Quiet, new Vector2(0.5f, 0.5f), Vector2.zero,
                                      new Vector2(HeroTileW, HeroTileH), () =>
                                      {
                                          _controller.SetSelectedHero(_heroFor, heroId);
                                          RefreshHeroSelect();
                                      }, 16, 14f);
            var rect = (RectTransform)button.transform;
            tile.Background = (Image)button.targetGraphic;

            var accent = UiKit.Rect(rect, "Accent", new Vector2(0f, 0.5f), new Vector2(0f, 0f), new Vector2(5f, HeroTileH - 28f));
            tile.Accent = UiKit.Rounded(accent, UiKit.You, 2.5f);
            tile.Name = UiKit.Label(rect, "HeroName", hero.DisplayName, 22, UiKit.Ink, new Vector2(0f, 1f), new Vector2(20f, -18f),
                                    new Vector2(HeroTileW - 36f, 30f), TextAnchor.MiddleLeft, FontStyle.Bold);
            var classes = hero.Archetypes.Where(a => a != Game.Cards.Archetype.Colorless).Distinct();
            UiKit.Label(rect, "Classes", string.Join(" + ", classes), 14, UiKit.InkDim, new Vector2(0f, 1f),
                        new Vector2(20f, -54f), new Vector2(HeroTileW - 36f, 22f), TextAnchor.MiddleLeft);
            UiKit.LabelOf(button).text = "";   // the tile's own labels say it all
            return tile;
        }

        void RefreshHeroSelect()
        {
            for (int p = 0; p < 2; p++)
                UiKit.SetButton(_playerTabs[p], true, p == _heroFor ? UiKit.Primary : UiKit.Quiet);

            string selected = _controller.GetSelectedHero(_heroFor);
            foreach (var tile in _heroTiles)
            {
                bool on = tile.HeroId == selected;
                tile.Background.color = on ? new Color(0.13f, 0.24f, 0.40f) : UiKit.Quiet;
                tile.Accent.gameObject.SetActive(on);
            }
        }

        // ------------------------------------------------------------------
        // Screen transitions (called by GameController)
        // ------------------------------------------------------------------

        void ShowOnly(GameObject screen)
        {
            _canvasRoot.SetActive(true);   // Hide() (entering a match / the room) may have switched it off
            _mainMenu.SetActive(screen == _mainMenu);
            _online.SetActive(screen == _online);
            _heroSelect.SetActive(screen == _heroSelect);
            RefreshName();
        }

        public void ShowMainMenu(string status = null)
        {
            ShowOnly(_mainMenu);
            _menuStatus.text = status ?? "";
            _menuStatus.gameObject.SetActive(!string.IsNullOrEmpty(status));
            RefreshHeroButton();
        }

        public void ShowHeroSelect()
        {
            // Default any unpicked player to the first hero (the same defaulting a
            // match start applies), so the picker always shows a selection.
            _controller.EnsureHeroesPicked();
            ShowOnly(_heroSelect);
            RefreshHeroSelect();
        }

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
            if (_menuName != null && !_menuName.isFocused) _menuName.text = name;
            if (_onlineName != null && !_onlineName.isFocused) _onlineName.text = name;
            if (_onlineInitial != null) _onlineInitial.text = UiKit.Initial(name);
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
