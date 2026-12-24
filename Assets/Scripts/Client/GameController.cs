using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Game.Cards;
using Game.Client.View;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Heroes;
using Game.Core.MatchEvents;
using Game.Core.Server;
using Game.Core.State;
using Game.Net;

namespace Game.Client
{
    /// <summary>
    /// The Unity-side entry point. One instance, on one GameObject, in the main
    /// scene — it builds the whole board UI from code on Start, so an empty
    /// scene plus this component is a playable game.
    ///
    /// DATA FLOW
    /// ---------
    ///   player clicks something (hand card / lane / End Phase)
    ///     -> GameController input method
    ///       -> _server.Submit(command)
    ///         -> CommandResolver validates + mutates GameState + returns events
    ///           (locally for LocalGameServer/NetworkHostServer; on the host,
    ///           for NetworkClientServer — see Game.Net)
    ///       -> HandleEvents(batch) fires synchronously
    ///         -> BoardView.Redraw() rebuilds visuals from _server.State
    ///
    /// The controller has NO game rules in it: it submits commands and displays
    /// whatever comes back. Rejections are shown, not prevented — the resolver
    /// stays the referee.
    ///
    /// MATCH KINDS
    /// -----------
    ///   Local (hot-seat): commands are always sent as whoever the rotation
    ///   says is active, and the hand strip always shows that player's hand.
    ///   Two players, one keyboard, zero extra code.
    ///
    ///   Online (host/join): the Play Online screen (LobbyView) hosts a room or
    ///   joins one (games on your network, or an invite code); both players
    ///   meet in the room (RoomView) and come back to it between matches. The
    ///   host is always player 0 and the guest always player 1 (see
    ///   Game.Net.NetworkHostServer/NetworkClientServer). Each side only ever
    ///   acts as its own fixed player id and only ever sees its own hand. The
    ///   online flow — room, rejoin, leaving — lives in GameController.Online.cs.
    /// </summary>
    public partial class GameController : MonoBehaviour
    {
        [Header("Config")]
        [Tooltip("0 = random seed every match. Set non-zero to reproduce a game exactly.")]
        [SerializeField] private int seed = 0;
        [Tooltip("TCP port used for both hosting and joining.")]
        [SerializeField] private int port = 7777;

        private IGameServer _server;
        private NetworkHostServer _hostServer;
        private NetworkClientServer _clientServer;

        /// <summary>null = hot-seat (acting player follows the turn rotation);
        /// otherwise the fixed player id this client acts as (0 = host, 1 = joined).</summary>
        private int? _actingPlayerId;

        /// <summary>Hot-seat only: which player is currently browsing the shop
        /// (see ShopViewerId below). Defaults to P1; irrelevant online.</summary>
        private int _hotSeatShopperId = 0;

        private BoardView _board;
        private ShopView _shop;
        private AugmentView _augment;
        private DraftView _draft;
        private LobbyView _lobby;            // main menu, Play, Play Online
        private LocalLobbyView _localLobby;  // two heroes on one screen, before a local match
        private CollectionView _collection;
        private HeroesView _heroes;
        private DevPanelView _dev;   // F1 dev tools; null outside the Editor / dev builds
        private CardDatabase _db;
        private CardSkinLibrary _skins;

        // Pre-match hero picks, indexed by player id (0/1). Null = not yet chosen;
        // anything still null when the picker opens or a match starts defaults to
        // the roster's first hero (EnsureHeroesPicked).
        // Used later to build each player's deck from their hero's base deck + pool.
        private readonly string[] _selectedHeroIds = new string[2];

        /// <summary>Whether the last Redraw actually showed the shop or augment
        /// screen — false while one is still waiting out its short pause (see
        /// GameState.InterludeOpensUtc), which Update watches for.</summary>
        private bool _interludeShown;

        /// <summary>Whether the last frame was inside the post-combat "next turn"
        /// beat (GameState.NewTurnStartsUtc) — Update redraws once it ends.</summary>
        private bool _newTurnPauseShown;

        /// <summary>Whose turn was live last frame (-1 = nobody's: combat, the
        /// post-combat beat, shop, draft...). A change to a player is what pops
        /// the "YOUR TURN" plate.</summary>
        private int _lastLiveTurnPlayer = -1;

        /// <summary>
        /// Online, always the fixed assigned id. Hot-seat, normally whoever's
        /// turn it is — except State.ActivePlayerId is -1 (a system slot's
        /// "no owning player") right when a match ends: the game can only end
        /// during Combat, and CommandResolver deliberately stops advancing the
        /// instant IsGameOver becomes true, leaving SlotIndex parked on that
        /// Combat slot. Redraw() still needs a valid 0/1 to render the
        /// game-over board with (Players[-1] would throw), so this falls back
        /// to player 0 rather than propagating the sentinel into the view.
        /// </summary>
        private int ActingPlayerId
        {
            get
            {
                if (_actingPlayerId.HasValue) return _actingPlayerId.Value;
                var state = _server.State;
                int active = state.ActivePlayerId;
                // Hot-seat, someone owes a hand choice: show the player who has to
                // make it (their hand is the one that matters right now) — after a
                // combat, or once the active player has made their own picks
                // (Discard / Stone Warden aimed at the opponent mid-turn).
                // Otherwise the opponent could never see their hand to choose.
                if (state.AwaitingChoicesAfterCombat ||
                    (active >= 0 && !state.Players[active].HasPendingChoice))
                    foreach (var p in state.Players)
                        if (p.HasPendingHandChoice) return p.Id;
                return active >= 0 ? active : 0;
            }
        }

        /// <summary>True for a hot-seat match (no fixed acting player) — ShopView
        /// uses this to decide whether to show its P1/P2 toggle at all.</summary>
        public bool IsHotSeat => !_actingPlayerId.HasValue;

        /// <summary>
        /// Who's acting in the shop right now. Online, always the fixed acting
        /// id (no ambiguity there). Hot-seat, ActingPlayerId's -1 fallback lands
        /// on player 0 during Shop (ActivePlayerId is -1 there too — it's a
        /// system slot with no single active player) — fine for the board, but
        /// the shop needs BOTH hot-seat players able to act, so it uses this
        /// locally toggled selection instead (see SetHotSeatShopper).
        /// </summary>
        public int ShopViewerId => _actingPlayerId ?? _hotSeatShopperId;

        /// <summary>Hot-seat P1/P2 toggle clicked in ShopView.</summary>
        public void SetHotSeatShopper(int playerId)
        {
            _hotSeatShopperId = playerId;
            Redraw();
        }

        /// <summary>The hero id a player picked in the lobby, or null if unpicked.</summary>
        public string GetSelectedHero(int playerId) =>
            playerId >= 0 && playerId < _selectedHeroIds.Length ? _selectedHeroIds[playerId] : null;

        /// <summary>Records a player's hero pick from the lobby's hero picker.</summary>
        public void SetSelectedHero(int playerId, string heroId)
        {
            if (playerId >= 0 && playerId < _selectedHeroIds.Length)
                _selectedHeroIds[playerId] = heroId;
            if (playerId == 0) RememberHero(heroId);
        }

        // ---------------------------------------------------------------
        // WHAT YOU'VE EQUIPPED (Collection and Heroes screens)
        // ---------------------------------------------------------------

        /// <summary>Your card arts, hero skins and default hero. After changing it,
        /// call Save() on it.</summary>
        public CosmeticLoadout Loadout { get; private set; } = new CosmeticLoadout();

        /// <summary>Makes a hero yours: the lobbies start on it from now on.</summary>
        public void SetPreferredHero(string heroId) => SetSelectedHero(0, heroId);

        private void RememberHero(string heroId)
        {
            if (Loadout.HeroId == heroId) return;
            Loadout.HeroId = heroId;
            Loadout.Save();
        }

        /// <summary>How you look playing this hero, ready to go into a match.</summary>
        private PlayerLook LookFor(string heroId) => Loadout.LookFor(heroId, _skins);

        /// <summary>The art a player in the current match equipped for a card.</summary>
        private string EquippedArtOf(int playerId, string cardId)
        {
            var players = _server?.State?.Players;
            return players != null && playerId >= 0 && playerId < players.Length
                ? players[playerId].Look?.ArtFor(cardId) : null;
        }

        /// <summary>
        /// Defaults any player without a pick to the roster's first hero. Runs on
        /// match start as well as when the picker opens: a player with no hero has
        /// no class, so nothing in the card pool is "theirs" to draft or shop for —
        /// which is how skipping Select Hero made the keep-4-cut-4 draft vanish.
        /// </summary>
        public void EnsureHeroesPicked()
        {
            var roster = HeroRuntime.Database.All;
            if (roster.Count == 0) return;

            string first = roster.First().HeroId;
            for (int p = 0; p < _selectedHeroIds.Length; p++)
                if (string.IsNullOrEmpty(_selectedHeroIds[p]))
                    _selectedHeroIds[p] = first;
        }

        private void Start()
        {
            // Keep running with the window in the background: online, the host's
            // Update is what resolves BOTH players' moves — alt-tabbing to chat
            // must not freeze the match for the other player.
            Application.runInBackground = true;

            // Bootstrap: abilities + heroes + card pool (all discovered from
            // imported assets), skins for rendering, then the pre-match menu.
            AbilityLoader.Bootstrap();
            HeroLoader.Bootstrap();
            AugmentLoader.Bootstrap();
            _db = new CardDatabase();
            _skins = new CardSkinLibrary { HeroOfPlayer = HeroIdOf, ArtOfPlayer = EquippedArtOf };   // a card shows as its owner's version of it
            CardCatalogRuntime.Configure(_db.All);
            if (_db.All.Count == 0)
                Debug.LogWarning("GameController: no cards found — run Cards > Pipeline > Import All. " +
                                 "Falling back to vanilla test decks.");

            LoadPlayerName();
            Loadout = CosmeticLoadout.Load();
            if (HeroRuntime.Database.Contains(Loadout.HeroId))   // a hero since renamed or removed: start fresh
                for (int p = 0; p < _selectedHeroIds.Length; p++) _selectedHeroIds[p] = Loadout.HeroId;

            _lobby = new LobbyView();
            _lobby.Build(this);
            _localLobby = new LocalLobbyView();
            _localLobby.Build(this);
            _collection = new CollectionView();
            _collection.Build(this, _db, _skins);
            _heroes = new HeroesView();
            _heroes.Build(this, _db, _skins);
            _room = new RoomView();
            _room.Build(this);
            _overlay = new MatchOverlayView();
            _overlay.Build();

            if (DevPanelView.Enabled)
            {
                _dev = new DevPanelView();
                _dev.Build(this);
            }
        }

        // ---------------------------------------------------------------
        // DEV TOOLS (Editor / dev builds only; local test matches only)
        // ---------------------------------------------------------------

        /// <summary>What a local match starts on, picked with the lobby's
        /// "Dev start" button (dev builds only). Each is a DevCommand applied
        /// right after the match is set up.</summary>
        private static readonly (string Label, string Action, string Arg)[] DevStarts =
        {
            ("Normal", null, null),
            ("Skip Draft", "skipdraft", null),
            ("Shop", "goto", "Shop"),
            ("Augment", "goto", "Augment"),
            ("Event", "goto", "Event"),
            ("First Combat", "goto", "Combat"),
        };
        private int _devStart;

        public bool DevToolsAvailable => DevPanelView.Enabled;

        /// <summary>Every card in the game (for the dev panel's add-card list).</summary>
        public IReadOnlyCollection<CardDefinition> AllCards =>
            _db?.All ?? (IReadOnlyCollection<CardDefinition>)Array.Empty<CardDefinition>();

        /// <summary>Every art a card has (for the dev panel's add-card list).</summary>
        public IReadOnlyList<CardArt> ArtsOf(CardDefinition def) =>
            _skins?.ArtsFor(def?.CardId) ?? Array.Empty<CardArt>();

        /// <summary>The hero a player is in the current match, or null.</summary>
        private string HeroIdOf(int playerId)
        {
            var players = _server?.State?.Players;
            return players != null && playerId >= 0 && playerId < players.Length ? players[playerId].HeroId : null;
        }

        public string DevStartLabel => DevStarts[_devStart].Label;
        public void CycleDevStart() => _devStart = (_devStart + 1) % DevStarts.Length;

        /// <summary>True when dev commands will actually be accepted: a local match.</summary>
        public bool DevToolsUsable => _server?.State != null && _server.State.TestMode;

        /// <summary>A dev panel button: send it through the resolver like any
        /// other action (it refuses dev commands outside test matches).</summary>
        public void Dev(int targetPlayerId, string action, int value = 0, string arg = null)
        {
            if (!DevToolsUsable) return;
            _server.Submit(new DevCommand(targetPlayerId, action, value, arg));
            Redraw();
        }

        // ---------------------------------------------------------------
        // MENUS (wired to the menu screens' buttons)
        // ---------------------------------------------------------------

        /// <summary>Every menu screen away; whoever calls it shows the next one.</summary>
        private void HideMenus()
        {
            _lobby.Hide();
            _localLobby.Hide();
            _collection.Hide();
            _heroes.Hide();
        }

        public void OnPlayClicked()
        {
            HideMenus();
            _lobby.ShowPlay();
        }

        public void OnCollectionClicked()
        {
            HideMenus();
            _collection.Show();
        }

        public void OnHeroesClicked()
        {
            HideMenus();
            _heroes.Show();
        }

        /// <summary>Back from Play, the Collection or Heroes.</summary>
        public void OnBackToMainMenuClicked()
        {
            HideMenus();
            _lobby.ShowMainMenu();
        }

        /// <summary>Play ▸ Local Match: choose both heroes first.</summary>
        public void OnLocalMatchClicked()
        {
            EnsureHeroesPicked();
            HideMenus();
            _localLobby.Show();
        }

        public void OnQuitClicked()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;   // Application.Quit does nothing in the Editor
#else
            Application.Quit();
#endif
        }

        /// <summary>The local lobby's Start Match.</summary>
        public void OnStartLocalMatchClicked()
        {
            TeardownNetworking();
            _actingPlayerId = null;
            UseServer(new LocalGameServer());   // subscribe BEFORE StartNewGame
            BeginMatchView();
            StartLocalMatch();
        }

        /// <summary>
        /// Makes <paramref name="server"/> the one the match screens talk to,
        /// moving the event subscription over — exactly once, however many
        /// matches (rematches, rejoins) the same server goes through.
        /// </summary>
        private void UseServer(IGameServer server)
        {
            if (ReferenceEquals(_server, server)) return;
            if (_server != null) _server.OnEvents -= HandleEvents;
            _server = server;
            if (_server != null) _server.OnEvents += HandleEvents;
        }

        private void BeginMatchView()
        {
            if (_board == null)
            {
                _board = new BoardView();
                _board.Build(this, _db, _skins, GameState.DefaultLaneCount, GameState.DefaultSlotsPerSide);
                _board.Animator.SetRedraw(RedrawNow);
            }
            _board.Animator.Cancel();   // nothing from a previous match plays into this one
            if (_sacrifice == null)
            {
                _sacrifice = new SacrificePicker();
                _sacrifice.Build(_board, _db, _skins, OnSacrificePicked, CancelSacrifice);
            }
            _sacrifice.Close();
            if (_slotPicker == null)
            {
                _slotPicker = new SlotPicker();
                _slotPicker.Build(_board, OnMoveSlotPicked, CancelMove);
            }
            _slotPicker.Close();
            if (_shop == null)
            {
                _shop = new ShopView();
                _shop.Build(this, _db, _skins);
            }
            if (_augment == null)
            {
                _augment = new AugmentView();
                _augment.Build(this);
            }
            if (_draft == null)
            {
                _draft = new DraftView();
                _draft.Build(this, _db, _skins);
            }
            _board.SetVisible(true);
            HideMenus();
            _room.Hide();
            _overlay.HideConfirm();
            _interludeShown = false;
            _lastLiveTurnPlayer = -1;
            _newTurnPauseShown = false;
        }

        private void StartLocalMatch()
        {
            int matchSeed = seed != 0 ? seed : new System.Random().Next(1, int.MaxValue);
            Debug.Log($"starting match with seed {matchSeed}");
            // Local hot-seat: both players' hero picks come from the lobby picker.
            // draft:true runs the keep-4-cut-4 opening ceremony before turn 1.
            EnsureHeroesPicked();
            // testMode: local matches are the test bed — they unlock the Test Pack
            // and the F1 dev tools.
            ((LocalGameServer)_server).StartNewGame(matchSeed, _selectedHeroIds, draft: true, testMode: true,
                looks: _selectedHeroIds.Select(LookFor).ToArray());   // -> StartGame batch -> HandleEvents -> Redraw

            // Dev start: jump straight to the phase picked in the lobby.
            var start = DevStarts[_devStart];
            if (DevPanelView.Enabled && start.Action != null)
                Dev(-1, start.Action, 0, start.Arg);
        }

        // ---------------------------------------------------------------
        // INPUT (wired to BoardView's drag handlers; keyboard fallback below)
        // ---------------------------------------------------------------

        /// <summary>Hand card dropped on a lane: sends the play command.
        /// slotIndex -1 (the default, used by the keyboard-fallback play) means
        /// auto-place to the closest empty slot; a dragged card instead names
        /// the exact front(0)/back(1) slot it was dropped on.</summary>
        public void PlayCard(CardInstance card, int laneIndex, int slotIndex = -1)
        {
            if (_server.State.IsGameOver) return;
            if (RejectDuringNewTurnPause()) return;

            if (Act(new PlayCardCommand(ActingPlayerId, card.InstanceId, laneIndex, slotIndex))) _board.MarkSending(card.InstanceId);

            Redraw();
        }

        /// <summary>
        /// Casts a spell at whatever it was dropped on. Both target ids may be
        /// -1 (an untargeted spell like Research); the resolver is the referee
        /// on whether this spell was allowed to point at that, and its rejection
        /// is what the player sees. A spell that costs a guy, or moves one, isn't
        /// sent yet: the player picks the guy (GameController.Sacrifice.cs) or
        /// the slot (GameController.Move.cs) first.
        /// </summary>
        public void CastSpell(CardInstance card, int targetCardInstanceId, int targetPlayerId)
        {
            if (_server.State.IsGameOver) return;
            if (PickingForSpell) return;   // one cast at a time (keyboard; the picker blocks clicks)
            if (RejectDuringNewTurnPause()) return;

            _board.ShowMessage("");
            if (!TryBeginSacrifice(card, targetCardInstanceId, targetPlayerId) &&
                !TryBeginMove(card, targetCardInstanceId, targetPlayerId))
                SendSpell(ActingPlayerId, card.InstanceId, targetCardInstanceId, targetPlayerId);

            Redraw();
        }

        /// <summary>The instance id of the guy standing in a given slot, or -1.
        /// Lets a drag translate "where the pointer is" into "which card".</summary>
        public int CardInstanceAt(int laneIndex, int slotIndex, int ownerPlayerId)
        {
            var state = _server?.State;
            if (state == null) return -1;
            if (laneIndex < 0 || laneIndex >= state.Lanes.Length) return -1;
            if (ownerPlayerId < 0 || ownerPlayerId >= state.Players.Length) return -1;

            var slots = state.Lanes[laneIndex].SublaneOf(ownerPlayerId).Slots;
            if (slotIndex < 0 || slotIndex >= slots.Length) return -1;

            return slots[slotIndex]?.InstanceId ?? -1;
        }

        /// <summary>Dragging a hand card over a lane: preview which slot it'll land in.</summary>
        public void ShowDropPreview(int laneIndex, int slotIndex, int forPlayerId) =>
            _board.ShowDropPreview(laneIndex, slotIndex, forPlayerId);

        /// <summary>Drag ended or moved off every lane: hide the preview.</summary>
        public void ClearDropPreview() => _board.ClearDropPreview();

        /// <summary>A spell drag started: outline every legal target for it.</summary>
        public void BeginSpellTargeting(CardInstance card) => _board.ShowValidSpellTargets(card);

        /// <summary>Each frame of a spell drag: recolor the target under the pointer
        /// green (legal) or red (illegal). Ids are -1 when not over that kind of target.</summary>
        public void UpdateSpellHover(int hoveredCardId, int hoveredHeroPlayerId) =>
            _board.UpdateSpellHover(hoveredCardId, hoveredHeroPlayerId);

        /// <summary>The drag settled (played, cancelled, or dropped nowhere).</summary>
        public void EndSpellTargeting() => _board.ClearSpellTargets();

        /// <summary>
        /// The post-combat beat (GameState.NewTurnStartsUtc): the turn exists
        /// but hasn't started, so turn actions are held. Redraws so a hand card
        /// dragged out and dropped during the beat goes back into the hand.
        /// </summary>
        /// <summary>The board is playing an event batch out (BoardAnimator): it
        /// still shows the moment before, so turn actions wait until it's done.
        /// (Clicks are already held; this catches the keyboard shortcuts.)</summary>
        private bool Animating => _board?.Animator != null && _board.Animator.IsBusy;

        private bool RejectDuringNewTurnPause()
        {
            if (Animating)
            {
                Redraw();   // held to the animation's end, which puts a dropped card back
                return true;
            }
            if (!_server.State.IsNewTurnPending()) return false;
            Redraw();
            _board.ShowMessage("Next turn is about to start...");
            return true;
        }

        /// <summary>A hand-reorder drag settled without playing the card: persist its new position.</summary>
        public void CommitHandOrder() => _board.CommitHandOrder();

        /// <summary>True for the duration of a hand-reorder drag, so a redraw
        /// triggered by something else mid-drag (online, the opponent's
        /// rejected action still broadcasts a state update) doesn't rebuild
        /// the hand strip out from under the card Unity is still dragging.</summary>
        public void SetHandDragInProgress(bool inProgress) => _board.SetHandDragInProgress(inProgress);

        /// <summary>End Phase button clicked.</summary>
        public void EndPhase()
        {
            if (_server.State.IsGameOver) return;
            if (PickingForSpell) return;   // Space mid-pick must not end the turn under it
            if (RejectDuringNewTurnPause()) return;
            _board.ShowMessage("");
            Act(new EndPhaseCommand(ActingPlayerId, _server.State.SlotIndex, _server.State.RotationIndex));
        }

        // ---------------------------------------------------------------
        // SHOP (wired to ShopView's buttons)
        // ---------------------------------------------------------------

        /// <summary>Deck card's Remove button clicked: pay this visit's scaling cost.</summary>
        public void RemoveCardFromDeck(CardInstance card)
        {
            if (_server.State.IsGameOver) return;
            Act(new RemoveCardFromDeckCommand(ShopViewerId, card.InstanceId));
            Redraw();
        }

        /// <summary>A hand card clicked while a discard / put-back choice is owed.
        /// Allowed any time (not just on your turn) — it's always your own hand.</summary>
        public void ChooseHandCard(CardInstance card)
        {
            if (card == null || _server.State.IsGameOver) return;
            Act(new ChooseHandCardCommand(ActingPlayerId, card.InstanceId));
            Redraw();
        }

        /// <summary>A card clicked in the "search your deck" picker (tutor).</summary>
        public void ChooseTutorCard(CardInstance card)
        {
            if (card == null || _server.State.IsGameOver) return;
            Act(new ChooseTutorCardCommand(ActingPlayerId, card.InstanceId));
            Redraw();
        }

        /// <summary>An empty enemy slot clicked while an enemy-board placement is
        /// owed (Rubble Master's Clutter).</summary>
        public void ChooseEnemySlot(int laneIndex, int slotIndex)
        {
            if (_server.State.IsGameOver) return;
            Act(new ChooseEnemySlotCommand(ActingPlayerId, laneIndex, slotIndex));
            Redraw();
        }

        /// <summary>A pack tile in the shop clicked: buy and open it for
        /// ShopViewerId. The SLOT is sent, not just the pack — the same pack can
        /// sit in a free slot and a paid one, and each slot has its own stock.</summary>
        public void BuyPack(string packId, int slotIndex)
        {
            if (_server.State.IsGameOver) return;
            Act(new BuyPackCommand(ShopViewerId, packId, slotIndex));
            Redraw();
        }

        /// <summary>A shop slot's reroll button clicked: spend one charge to
        /// put a different pack there.</summary>
        public void RerollShopSlot(int slotIndex)
        {
            if (_server.State.IsGameOver) return;
            Act(new RerollShopSlotCommand(ShopViewerId, slotIndex));
            Redraw();
        }

        /// <summary>A pack card selected/deselected: tell the server the whole
        /// current selection, so a shop that times out still adds these.</summary>
        public void SelectPackCards(int[] cardInstanceIds)
        {
            if (_server.State.IsGameOver) return;
            Act(new SelectPackCardsCommand(ShopViewerId, cardInstanceIds));
        }

        /// <summary>The open pack's Add/Skip clicked: keep these cards (empty = skip).</summary>
        public void ResolvePack(int[] keepCardInstanceIds)
        {
            if (_server.State.IsGameOver) return;
            Act(new ResolvePackCommand(ShopViewerId, keepCardInstanceIds));
            // One shared screen, a free pack each (Bountiful): hand over to whoever still has one.
            if (IsHotSeat && _server.State.CurrentSlotType == SlotType.Event &&
                _server.State.Players[ShopViewerId].OpenPack.Count == 0)
                _hotSeatShopperId = 1 - _hotSeatShopperId;
            Redraw();
        }

        /// <summary>One of the three augment panels clicked: take it permanently.</summary>
        public void SelectAugment(string augmentId)
        {
            if (_server.State.IsGameOver) return;
            Act(new SelectAugmentCommand(ShopViewerId, augmentId));
            Redraw();
        }

        /// <summary>"Done Shopping" button clicked.</summary>
        public void EndShop()
        {
            if (_server.State.IsGameOver) return;
            Act(new EndShopCommand(ShopViewerId));
            Redraw();
        }

        // ---------------------------------------------------------------
        // DRAFT (keep-4-cut-4 opening ceremony, wired to DraftView's buttons)
        // ---------------------------------------------------------------

        /// <summary>Keep button clicked: keep the card on offer into the drafter's
        /// deck. Online, always as this client's own fixed player (the draft is
        /// simultaneous there, so it's always their turn until they're done);
        /// hot-seat, as whoever the server
        /// says is drafting — not the shop's viewer toggle.</summary>
        public bool KeepDraftCard(CardInstance card)
        {
            if (card == null || _server.State.IsGameOver) return false;
            if (!Act(new KeepDraftCardCommand(DrafterId, card.InstanceId))) return false;
            Redraw();
            return true;
        }

        /// <summary>Cut button clicked: discard the card on offer.</summary>
        public bool CutDraftCard(CardInstance card)
        {
            if (card == null || _server.State.IsGameOver) return false;
            if (!Act(new CutDraftCardCommand(DrafterId, card.InstanceId))) return false;
            Redraw();
            return true;
        }

        private int DrafterId => _actingPlayerId ?? _server.State.DraftingPlayerId;

        /// <summary>
        /// The game-over overlay's Main Menu / Leave button (and a confirmed
        /// Leave from the Menu): online, tells the other player and hangs up;
        /// then drops the match entirely and backs out to the main menu. (Online,
        /// the overlay's other button — Back to Room — is the rematch path.)
        /// </summary>
        public void ReturnToMainMenu() => ExitToMenu(null);

        /// <summary>Hides every match screen (board, shop, augment, draft, dev
        /// panel, overlay) — leaving for the room or the menu.</summary>
        private void HideMatchViews()
        {
            _sacrifice?.Close();
            _slotPicker?.Close();
            _board?.SetVisible(false);
            _shop?.SetVisible(false);
            _augment?.SetVisible(false);
            _draft?.SetVisible(false);
            _dev?.SetVisible(false);
            _overlay.HideAll();
            _interludeShown = false;
        }

        /// <summary>
        /// Keyboard fallback (handy while testing):
        ///   Space  = end phase (as the acting player)
        ///   P      = play first affordable card in the acting player's hand to lane 0
        /// Compiled against whichever input backend the project has active.
        /// </summary>
        private void Update()
        {
            _hostServer?.Pump();
            _clientServer?.Pump();
            TickOnline();   // LAN list, rejoin attempts, room/overlay animation (GameController.Online.cs)
            _board?.TickEventBanner();
            _board?.TickTurnPopup();
            _board?.TickAmbient();
            TickSacrifice();   // the "choose a guy to sacrifice" prompt (GameController.Sacrifice.cs)
            TickSlotPicker();  // the "choose where it goes" prompt (GameController.Move.cs)

#if ENABLE_INPUT_SYSTEM
            bool devTogglePressed = UnityEngine.InputSystem.Keyboard.current?.f1Key.wasPressedThisFrame ?? false;
#else
            bool devTogglePressed = Input.GetKeyDown(KeyCode.F1);
#endif
            if (devTogglePressed && _dev != null && _server != null) _dev.Toggle();

            if (_server == null || _server.State == null || _server.State.IsGameOver) return;
            if (_board == null || !_board.Visible) return;   // in the room between matches: nothing to tick

            // Timers are enforced by whoever resolves: the host (or the local
            // resolver). A guest's ForceEnd would only be dropped by the host —
            // and with a slightly fast clock it would be sent every frame.
            bool authority = !(_server is NetworkClientServer);

            // While the board plays a batch out it's showing the past: no "next
            // turn" countdown or YOUR TURN popup over a fight still on screen.
            // Both pick up as normal the moment it finishes.
            if (!Animating)
            {
                // The post-combat beat: count it down in the phase bar, then redraw
                // once the turn is live so the board and End Phase wake up.
                bool newTurnPending = _server.State.IsNewTurnPending();
                if (newTurnPending) _board.TickNewTurnPause(_server.State);
                else if (_newTurnPauseShown) Redraw();
                _newTurnPauseShown = newTurnPending;

                UpdateTurnPopup();
            }

            // Owed hand choices that ran out of time: ask the resolver to pick at
            // random (a no-op until ITS clock agrees).
            if (authority)
                foreach (var p in _server.State.Players)
                    if (p.HasPendingHandChoice && p.HandChoiceDeadlineUtc.HasValue && DateTime.UtcNow >= p.HandChoiceDeadlineUtc.Value)
                    {
                        _server.Submit(new ForceEndHandChoicesCommand());
                        break;
                    }

            // A shop/augment still in its short post-combat pause: count it down
            // in the phase bar, then open the screen the moment the pause ends.
            var slotType = _server.State.CurrentSlotType;
            if ((UsesShopScreen(slotType) || slotType == SlotType.Augment) && !_interludeShown)
            {
                // Opens once its pause is over AND the board has finished saying its
                // piece (the fight, "COMBAT", an event banner) — never over the top of it.
                if (IsInterludeOpen(_server.State)) { if (!_board.AnnouncementsBusy) Redraw(); }
                else if (!Animating) _board.TickInterludePause(_server.State);
            }

            if (UsesShopScreen(_server.State.CurrentSlotType))
            {
                _shop.TickCountdown(_server.State);
                var deadline = _server.State.ShopDeadlineUtc;
                if (authority && deadline.HasValue && DateTime.UtcNow >= deadline.Value)
                    _server.Submit(new ForceEndShopCommand());
            }

            if (_server.State.CurrentSlotType == SlotType.Augment)
            {
                _augment.TickCountdown(_server.State);
                var deadline = _server.State.AugmentDeadlineUtc;
                if (authority && deadline.HasValue && DateTime.UtcNow >= deadline.Value)
                    _server.Submit(new ForceEndAugmentCommand());
            }

            if (_server.State.CurrentSlotType == SlotType.Draft)
            {
                _draft.TickCountdown(_server.State);
                var deadline = _server.State.DraftDeadlineUtc;
                if (authority && deadline.HasValue && DateTime.UtcNow >= deadline.Value)
                    _server.Submit(new ForceEndDraftCommand());
            }

#if ENABLE_INPUT_SYSTEM
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (keyboard == null) return;
            bool endPhasePressed = keyboard.spaceKey.wasPressedThisFrame;
            bool playFirstPressed = keyboard.pKey.wasPressedThisFrame;
            bool ripPressed = keyboard.rKey.wasPressedThisFrame;
            bool keepPressed = keyboard.rightArrowKey.wasPressedThisFrame || keyboard.dKey.wasPressedThisFrame;
            bool cutPressed = keyboard.leftArrowKey.wasPressedThisFrame || keyboard.aKey.wasPressedThisFrame;
#else
            bool endPhasePressed = Input.GetKeyDown(KeyCode.Space);
            bool playFirstPressed = Input.GetKeyDown(KeyCode.P);
            bool ripPressed = Input.GetKeyDown(KeyCode.R);
            bool keepPressed = Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D);
            bool cutPressed = Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.A);
#endif

            // Typing in a text box (the dev panel's fields): Space/P are text, not shortcuts.
            var selected = UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject;
            if (selected != null && selected.GetComponent<UnityEngine.UI.InputField>() != null) return;

            // A sealed pack on screen: Space / R rip it open (the instant fallback to swiping).
            if ((endPhasePressed || ripPressed) && _shop != null && _shop.RipIfWaiting()) return;

            // The draft: → / D keep, ← / A cut (same as swiping the card).
            if (_server.State.CurrentSlotType == SlotType.Draft && _draft != null)
            {
                if (keepPressed) _draft.TryKeep();
                else if (cutPressed) _draft.TryCut();
                return;
            }

            if (endPhasePressed)
                EndPhase();

            if (playFirstPressed)
            {
                var player = _server.State.Players[ActingPlayerId];
                bool mainSlot = _server.State.IsMainActionSlot;

                // Main slots take guys, spell turns take spells — searching for
                // the wrong kind would only ever earn a rejection.
                var card = player.cardsInHand.Find(c =>
                    c.CurrentCost <= player.CurrentEnergy &&
                    (_db?.Get(c.DefinitionId) is SpellCardDefinition) != mainSlot);

                if (card == null)
                {
                    Debug.Log(mainSlot ? "no affordable guy in hand" : "no affordable spell in hand");
                }
                else if (mainSlot)
                {
                    PlayCard(card, 0);
                }
                else if (_db?.Get(card.DefinitionId) is SpellCardDefinition spell && spell.NeedsTarget)
                {
                    Debug.Log($"'{spell.DisplayName}' needs a target — drag it onto a guy or a hero.");
                }
                else
                {
                    CastSpell(card, targetCardInstanceId: -1, targetPlayerId: -1);
                }
            }
        }

        /// <summary>
        /// Pops "YOUR TURN" the moment your turn STARTS: your first action slot
        /// of a stretch (GameState.IsMainActionSlot — where goldgen/regen fire),
        /// once it goes live. Not between your own back-to-back slots, and not
        /// on your later spell slot (OP YOU YOU OP pops on the first YOU only;
        /// YOU OP OP YOU on the first YOU only) — the turn tracker shows those.
        /// Hot-seat, where "you" is whoever's up, it names the player instead.
        /// </summary>
        private void UpdateTurnPopup()
        {
            var state = _server.State;
            int live = state.CurrentSlotType == SlotType.Action && !state.IsNewTurnPending()
                ? state.ActivePlayerId : -1;
            if (live == _lastLiveTurnPlayer) return;
            _lastLiveTurnPlayer = live;
            if (live < 0 || !state.IsMainActionSlot) return;

            if (_actingPlayerId.HasValue)
            {
                if (live == _actingPlayerId.Value) _board.ShowTurnPopup("YOUR TURN");
            }
            else
            {
                _board.ShowTurnPopup($"PLAYER {live + 1}'S TURN");
            }
        }

        /// <summary>Before anything is torn down, so the goodbye still has a
        /// connection to travel on (OnDestroy covers a scene change).</summary>
        private void OnApplicationQuit() => TeardownNetworking();

        private void OnDestroy()
        {
            // Closing the game says goodbye, so the other player sees "left"
            // rather than a lost connection they'd wait to come back.
            TeardownNetworking();
            StopLanBrowser();
        }

        // ---------------------------------------------------------------
        // OUTPUT (reacting to the game)
        // ---------------------------------------------------------------

        /// <summary>
        /// Receives every event batch: surface rejections, then either hand the
        /// batch to the BoardAnimator (attacks, deaths, draws, plays... — it plays
        /// them out on the old board, redraws, then animates what arrived) or, for
        /// anything with nothing to show, brute-force redraw straight away.
        /// </summary>
        private void HandleEvents(List<GameEvent> events)
        {
            // Only while the board is what's on screen — not under an open shop/augment.
            bool animate = _board.Animator != null && !_interludeShown && BoardAnimator.IsWorthAnimating(events);

            foreach (var e in events)
            {
                switch (e)
                {
                    // Online both players receive every batch: the other one's rejected
                    // move is nothing to do with us.
                    case CommandRejectedEvent r when _actingPlayerId.HasValue && r.Command != null &&
                                                     r.Command.PlayerId == 1 - _actingPlayerId.Value:
                        break;
                    case CommandRejectedEvent r:
                        _board.ShowMessage(r.Reason);
                        if (r.Command is DevCommand) _dev?.ShowStatus(r.Reason);
                        Debug.LogWarning($"REJECTED: {r.Reason}");
                        break;
                    case DevActionEvent d:
                        _dev?.ShowStatus(d.Text);
                        Debug.Log($"DEV: {d.Text}");
                        break;
                    case GameEndedEvent g:
                        Debug.Log($"game over, winner: {g.WinnerId}");
                        break;
                    case EventTriggeredEvent ev when !animate:
                        // (Animated batches announce it themselves, in order, after the fight.)
                        _board.AnnounceMatchEvent(ev.EventId);   // queued: never over another announcement
                        break;
                }
            }

            // Combat resolves instantly inside an End Phase batch — without this
            // summary the only trace is numbers quietly changing. Animated, it's
            // written once the fight has played, not ahead of it.
            string combatSummary = null;
            if (events.OfType<SlotChangedEvent>().Any(s => s.SlotType == nameof(SlotType.Combat)))
            {
                int deaths = events.OfType<CardDiedEvent>().Count();
                int p0Hit = events.OfType<PlayerDamagedEvent>().Where(p => p.PlayerId == 0).Sum(p => p.Amount);
                int p1Hit = events.OfType<PlayerDamagedEvent>().Where(p => p.PlayerId == 1).Sum(p => p.Amount);
                combatSummary = $"COMBAT!  {deaths} guy(s) died  |  P0 hero took {p0Hit}  |  P1 hero took {p1Hit}";
            }

            if (animate)
            {
                // Shakes heroes itself, on the hit.
                _board.Animator.Enqueue(events, combatSummary == null ? null : () => _board.ShowMessage(combatSummary));
                return;
            }

            if (combatSummary != null) _board.ShowMessage(combatSummary);
            Redraw();

            // A hero that actually took damage this batch jolts its health readout.
            // (Blood Price and other life PAYMENTS emit PlayerLostHealthEvent, not
            // PlayerDamagedEvent, so they deliberately don't shake.)
            foreach (var dmg in events.OfType<PlayerDamagedEvent>())
                if (dmg.Amount > 0)
                    _board.ShakeHero(dmg.PlayerId);
        }

        /// <summary>Redraws every screen from state — or, while the board is
        /// playing an animation, once it finishes (the animation is showing the
        /// moment before, and a rebuild would cut it off).</summary>
        private void Redraw()
        {
            if (Animating)
            {
                _board.Animator.RequestRedraw();
                return;
            }
            RedrawNow();
        }

        private void RedrawNow()
        {
            if (_server?.State == null) return;
            _board.Redraw(_server.State, ActingPlayerId);
            _sacrifice?.MarkStale();   // its copies of the cards just went out of date

            // The shop/augment screens wait out GameState.InterludeOpensUtc, so the
            // board (and the combat that just resolved) stays up for a moment.
            bool interludeOpen = IsInterludeOpen(_server.State)
                                 && (_interludeShown || !_board.AnnouncementsBusy);   // see Update

            bool inShop = UsesShopScreen(_server.State.CurrentSlotType) && interludeOpen;
            _shop.SetVisible(inShop);
            if (inShop) _shop.Redraw(_server.State, ShopViewerId);

            bool inAugment = _server.State.CurrentSlotType == SlotType.Augment && interludeOpen;
            _augment.SetVisible(inAugment);
            if (inAugment) _augment.Redraw(_server.State, ShopViewerId);

            _interludeShown = inShop || inAugment;

            bool inDraft = _server.State.CurrentSlotType == SlotType.Draft;
            _draft.SetVisible(inDraft);
            if (inDraft) _draft.Redraw(_server.State, _actingPlayerId);
        }

        /// <summary>The shop screen also opens an event's free packs. The match only
        /// ever rests on the Event slot while there are some, so the slot alone says it.</summary>
        private static bool UsesShopScreen(SlotType slot) => slot == SlotType.Shop || slot == SlotType.Event;

        private static bool IsInterludeOpen(GameState state) =>
            !state.InterludeOpensUtc.HasValue || DateTime.UtcNow >= state.InterludeOpensUtc.Value;
    }
}
