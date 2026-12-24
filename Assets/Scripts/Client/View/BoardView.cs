using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Core.Heroes;
using Game.Core.Lanes;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The whole match screen, built from code so no scene/prefab hand-wiring is
    /// needed: phase banner, stat bar, 4 lane columns, the viewer's hand strip,
    /// an End Phase button, and a game-over overlay.
    ///
    /// Viewer-relative, not absolute-player-relative: whichever player is
    /// looking at this particular BoardView (viewerPlayerId, passed into every
    /// Redraw) always sees their own side near the bottom — closest to their
    /// hand, like they're "P1" — and the opponent's side far/top, regardless
    /// of which of the two actual player ids they are. Two online clients each
    /// get their own BoardView instance, so this is what makes both players
    /// see a normal, non-mirrored-feeling board instead of one of them staring
    /// at their own side upside-down at the top. In hot-seat, "you" is always
    /// whoever's turn it currently is, so the banner only ever says YOUR TURN.
    ///
    /// Pure view: it renders GameState and forwards clicks to GameController.
    /// Redraw() rebuilds the dynamic parts from scratch every event batch —
    /// wasteful and desync-proof, per the prototype philosophy.
    /// </summary>
    public class BoardView
    {
        const float CardW = 240f, CardH = 336f;      // CardView prefab native size

        // Sized so the whole board fits between the stat bar and the hand strip
        // without anything overlapping at the 1920x1080 reference resolution.
        // Hovering enlarges anything you actually need to read closely.
        const float SlotScale = 0.43f;
        const float HandScale = 0.62f;

        // The hand fan, tuned for a full hand of CommandResolver.MaxHandSize (9):
        // each card sits HandFanStep of a card-width after the last (~a quarter
        // overlapped), tilts HandFanDegrees per step from the middle, and drops
        // HandFanDrop * (steps from middle)^2 — so a full hand spans about
        // 1130px, tilts ±10° and dips 24px at the ends.
        const float HandFanStep = 0.78f;
        const float HandFanDegrees = 2.5f;
        const float HandFanDrop = 1.5f;

        const float PhaseBarH = 46f;
        const float StatBarH = 74f;
        const float LaneBannerH = 40f;

        // ---- palette -----------------------------------------------------
        // One place to retune the whole screen. Backgrounds are near-black and
        // desaturated so the cards (the only saturated thing on screen) read as
        // the foreground.
        static readonly Color BgColor = new Color(0.055f, 0.065f, 0.085f);
        static readonly Color BarColor = new Color(0.10f, 0.12f, 0.16f, 0.96f);
        static readonly Color LanePanelColor = new Color(1f, 1f, 1f, 0.035f);
        static readonly Color SlotEmptyColor = new Color(1f, 1f, 1f, 0.05f);

        static readonly Color TextBright = new Color(0.96f, 0.97f, 1f);
        static readonly Color TextDim = new Color(0.62f, 0.66f, 0.76f);

        static readonly Color AccentGold = new Color(1f, 0.82f, 0.35f);
        static readonly Color AccentRed = new Color(1f, 0.48f, 0.45f);
        static readonly Color AccentGreen = new Color(0.46f, 0.86f, 0.56f);
        static readonly Color AccentBlue = new Color(0.45f, 0.72f, 1f);

        // Side tint: cool = yours, warm = the opponent's, brighter mid-turn.
        static readonly Color YourSideColor = new Color(0.28f, 0.58f, 0.95f, 0.10f);
        static readonly Color YourSideActiveColor = new Color(0.35f, 0.70f, 1f, 0.24f);
        static readonly Color OpponentSideColor = new Color(0.88f, 0.36f, 0.32f, 0.10f);
        static readonly Color OpponentSideActiveColor = new Color(0.95f, 0.42f, 0.38f, 0.24f);

        static readonly Color PhaseYourTurnColor = new Color(0.17f, 0.52f, 0.31f, 0.98f);
        static readonly Color PhaseOpponentTurnColor = new Color(0.30f, 0.32f, 0.38f, 0.98f);
        static readonly Color PhaseNeutralColor = new Color(0.42f, 0.34f, 0.14f, 0.98f);

        static readonly Color DropPreviewColor = new Color(1f, 0.95f, 0.4f, 0.35f);
        // Yellow = a legal target (shown on all of them while aiming); green =
        // the one the spell is currently over and can hit; red = hovering
        // something it can't hit.
        static readonly Color ValidTargetColor = new Color(1f, 0.9f, 0.3f, 1f);
        static readonly Color HoverValidColor = new Color(0.35f, 1f, 0.45f, 1f);
        static readonly Color HoverInvalidColor = new Color(1f, 0.35f, 0.32f, 1f);

        static readonly Color LaneEffectColor = new Color(0.38f, 0.30f, 0.62f, 0.85f);
        static readonly Color LanePlainColor = new Color(1f, 1f, 1f, 0.07f);

        // ---- hero corner panels -----------------------------------------
        const float HeroPanelW = 150f;
        const float PortraitSize = 108f;
        const float HealthTextH = 40f;     // the red HP number at the bottom of the panel
        const float HeroPanelH = 201f + HealthTextH;
        const float HeroPanelInset = 20f;  // from the side of the screen

        // ---- energy (easily changeable) ---------------------------------
        // Yours fills the corner between your hero panel and the hand; a full
        // 9-card hand starts about 395 px in, so it never reaches the orb.
        const float EnergyOrbSize = 170f;
        const float OpponentOrbSize = 84f;
        static readonly Color HealthNumberColor = new Color(1f, 0.28f, 0.26f);

        GameController _controller;
        CardDatabase _db;
        CardSkinLibrary _skins;

        Image _phaseBarImage;
        Text _phaseLabel;
        Text _rotationLabel;
        Text _messageLabel;
        // Corner hero readouts (portrait + names + health battery + energy/gold):
        // [0] = you (bottom-left), [1] = opponent (top-right). The drop targets and
        // highlights the spell-targeting code uses now live on each portrait.
        readonly HeroPanelRefs[] _heroPanels = new HeroPanelRefs[2];
        readonly HeroDropTarget[] _heroDropTargets = new HeroDropTarget[2];
        readonly GameObject[] _heroHighlights = new GameObject[2];
        Button _endPhaseButton;
        Image _endPhaseImage;
        Text _endPhaseLabel;
        Text _pingLabel;
        int _pingShown = -1;

        // [lane, screenRow, slot] -> the slot's own rect (background tint lives
        // here) plus its layered children: _cardHolders is what RedrawSublane
        // clears/spawns the CardView into, so rebuilding it never clobbers the
        // drop-preview or valid-target overlays sitting alongside it.
        // screenRow 0 = near/bottom (the viewer's own side), 1 = far/top.
        RectTransform[,,] _slotContainers;
        RectTransform[,,] _cardHolders;
        Image[,,] _dropPreviewOverlays;
        GameObject[,,] _targetHighlights;

        Image[] _laneBanners;
        Text[] _laneNameLabels;
        Text[] _laneDescLabels;

        Image _activeDropPreview;
        bool _targetsShown;
        CardInstance _draggedSpell;   // the spell currently being aimed, for hover valid/invalid coloring

        GameState _lastState;
        int _lastViewerPlayerId;
        RectTransform _handRoot;

        // For BoardAnimator: the CardView on screen for each instance id (board
        // and hand kept apart, since a mid-drag redraw skips the hand), a layer
        // above the board for flying cards / numbers, and a switch that holds
        // clicks while an animation plays.
        readonly Dictionary<int, RectTransform> _boardViews = new Dictionary<int, RectTransform>();
        readonly Dictionary<int, RectTransform> _handViews = new Dictionary<int, RectTransform>();
        RectTransform _fxLayer;
        CanvasGroup _inputGroup;
        BoardAnimator _animator;
        public BoardAnimator Animator => _animator;

        // The hand-choice prompt (discard / put on top / put on the bottom): the
        // board dims, and a pulsing plate above the hand says exactly what to do.
        GameObject _choiceDim;
        GameObject _choicePlate;
        GameObject _choiceOutline;
        Text _choiceTitle;
        Text _choiceDetail;
        Text _choiceTimer;
        Color _choiceColor;
        readonly List<int> _handOrder = new List<int>();   // CardInstance ids, the player's own drag-reorder preference
        bool _handDragInProgress;
        GameObject _gameOverOverlay;
        Text _gameOverLabel;
        Button _gameOverRoomButton, _gameOverMenuButton;
        GameObject _canvasRoot;
        RectTransform _canvasRect;

        // Hovering any card — in hand or deployed in a lane — floats an
        // enlarged copy plus a reticle. Same layer the shop uses.
        readonly CardPreviewLayer _preview = new CardPreviewLayer();

        // Hovering a lane's plate blows its rules text up to a readable size.
        GameObject _laneTooltip;
        RectTransform _laneTooltipRect;
        Text _laneTooltipName;
        Text _laneTooltipDesc;

        // Match-event announcement: a centered plate that holds, then fades out
        // on its own (ticked from GameController.Update). Never blocks clicks.
        const float EventBannerHoldSeconds = 2.5f;
        const float EventBannerFadeSeconds = 0.75f;
        GameObject _eventBanner;
        CanvasGroup _eventBannerGroup;
        Text _eventBannerTitle;
        Text _eventBannerDesc;
        float _eventBannerShownAt;

        // Opponent's hand: card backs fanned along the top edge, tucked under the
        // phase bar (Arena / Hearthstone style), plus a count.
        const float OpponentHandScale = 0.36f;
        RectTransform _opponentHandRoot;
        Text _opponentHandCount;

        // Draw piles: a little stack of card backs per player with a count badge,
        // next to each hero panel. [0] = you, [1] = opponent (same as _heroPanels).
        const float DeckPileScale = 0.42f;
        class DeckPileRefs
        {
            public RectTransform Root;
            public RectTransform Top;   // where a card drawn or put back meets the stack
            public readonly List<Image> Layers = new List<Image>();
            public Text Count;
            public GameObject Empty;
        }
        readonly DeckPileRefs[] _deckPiles = new DeckPileRefs[2];

        // End Phase glows and breathes while it's your turn to press it.
        Image _endPhaseGlow;
        bool _endPhaseLive;

        // The turn box (PvZ Heroes-style: a YOURS / THEIRS card that flips as the
        // turn changes hands), sitting on the End Phase button.
        readonly TurnTrackerView _turnTracker = new TurnTrackerView();

        // "YOUR TURN" popup: same hold-then-fade plate idea, shorter and louder.
        const float TurnPopupHoldSeconds = 1.0f;
        const float TurnPopupFadeSeconds = 0.5f;
        GameObject _turnPopup;
        CanvasGroup _turnPopupGroup;
        Text _turnPopupLabel;
        float _turnPopupShownAt;

        // "OPPONENT IS SEARCHING THEIR DECK..." — a pulsing violet plate under their
        // hand for as long as they're picking a tutored card, so the wait is explained.
        static readonly Color SearchingColor = new Color(0.78f, 0.5f, 1f);
        GameObject _opponentStatus;
        GameObject _opponentStatusOutline;
        Text _opponentStatusLabel;

        // Augments: a small chip top-left ("AUGMENTS · YOU 2 · OPP 1"). Hovering it
        // drops down a fixed-size box listing both players' augments, which
        // scrolls once there are more than fit. Stays open while the pointer is
        // over the chip or the box (so you can scroll it). Sizes easily changeable.
        const float AugmentChipW = 300f, AugmentChipH = 34f;
        const float AugmentBoxW = 380f, AugmentBoxH = 300f;
        const float AugmentHoverGrace = 0.15f;   // seconds the box survives the pointer leaving
        Text _augmentChipLabel;
        GameObject _augmentBox;
        RectTransform _augmentContent;
        string _augmentListKey;   // what's listed now, so the box only rebuilds when it changes
        // Rubble Master: click catchers over the enemy's (far-row) slots, [lane, slot].
        GameObject[,] _enemySlotPickers;
        bool _enemyPlacementShown;

        bool _overAugmentChip, _overAugmentBox;
        float _augmentHoverLostAt = -1f;

        // ------------------------------------------------------------------
        // Build (once)
        // ------------------------------------------------------------------

        public void Build(GameController controller, CardDatabase db, CardSkinLibrary skins,
                          int laneCount, int slotsPerSide)
        {
            _controller = controller;
            _db = db;
            _skins = skins;
            _slotContainers = new RectTransform[laneCount, 2, slotsPerSide];
            _cardHolders = new RectTransform[laneCount, 2, slotsPerSide];
            _dropPreviewOverlays = new Image[laneCount, 2, slotsPerSide];
            _targetHighlights = new GameObject[laneCount, 2, slotsPerSide];
            _enemySlotPickers = new GameObject[laneCount, slotsPerSide];
            _laneBanners = new Image[laneCount];
            _laneNameLabels = new Text[laneCount];
            _laneDescLabels = new Text[laneCount];

            var canvasGo = new GameObject("BoardCanvas",
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            _canvasRoot = canvasGo;
            _canvasRect = (RectTransform)canvasGo.transform;
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            EnsureEventSystem();

            // The table: a lit felt with a vignette (flat colour if the art is missing).
            var bg = AddRect(canvasGo.transform, "Background", Vector2.zero, Vector2.one);
            var bgImage = bg.gameObject.AddComponent<Image>();
            bgImage.sprite = UiSprites.Load("fx/board_bg");
            bgImage.color = bgImage.sprite != null ? Color.white : BgColor;

            // Before the phase bar, so the bar covers the tops of the opponent's
            // cards — their hand peeks out from under the top edge, Arena-style.
            BuildOpponentHand(canvasGo.transform);
            BuildPhaseBar(canvasGo.transform);
            BuildStatBar(canvasGo.transform);
            BuildDeckPiles(canvasGo.transform);
            BuildLanes(canvasGo.transform, laneCount, slotsPerSide);
            BuildHandStrip(canvasGo.transform);
            BuildEndPhaseButton(canvasGo.transform);
            _turnTracker.Build(canvasGo.transform, new Vector2(-28f, 28f + 74f + 12f));   // flush with End Phase, just above it
            BuildLaneTooltip(canvasGo.transform);
            BuildEventBanner(canvasGo.transform);
            BuildTurnPopup(canvasGo.transform);
            BuildOpponentStatus(canvasGo.transform);
            BuildAugmentList(canvasGo.transform);
            BuildTutorPicker(canvasGo.transform);   // under the preview, so its cards still enlarge on hover
            _fxLayer = AddRect(canvasGo.transform, "Fx", Vector2.zero, Vector2.one);   // flying cards, damage numbers
            _preview.Build(canvasGo.transform, _db, _skins);   // above the board, below game-over
            BuildGameOverOverlay(canvasGo.transform);          // last = drawn on top

            _inputGroup = canvasGo.AddComponent<CanvasGroup>();
            _animator = canvasGo.AddComponent<BoardAnimator>();
            _animator.Init(this);
        }

        static void EnsureEventSystem()
        {
            if (Object.FindAnyObjectByType<UnityEngine.EventSystems.EventSystem>() != null) return;
#if ENABLE_INPUT_SYSTEM
            // Project uses the new Input System: the legacy StandaloneInputModule
            // would refuse to run (and buttons would ignore every click).
            new GameObject("EventSystem",
                typeof(UnityEngine.EventSystems.EventSystem),
                typeof(UnityEngine.InputSystem.UI.InputSystemUIInputModule));
#else
            new GameObject("EventSystem",
                typeof(UnityEngine.EventSystems.EventSystem),
                typeof(UnityEngine.EventSystems.StandaloneInputModule));
#endif
        }

        /// <summary>The color-coded banner flush against the very top: whose
        /// turn it is, from this viewer's perspective — the single clearest
        /// thing a player needs at a glance.</summary>
        void BuildPhaseBar(Transform canvas)
        {
            var bar = AddRect(canvas, "PhaseBar", new Vector2(0, 1), new Vector2(1, 1));
            bar.pivot = new Vector2(0.5f, 1);
            bar.sizeDelta = new Vector2(0, PhaseBarH);
            _phaseBarImage = bar.gameObject.AddComponent<Image>();

            // A soft shadow under the bar, so it reads as sitting over the table
            // (and over the tops of the opponent's cards).
            var shadow = AddRect(bar, "Shadow", new Vector2(0, 0), new Vector2(1, 0));
            shadow.pivot = new Vector2(0.5f, 1);
            shadow.sizeDelta = new Vector2(0, 10f);
            var shadowImage = shadow.gameObject.AddComponent<Image>();
            shadowImage.color = new Color(0f, 0f, 0f, 0.35f);
            shadowImage.raycastTarget = false;

            _phaseLabel = AddLabel(bar, "PhaseText", Vector2.zero, Vector2.one, 24, TextAnchor.MiddleCenter);
            _phaseLabel.fontStyle = FontStyle.Bold;

            _rotationLabel = AddLabel(bar, "Rotation", new Vector2(1, 0), new Vector2(1, 1), 15, TextAnchor.MiddleRight);
            var rotRect = (RectTransform)_rotationLabel.transform;
            rotRect.pivot = new Vector2(1, 0.5f);
            rotRect.sizeDelta = new Vector2(340, 0);   // room for "ROTATION n · ENDS WITH X"
            rotRect.anchoredPosition = new Vector2(-20, 0);

            // Menu: a quiet button at the bar's left end — the way out of a match
            // (GameController asks to confirm, and online tells the other player).
            UiKit.Button(bar, "MenuButton", "MENU", new Color(1f, 1f, 1f, 0.14f), new Vector2(0f, 0.5f),
                         new Vector2(12f, 0f), new Vector2(92f, 32f), () => _controller.OnMenuClicked(), 15, 10f);
            _pingLabel = UiKit.Label(bar, "Ping", "", 13, UiKit.InkDim, new Vector2(0f, 0.5f), new Vector2(112f, 0f),
                                     new Vector2(70f, 24f), TextAnchor.MiddleLeft);
        }

        void BuildStatBar(Transform canvas)
        {
            var bar = AddRect(canvas, "StatBar", new Vector2(0, 1), new Vector2(1, 1));
            bar.pivot = new Vector2(0.5f, 1);
            bar.anchoredPosition = new Vector2(0, -PhaseBarH);
            bar.sizeDelta = new Vector2(0, StatBarH);
            // Left open (no fill) so the opponent's hand of card backs shows
            // through, hanging down from under the phase bar.

            // Player readouts live in the corners: you bottom-left, opponent
            // top-right. Each portrait carries the hero drop target + highlight
            // the spell-targeting code lights up.
            _heroPanels[0] = BuildHeroPanel(canvas, "YouHeroPanel",
                anchor: new Vector2(0f, 0f), pivot: new Vector2(0f, 0f),
                offset: new Vector2(HeroPanelInset, 200f));
            _heroPanels[1] = BuildHeroPanel(canvas, "OpponentHeroPanel",
                anchor: new Vector2(1f, 1f), pivot: new Vector2(1f, 1f),
                offset: new Vector2(-HeroPanelInset, -(PhaseBarH + StatBarH + 14f)));

            // Each orb is centred on its own hero panel, just below it.
            float orbX = HeroPanelInset + HeroPanelW * 0.5f;
            _heroPanels[0].Energy = EnergyOrb.Create(canvas, "YouEnergy", new Vector2(0f, 0f),
                new Vector2(orbX, 100f), EnergyOrbSize);
            _heroPanels[1].Energy = EnergyOrb.Create(canvas, "OpponentEnergy", new Vector2(1f, 1f),
                new Vector2(-orbX, -(PhaseBarH + StatBarH + 14f + HeroPanelH + 10f + OpponentOrbSize * 0.5f)),
                OpponentOrbSize);

            for (int i = 0; i < 2; i++)
            {
                _heroDropTargets[i] = _heroPanels[i].DropTarget;
                _heroHighlights[i] = _heroPanels[i].Highlight;
            }

            _messageLabel = AddLabel(canvas, "Message", new Vector2(0.15f, 1), new Vector2(0.85f, 1),
                                     18, TextAnchor.MiddleCenter);
            var msgRect = (RectTransform)_messageLabel.transform;
            msgRect.pivot = new Vector2(0.5f, 1);
            msgRect.anchoredPosition = new Vector2(0, -(PhaseBarH + StatBarH + 6f));
            msgRect.sizeDelta = new Vector2(0, 28);
            _messageLabel.color = AccentGold;
        }

        void BuildLanes(Transform canvas, int laneCount, int slotsPerSide)
        {
            float slotW = CardW * SlotScale, slotH = CardH * SlotScale;
            float colW = slotW + 64f;
            float rowSpacing = 5f;
            float colH = slotsPerSide * 2 * slotH + LaneBannerH + rowSpacing * (slotsPerSide * 2) + 12f;

            // Centred in the band left between the stat bar and the hand strip.
            float bandTop = 1080f - (PhaseBarH + StatBarH + 40f);
            float bandBottom = CardH * HandScale + 26f;
            float bandCenter = (bandTop + bandBottom) * 0.5f;

            var lanesRoot = AddRect(canvas, "Lanes",
                new Vector2(0.5f, bandCenter / 1080f), new Vector2(0.5f, bandCenter / 1080f));
            lanesRoot.sizeDelta = new Vector2(laneCount * colW + (laneCount - 1) * 16f, colH);

            var row = lanesRoot.gameObject.AddComponent<HorizontalLayoutGroup>();
            row.spacing = 16f;
            row.childAlignment = TextAnchor.MiddleCenter;
            row.childControlWidth = false;
            row.childControlHeight = false;
            row.childForceExpandWidth = false;
            row.childForceExpandHeight = false;

            for (int lane = 0; lane < laneCount; lane++)
            {
                var col = new GameObject($"Lane{lane}", typeof(RectTransform), typeof(Image), typeof(LaneDropTarget));
                var colRect = (RectTransform)col.transform;
                colRect.SetParent(lanesRoot, false);
                colRect.sizeDelta = new Vector2(colW, colH);
                UiSprites.MakeRounded(col.GetComponent<Image>(), LanePanelColor);
                col.GetComponent<LaneDropTarget>().LaneIndex = lane;

                var stack = col.AddComponent<VerticalLayoutGroup>();
                stack.padding = new RectOffset(0, 0, 6, 6);
                stack.spacing = rowSpacing;
                stack.childAlignment = TextAnchor.MiddleCenter;
                stack.childControlWidth = false;
                stack.childControlHeight = false;
                stack.childForceExpandWidth = false;
                stack.childForceExpandHeight = false;

                // Far row (top of screen, opponent's side once Redraw assigns
                // it): back slot first so its front slot faces the middle.
                for (int slot = slotsPerSide - 1; slot >= 0; slot--)
                {
                    _slotContainers[lane, 1, slot] = AddSlot(colRect, $"Far_Slot{slot}", slotW, slotH, lane, slot,
                        out _cardHolders[lane, 1, slot], out _dropPreviewOverlays[lane, 1, slot],
                        out _targetHighlights[lane, 1, slot]);
                    _enemySlotPickers[lane, slot] = AddEnemySlotPicker(_slotContainers[lane, 1, slot], lane, slot);
                }

                AddLaneBanner(colRect, colW - 14f, LaneBannerH, lane);

                // Near row (bottom of screen, the viewer's own side): front
                // slot faces the middle.
                for (int slot = 0; slot < slotsPerSide; slot++)
                    _slotContainers[lane, 0, slot] = AddSlot(colRect, $"Near_Slot{slot}", slotW, slotH, lane, slot,
                        out _cardHolders[lane, 0, slot], out _dropPreviewOverlays[lane, 0, slot],
                        out _targetHighlights[lane, 0, slot]);
            }
        }

        /// <summary>A transparent but raycastable zone over one player's stat
        /// readout — where a spell aimed at a hero gets dropped, and what lights
        /// up when such a spell is being dragged.</summary>
        static HeroDropTarget AddHeroDropZone(Transform parent, string name,
                                              Vector2 anchorMin, Vector2 anchorMax, out GameObject highlight)
        {
            var rect = AddRect(parent, name, anchorMin, anchorMax);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = new Color(0, 0, 0, 0f);
            image.raycastTarget = true;   // invisible, but still catches the drop

            highlight = AddOutline(rect, "ValidTarget", 3f, ValidTargetColor, inset: 6f);
            highlight.SetActive(false);

            return rect.gameObject.AddComponent<HeroDropTarget>();
        }

        /// <summary>
        /// The lane's "location" plate, dividing the two sides: effect name over
        /// its rules text. Deliberately small — hovering it pops the full text
        /// up at a readable size (see BuildLaneTooltip), so the resting state
        /// can stay quiet and out of the way.
        /// </summary>
        void AddLaneBanner(Transform column, float w, float h, int laneIndex)
        {
            var rect = AddRect(column, "LaneBanner", Vector2.zero, Vector2.zero);
            rect.sizeDelta = new Vector2(w, h);
            _laneBanners[laneIndex] = rect.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(_laneBanners[laneIndex], LanePlainColor, 1.4f);

            var layout = rect.gameObject.AddComponent<LayoutElement>();
            layout.preferredWidth = w;
            layout.preferredHeight = h;

            var hover = rect.gameObject.AddComponent<LaneHoverTarget>();
            hover.LaneIndex = laneIndex;
            hover.HoverEnter = ShowLaneTooltip;
            hover.HoverExit = HideLaneTooltip;

            _laneNameLabels[laneIndex] = AddLabel(rect, "LaneName",
                new Vector2(0, 0.48f), new Vector2(1, 1f), 12, TextAnchor.LowerCenter);
            _laneNameLabels[laneIndex].fontStyle = FontStyle.Bold;

            _laneDescLabels[laneIndex] = AddLabel(rect, "LaneDesc",
                new Vector2(0, 0f), new Vector2(1, 0.48f), 10, TextAnchor.UpperCenter);
            // Rules text is the one board label that must wrap rather than run
            // off the side of its lane.
            _laneDescLabels[laneIndex].horizontalOverflow = HorizontalWrapMode.Wrap;
            _laneDescLabels[laneIndex].color = TextDim;
        }

        /// <summary>
        /// A slot is layered: the slot rect itself (background tint +
        /// SlotDropTarget for precise front/back drop targeting), a "CardHolder"
        /// child that RedrawSublane clears and respawns the CardView into, and
        /// two overlay siblings — the drop preview and the valid-spell-target
        /// outline. CardHolder exists so rebuilding it each redraw never touches
        /// the overlays beside it.
        /// </summary>
        RectTransform AddSlot(Transform parent, string name, float w, float h, int laneIndex, int slotIndex,
                              out RectTransform cardHolder, out Image dropPreviewOverlay, out GameObject targetHighlight)
        {
            var slot = AddRect(parent, name, Vector2.zero, Vector2.zero);
            slot.sizeDelta = new Vector2(w, h);
            var img = slot.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(img, SlotEmptyColor, 1.6f);   // tighter corners for the small wells
            img.raycastTarget = true;   // the precise drop target itself — see SlotDropTarget
            var le = slot.gameObject.AddComponent<LayoutElement>();
            le.preferredWidth = w;
            le.preferredHeight = h;

            var dropTarget = slot.gameObject.AddComponent<SlotDropTarget>();
            dropTarget.LaneIndex = laneIndex;
            dropTarget.SlotIndex = slotIndex;

            cardHolder = AddRect(slot, "CardHolder", Vector2.zero, Vector2.one);

            var overlayRect = AddRect(slot, "DropPreview", Vector2.zero, Vector2.one);
            dropPreviewOverlay = overlayRect.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(dropPreviewOverlay, DropPreviewColor, 1.6f);
            dropPreviewOverlay.raycastTarget = false;
            overlayRect.gameObject.SetActive(false);

            targetHighlight = AddOutline(slot, "ValidTarget", 3f, ValidTargetColor, inset: 2f);
            targetHighlight.SetActive(false);

            return slot;
        }

        /// <summary>A click catcher over one far-row (enemy) slot, live only while
        /// the viewer owes an enemy-board placement (Rubble Master) and the slot is
        /// empty — see RedrawEnemyPlacement. A soft gold fill so the legal slots glow.</summary>
        GameObject AddEnemySlotPicker(RectTransform slot, int laneIndex, int slotIndex)
        {
            var rect = AddRect(slot, "EnemySlotPicker", Vector2.zero, Vector2.one);
            var image = rect.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(image, new Color(AccentGold.r, AccentGold.g, AccentGold.b, 0.22f), 1.6f);
            image.raycastTarget = true;
            rect.gameObject.AddComponent<Button>().onClick.AddListener(
                () => _controller.ChooseEnemySlot(laneIndex, slotIndex));
            rect.gameObject.SetActive(false);
            return rect.gameObject;
        }

        void BuildHandStrip(Transform canvas)
        {
            float h = CardH * HandScale + 16;

            var backing = AddRect(canvas, "HandBacking", new Vector2(0, 0), new Vector2(1, 0));
            backing.pivot = new Vector2(0.5f, 0);
            backing.sizeDelta = new Vector2(0, h + 14);
            backing.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.03f);

            BuildChoicePrompt(canvas, h);

            _handRoot = AddRect(canvas, "Hand", new Vector2(0.5f, 0), new Vector2(0.5f, 0));
            _handRoot.pivot = new Vector2(0.5f, 0);
            _handRoot.anchoredPosition = new Vector2(0, 10);
            _handRoot.sizeDelta = new Vector2(1500, h);

            var row = _handRoot.gameObject.AddComponent<HorizontalLayoutGroup>();
            row.spacing = 12f;
            row.childAlignment = TextAnchor.LowerCenter;
            row.childControlWidth = false;
            row.childControlHeight = false;
            row.childForceExpandWidth = false;
            row.childForceExpandHeight = false;
        }

        void BuildEndPhaseButton(Transform canvas)
        {
            // Glow first, so it sits behind the button.
            var glow = AddRect(canvas, "EndPhaseGlow", new Vector2(1, 0), new Vector2(1, 0));
            glow.pivot = new Vector2(0.5f, 0.5f);
            glow.anchoredPosition = new Vector2(-28 - 120, 28 + 37);
            glow.sizeDelta = new Vector2(340, 170);
            _endPhaseGlow = glow.gameObject.AddComponent<Image>();
            _endPhaseGlow.sprite = UiSprites.Glow;
            _endPhaseGlow.raycastTarget = false;
            _endPhaseGlow.enabled = false;

            var rect = AddRect(canvas, "EndPhase", new Vector2(1, 0), new Vector2(1, 0));
            rect.pivot = new Vector2(1, 0);
            rect.anchoredPosition = new Vector2(-28, 28);
            rect.sizeDelta = new Vector2(240, 74);

            _endPhaseImage = rect.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(_endPhaseImage, Color.white, 0.6f);
            _endPhaseButton = rect.gameObject.AddComponent<Button>();
            _endPhaseButton.onClick.AddListener(() => _controller.EndPhase());

            _endPhaseLabel = AddLabel(rect, "Label", Vector2.zero, Vector2.one, 24, TextAnchor.MiddleCenter);
            _endPhaseLabel.text = "END PHASE";
            _endPhaseLabel.fontStyle = FontStyle.Bold;
        }

        /// <summary>
        /// The hand-choice prompt. A dim layer over the board (built before the
        /// hand, so the hand stays bright above it — click-through, it's only a
        /// spotlight) and a plate just above the hand: a big colour-coded title,
        /// what happens to the card, how many are left, and that nothing else can
        /// be done until you choose. Its outline pulses (TickAmbient).
        /// </summary>
        void BuildChoicePrompt(Transform canvas, float handH)
        {
            var dim = AddRect(canvas, "ChoiceDim", Vector2.zero, Vector2.one);
            var dimImage = dim.gameObject.AddComponent<Image>();
            dimImage.color = new Color(0f, 0f, 0f, 0.5f);
            dimImage.raycastTarget = false;
            _choiceDim = dim.gameObject;
            _choiceDim.SetActive(false);

            var plate = AddRect(canvas, "ChoicePrompt", new Vector2(0.5f, 0), new Vector2(0.5f, 0));
            plate.pivot = new Vector2(0.5f, 0);
            plate.anchoredPosition = new Vector2(0, handH + 34);
            plate.sizeDelta = new Vector2(900, 106);
            var plateImage = plate.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(plateImage, new Color(0.06f, 0.07f, 0.11f, 0.97f));
            plateImage.raycastTarget = false;
            _choiceOutline = AddOutline(plate, "Edge", 3f, Color.white, inset: 0f);

            _choiceTitle = AddLabel(plate, "Title", new Vector2(0, 0.48f), new Vector2(1, 1), 30, TextAnchor.MiddleCenter);
            _choiceTitle.fontStyle = FontStyle.Bold;
            // The 15 s countdown, top-right of the plate (ticked in TickAmbient).
            _choiceTimer = AddLabel(plate, "Timer", new Vector2(0.86f, 0.5f), new Vector2(0.99f, 1f), 26, TextAnchor.MiddleCenter);
            _choiceTimer.fontStyle = FontStyle.Bold;

            _choiceDetail = AddLabel(plate, "Detail", new Vector2(0.03f, 0.06f), new Vector2(0.97f, 0.5f), 17, TextAnchor.MiddleCenter);
            _choiceDetail.color = TextBright;
            _choiceDetail.horizontalOverflow = HorizontalWrapMode.Wrap;

            _choicePlate = plate.gameObject;
            _choicePlate.SetActive(false);
        }

        /// <summary>Shows/hides the prompt for what the viewer owes right now.</summary>
        void RedrawChoicePrompt(Player player)
        {
            string kind = player.NextHandChoice;
            bool on = kind != null;
            // Placing rubble on the enemy's side: the plate, but no dim — the board
            // IS where the choice is made.
            bool placing = !on && player.PendingEnemyPlacements.Count > 0;
            _choiceDim.SetActive(on);
            _choicePlate.SetActive(on || placing);
            if (placing)
            {
                int owed = player.PendingEnemyPlacements.Count;
                string name = _db?.Get(player.PendingEnemyPlacements[0])?.DisplayName ?? "CARD";
                _choiceColor = AccentGold;
                _choiceTitle.text = $"PUT A {name.ToUpperInvariant()} ON THE ENEMY'S SIDE";
                _choiceDetail.text = $"Click a glowing empty slot on the enemy's side — it fights for them from now on.  ({owed} to go)" +
                                     "\n<color=#A0A8B8>You can't play cards or end your turn until you place it.</color>";
                _choiceDetail.supportRichText = true;
                _choiceTitle.color = _choiceColor;
                SetOutlineColor(_choiceOutline, _choiceColor);
                return;
            }
            if (!on) return;

            int left = player.NextHandChoiceCount;
            string cards = left == 1 ? "1 card" : $"{left} cards";
            switch (kind)
            {
                case "discard":
                    _choiceColor = AccentRed;
                    _choiceTitle.text = "DISCARD A CARD";
                    _choiceDetail.text = $"Click a card in your hand to discard it — it's gone for good.  ({cards} to go)";
                    break;
                case "top":
                    _choiceColor = AccentGold;
                    _choiceTitle.text = "PUT A CARD ON TOP OF YOUR DECK";
                    _choiceDetail.text = $"Click a card in your hand — it becomes your very next draw.  ({cards} to go)";
                    break;
                default:
                    _choiceColor = AccentBlue;
                    _choiceTitle.text = "PUT A CARD ON THE BOTTOM OF YOUR DECK";
                    _choiceDetail.text = $"Click a card in your hand — it goes under your whole deck.  ({cards} to go)";
                    break;
            }
            _choiceDetail.text += "\n<color=#A0A8B8>You can't play cards or end your turn until you choose — " +
                                  "when the timer runs out, a random card is chosen.</color>";
            _choiceDetail.supportRichText = true;
            _choiceTitle.color = _choiceColor;
            SetOutlineColor(_choiceOutline, _choiceColor);
        }

        // ------------------------------------------------------------------
        // Tutor picker ("search your deck for a card")
        // ------------------------------------------------------------------

        GameObject _tutorRoot;
        RectTransform _tutorGrid;
        Text _tutorTitle;
        const float TutorCardScale = 0.55f;

        /// <summary>A full-screen picker over the board: the viewer's deck as a
        /// scrollable grid, click a card to take it. It blocks the board on purpose
        /// — the choice has to be made before anything else (the resolver agrees).</summary>
        void BuildTutorPicker(Transform canvas)
        {
            var root = AddRect(canvas, "TutorPicker", Vector2.zero, Vector2.one);
            root.gameObject.AddComponent<Image>().color = new Color(0.02f, 0.03f, 0.05f, 0.9f);
            _tutorRoot = root.gameObject;

            _tutorTitle = AddLabel(root, "Title", new Vector2(0, 0.84f), new Vector2(1, 0.96f), 40, TextAnchor.MiddleCenter);
            _tutorTitle.fontStyle = FontStyle.Bold;
            _tutorTitle.color = AccentGold;
            _tutorTitle.supportRichText = true;

            var area = AddRect(root, "Area", new Vector2(0.06f, 0.06f), new Vector2(0.94f, 0.83f));
            var areaImage = area.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(areaImage, new Color(1f, 1f, 1f, 0.04f));

            var scrollGo = new GameObject("Scroll", typeof(RectTransform), typeof(ScrollRect), typeof(RectMask2D));
            var scrollRect = (RectTransform)scrollGo.transform;
            scrollRect.SetParent(area, false);
            scrollRect.anchorMin = Vector2.zero;
            scrollRect.anchorMax = Vector2.one;
            scrollRect.offsetMin = scrollRect.offsetMax = Vector2.zero;

            var gridGo = new GameObject("Content", typeof(RectTransform), typeof(GridLayoutGroup), typeof(ContentSizeFitter));
            _tutorGrid = (RectTransform)gridGo.transform;
            _tutorGrid.SetParent(scrollRect, false);
            _tutorGrid.anchorMin = new Vector2(0, 1);
            _tutorGrid.anchorMax = new Vector2(1, 1);
            _tutorGrid.pivot = new Vector2(0.5f, 1);
            _tutorGrid.offsetMin = _tutorGrid.offsetMax = Vector2.zero;
            var grid = gridGo.GetComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(CardW * TutorCardScale, CardH * TutorCardScale);
            grid.spacing = new Vector2(18, 18);
            grid.padding = new RectOffset(20, 20, 20, 20);
            grid.childAlignment = TextAnchor.UpperCenter;
            gridGo.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var scroll = scrollGo.GetComponent<ScrollRect>();
            scroll.content = _tutorGrid;
            scroll.horizontal = false;

            _tutorRoot.SetActive(false);
        }

        /// <summary>Shows the picker while the viewer owes tutor picks. The deck is
        /// listed sorted by cost then name — never in draw order, which would give
        /// away what's coming.</summary>
        void RedrawTutorPicker(Player player)
        {
            bool on = player.PendingTutors > 0;
            bool wasOn = _tutorRoot.activeSelf;
            _tutorRoot.SetActive(on);
            if (!on) return;

            _tutorTitle.text = "SEARCH YOUR DECK\n<size=20><color=#C8CCD8>Pick a card to put into your hand — " +
                               $"your deck is shuffled afterwards ({player.PendingTutors} to pick)</color></size>";
            if (wasOn && _tutorGrid.childCount == player.Deck.Count) return;   // same deck: keep scroll position

            ClearChildren(_tutorGrid);
            foreach (var card in player.Deck
                         .OrderBy(c => c.CurrentCost)
                         .ThenBy(c => _db?.Get(c.DefinitionId)?.DisplayName ?? c.DefinitionId))
            {
                var cell = new GameObject("Card", typeof(RectTransform), typeof(Image), typeof(Button));
                var rect = (RectTransform)cell.transform;
                rect.SetParent(_tutorGrid, false);
                UiSprites.MakeRounded(cell.GetComponent<Image>(), new Color(1f, 0.82f, 0.35f, 0.18f), 1.4f);
                var picked = card;
                cell.GetComponent<Button>().onClick.AddListener(() => _controller.ChooseTutorCard(picked));
                _preview.Attach(cell, card);

                var view = CardViewFactory.Spawn(card, rect, _db, _skins);
                if (view != null) PlaceCardView(view, TutorCardScale * 0.95f);
            }
        }

        /// <summary>The hand halo colour for a pending choice kind.</summary>
        static Color ChoiceHaloColor(string kind) => kind switch
        {
            "discard" => new Color(1f, 0.35f, 0.30f, 0.85f),
            "top" => new Color(1f, 0.80f, 0.30f, 0.85f),
            _ => new Color(0.45f, 0.72f, 1f, 0.85f),
        };

        /// <summary>The opponent's hand: an anchor along the top edge that
        /// RedrawOpponentHand fills with fanned card backs.</summary>
        void BuildOpponentHand(Transform canvas)
        {
            _opponentHandRoot = AddRect(canvas, "OpponentHand", new Vector2(0.5f, 1), new Vector2(0.5f, 1));
            _opponentHandRoot.pivot = new Vector2(0.5f, 1);
            // Top ~45% of each card hides under the phase bar.
            _opponentHandRoot.anchoredPosition = new Vector2(0, -(PhaseBarH - CardH * OpponentHandScale * 0.45f));
            _opponentHandRoot.sizeDelta = new Vector2(900, CardH * OpponentHandScale);

            _opponentHandCount = AddLabel(canvas, "OpponentHandCount", new Vector2(0.5f, 1), new Vector2(0.5f, 1),
                                          15, TextAnchor.MiddleLeft);
            var countRect = (RectTransform)_opponentHandCount.transform;
            countRect.pivot = new Vector2(0f, 1f);
            countRect.sizeDelta = new Vector2(120, 24);
            _opponentHandCount.color = TextDim;
            _opponentHandCount.fontStyle = FontStyle.Bold;
        }

        void BuildDeckPiles(Transform canvas)
        {
            float gap = HeroPanelW + 36f;
            _deckPiles[0] = BuildDeckPile(canvas, "YourDeck", new Vector2(0, 0), new Vector2(0, 0), new Vector2(gap, 262f));
            _deckPiles[1] = BuildDeckPile(canvas, "OpponentDeck", new Vector2(1, 1), new Vector2(1, 1),
                                          new Vector2(-gap, -(PhaseBarH + StatBarH + 14f)));
        }

        /// <summary>A small stack of card backs (offset layers give it depth)
        /// with a count badge and a DECK label, like the library in Arena.</summary>
        DeckPileRefs BuildDeckPile(Transform canvas, string name, Vector2 anchor, Vector2 pivot, Vector2 offset)
        {
            var refs = new DeckPileRefs();
            float w = CardW * DeckPileScale, h = CardH * DeckPileScale;

            var root = AddRect(canvas, name, anchor, anchor);
            root.pivot = pivot;
            root.anchoredPosition = offset;
            root.sizeDelta = new Vector2(w + 8f, h + 40f);
            refs.Root = root;

            // An outline slot that shows when the pile is empty.
            var empty = AddRect(root, "Empty", new Vector2(0, 0), new Vector2(0, 0));
            empty.pivot = Vector2.zero;
            empty.anchoredPosition = new Vector2(0f, 26f);
            empty.sizeDelta = new Vector2(w, h);
            AddOutline(empty, "Outline", 2f, new Color(1f, 1f, 1f, 0.18f), inset: 0f);
            var emptyLabel = AddLabel(empty, "Text", Vector2.zero, Vector2.one, 14, TextAnchor.MiddleCenter);
            emptyLabel.text = "EMPTY";
            emptyLabel.color = TextDim;
            refs.Empty = empty.gameObject;
            refs.Top = AddRect(root, "TopPoint", new Vector2(0, 0), new Vector2(0, 0));
            refs.Top.anchoredPosition = new Vector2(w * 0.5f + 5f, 26f + h * 0.5f + 5f);

            for (int i = 0; i < 4; i++)
            {
                var layer = AddRect(root, $"Layer{i}", new Vector2(0, 0), new Vector2(0, 0));
                layer.pivot = Vector2.zero;
                layer.anchoredPosition = new Vector2(i * 2.5f, 26f + i * 2.5f);
                layer.sizeDelta = new Vector2(w, h);
                var image = layer.gameObject.AddComponent<Image>();
                image.sprite = UiSprites.CardBack;
                image.color = image.sprite != null ? Color.white : new Color(0.12f, 0.14f, 0.24f);
                image.raycastTarget = false;
                refs.Layers.Add(image);
            }

            // Count badge over the bottom of the stack, label underneath.
            var badge = AddRect(root, "Badge", new Vector2(0.5f, 0), new Vector2(0.5f, 0));
            badge.anchoredPosition = new Vector2(0f, 36f);
            badge.sizeDelta = new Vector2(54f, 34f);
            var badgeImage = badge.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(badgeImage, new Color(0.05f, 0.06f, 0.09f, 0.92f), 1.2f);
            badgeImage.raycastTarget = false;
            refs.Count = AddLabel(badge, "Count", Vector2.zero, Vector2.one, 22, TextAnchor.MiddleCenter);
            refs.Count.fontStyle = FontStyle.Bold;

            var label = AddLabel(root, "Label", new Vector2(0, 0), new Vector2(1, 0), 13, TextAnchor.MiddleCenter);
            ((RectTransform)label.transform).pivot = new Vector2(0.5f, 0);
            ((RectTransform)label.transform).sizeDelta = new Vector2(0, 22);
            label.text = "DECK";
            label.color = TextDim;
            label.fontStyle = FontStyle.Bold;

            return refs;
        }

        void RedrawDeckPile(DeckPileRefs refs, int count)
        {
            // More cards, taller stack: 1 layer for a nearly empty deck, up to 4.
            int layers = count <= 0 ? 0 : Mathf.Clamp(1 + count / 4, 1, refs.Layers.Count);
            for (int i = 0; i < refs.Layers.Count; i++)
            {
                refs.Layers[i].gameObject.SetActive(i < layers);
                // Top of the stack bright, each card under it a shade darker.
                if (refs.Layers[i].sprite != null)
                    refs.Layers[i].color = Color.Lerp(Color.black, Color.white, 1f - 0.15f * (layers - 1 - i));
            }
            refs.Empty.SetActive(count <= 0);
            refs.Count.text = count.ToString();
            refs.Count.color = count <= 2 ? AccentRed : TextBright;
        }

        /// <summary>The opponent's hand as fanned card backs — the whole hand
        /// mirrored, as if they're holding it across the table from you.</summary>
        void RedrawOpponentHand(Player opponent)
        {
            ClearChildren(_opponentHandRoot);
            int n = opponent.cardsInHand.Count;
            float w = CardW * OpponentHandScale, h = CardH * OpponentHandScale;
            // Same fan as your own hand (HandFan*), mirrored and scaled down.
            float step = w * HandFanStep;
            float drop = HandFanDrop * (OpponentHandScale / HandScale);
            float mid = (n - 1) * 0.5f;

            for (int i = 0; i < n; i++)
            {
                float off = i - mid;
                var rect = AddRect(_opponentHandRoot, "Back", new Vector2(0.5f, 1), new Vector2(0.5f, 1));
                rect.pivot = new Vector2(0.5f, 0.5f);   // spin around the middle, so 180° keeps it in place
                rect.sizeDelta = new Vector2(w, h);
                // Mirror of your own fan: outer cards ride higher and tilt the other way.
                rect.anchoredPosition = new Vector2(off * step, -h * 0.5f + off * off * drop);
                rect.localRotation = Quaternion.Euler(0f, 0f, off * HandFanDegrees + 180f);
                var image = rect.gameObject.AddComponent<Image>();
                image.sprite = UiSprites.CardBack;
                image.color = image.sprite != null ? Color.white : new Color(0.12f, 0.14f, 0.24f);
                image.raycastTarget = false;
            }

            var countRect = (RectTransform)_opponentHandCount.transform;
            countRect.anchoredPosition = new Vector2(Mathf.Max(80f, mid * step + w * 0.5f + 14f), -(PhaseBarH + 8f));
            string choosing = opponent.NextHandChoice switch
            {
                "discard" => "  ·  CHOOSING A DISCARD...",
                "top" => "  ·  CHOOSING A CARD FOR THEIR DECK TOP...",
                "bottom" => "  ·  CHOOSING A CARD FOR THEIR DECK BOTTOM...",
                _ => opponent.PendingTutors > 0 ? "  ·  SEARCHING THEIR DECK..."
                   : opponent.PendingEnemyPlacements.Count > 0 ? "  ·  PLACING RUBBLE ON YOUR SIDE..." : "",
            };
            _opponentHandCount.text = (n == 1 ? "1 CARD" : $"{n} CARDS") + choosing;
            _opponentHandCount.color = choosing.Length > 0 ? AccentGold : TextDim;
            ((RectTransform)_opponentHandCount.transform).sizeDelta = new Vector2(choosing.Length > 0 ? 560 : 120, 24);
        }

        /// <summary>Per frame: the End Phase glow breathes while it's live.</summary>
        public void TickAmbient()
        {
            // The hand-choice plate's outline pulses so it can't be missed.
            if (_choicePlate != null && _choicePlate.activeSelf)
            {
                var edge = _choiceColor;
                edge.a = 0.55f + 0.45f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 4f));
                SetOutlineColor(_choiceOutline, edge);

                // The countdown: red for the last 5 seconds.
                var deadline = _lastState?.Players[_lastViewerPlayerId].HandChoiceDeadlineUtc;
                if (deadline.HasValue)
                {
                    double left = System.Math.Max(0, (deadline.Value - System.DateTime.UtcNow).TotalSeconds);
                    _choiceTimer.text = $"{System.Math.Ceiling(left):0}s";
                    _choiceTimer.color = left <= 5 ? AccentRed : TextBright;
                }
                else _choiceTimer.text = "";
            }

            // The augment box: open while hovering the chip or the box, with a short grace.
            if (_augmentBox != null)
            {
                bool over = _overAugmentChip || _overAugmentBox;
                if (over) _augmentHoverLostAt = -1f;
                else if (_augmentHoverLostAt < 0f) _augmentHoverLostAt = Time.unscaledTime;
                bool show = over || (_augmentHoverLostAt >= 0f && Time.unscaledTime - _augmentHoverLostAt < AugmentHoverGrace);
                if (_augmentBox.activeSelf != show) _augmentBox.SetActive(show);
            }

            // The opponent-is-searching plate breathes, like the choice plate.
            if (_opponentStatus != null && _opponentStatus.activeSelf)
            {
                var edge = SearchingColor;
                edge.a = 0.45f + 0.55f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 4f));
                SetOutlineColor(_opponentStatusOutline, edge);
            }

            // Combat parked on a post-combat choice: keep the phase bar's countdown live.
            if (_lastState != null && _lastState.AwaitingChoicesAfterCombat)
            {
                string waiting = CombatChoiceText(_lastState);
                if (waiting != null) _phaseLabel.text = waiting;
            }

            _turnTracker.Tick();

            if (_endPhaseGlow == null) return;
            _endPhaseGlow.enabled = _endPhaseLive;
            if (!_endPhaseLive) return;
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 3.2f);
            var c = AccentBlue;
            c.a = 0.35f + 0.35f * pulse;
            _endPhaseGlow.color = c;
            _endPhaseGlow.rectTransform.localScale = Vector3.one * (0.95f + 0.1f * pulse);
        }

        /// <summary>The floating panel a hovered lane plate blows up into —
        /// the same words, at a size you can actually read.</summary>
        void BuildLaneTooltip(Transform canvas)
        {
            _laneTooltip = new GameObject("LaneTooltip", typeof(RectTransform), typeof(Image));
            _laneTooltipRect = (RectTransform)_laneTooltip.transform;
            _laneTooltipRect.SetParent(canvas, false);
            _laneTooltipRect.anchorMin = _laneTooltipRect.anchorMax = new Vector2(0.5f, 0.5f);
            _laneTooltipRect.pivot = new Vector2(0.5f, 0.5f);
            _laneTooltipRect.sizeDelta = new Vector2(340, 132);
            _laneTooltip.GetComponent<Image>().color = new Color(0.07f, 0.08f, 0.12f, 0.98f);
            _laneTooltip.GetComponent<Image>().raycastTarget = false;

            AddOutline(_laneTooltipRect, "Edge", 2f, LaneEffectColor, inset: 0f);

            _laneTooltipName = AddLabel(_laneTooltipRect, "Name",
                new Vector2(0, 0.58f), new Vector2(1, 1f), 24, TextAnchor.MiddleCenter);
            _laneTooltipName.fontStyle = FontStyle.Bold;
            _laneTooltipName.color = AccentGold;

            _laneTooltipDesc = AddLabel(_laneTooltipRect, "Desc",
                new Vector2(0.06f, 0f), new Vector2(0.94f, 0.58f), 17, TextAnchor.UpperCenter);
            _laneTooltipDesc.horizontalOverflow = HorizontalWrapMode.Wrap;

            _laneTooltip.SetActive(false);
        }

        /// <summary>The plate a match event announces itself on. Built hidden;
        /// ShowEventBanner fills it in and reveals it.</summary>
        void BuildEventBanner(Transform canvas)
        {
            _eventBanner = new GameObject("EventBanner", typeof(RectTransform), typeof(Image), typeof(CanvasGroup));
            var rect = (RectTransform)_eventBanner.transform;
            rect.SetParent(canvas, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.56f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(640, 172);

            var bg = _eventBanner.GetComponent<Image>();
            bg.color = new Color(0.07f, 0.08f, 0.12f, 0.97f);
            bg.raycastTarget = false;

            _eventBannerGroup = _eventBanner.GetComponent<CanvasGroup>();
            _eventBannerGroup.blocksRaycasts = false;   // the board stays playable underneath
            _eventBannerGroup.interactable = false;

            AddOutline(rect, "Edge", 2f, AccentGold, inset: 0f);

            var kicker = AddLabel(rect, "Kicker", new Vector2(0, 0.74f), new Vector2(1, 0.95f), 15, TextAnchor.MiddleCenter);
            kicker.text = "EVENT";
            kicker.color = TextDim;
            kicker.fontStyle = FontStyle.Bold;

            _eventBannerTitle = AddLabel(rect, "Title", new Vector2(0, 0.42f), new Vector2(1, 0.76f), 36, TextAnchor.MiddleCenter);
            _eventBannerTitle.fontStyle = FontStyle.Bold;
            _eventBannerTitle.color = AccentGold;

            _eventBannerDesc = AddLabel(rect, "Desc", new Vector2(0.05f, 0.08f), new Vector2(0.95f, 0.42f), 19, TextAnchor.MiddleCenter);
            _eventBannerDesc.color = TextBright;
            _eventBannerDesc.horizontalOverflow = HorizontalWrapMode.Wrap;

            _eventBanner.SetActive(false);
        }

        /// <summary>The "YOUR TURN" plate. Built hidden; ShowTurnPopup reveals it.</summary>
        void BuildTurnPopup(Transform canvas)
        {
            _turnPopup = new GameObject("TurnPopup", typeof(RectTransform), typeof(Image), typeof(CanvasGroup));
            var rect = (RectTransform)_turnPopup.transform;
            rect.SetParent(canvas, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(520, 110);

            var bg = _turnPopup.GetComponent<Image>();
            bg.color = new Color(0.07f, 0.08f, 0.12f, 0.95f);
            bg.raycastTarget = false;

            _turnPopupGroup = _turnPopup.GetComponent<CanvasGroup>();
            _turnPopupGroup.blocksRaycasts = false;   // the board stays playable underneath
            _turnPopupGroup.interactable = false;

            AddOutline(rect, "Edge", 3f, AccentGreen, inset: 0f);

            _turnPopupLabel = AddLabel(rect, "Text", Vector2.zero, Vector2.one, 48, TextAnchor.MiddleCenter);
            _turnPopupLabel.fontStyle = FontStyle.Bold;
            _turnPopupLabel.color = AccentGreen;

            _turnPopup.SetActive(false);
        }

        /// <summary>The opponent-is-searching plate. Built hidden; Redraw shows it while they owe a tutor pick.</summary>
        void BuildOpponentStatus(Transform canvas)
        {
            var rect = AddRect(canvas, "OpponentStatus", new Vector2(0.5f, 1), new Vector2(0.5f, 1));
            rect.pivot = new Vector2(0.5f, 1);
            rect.anchoredPosition = new Vector2(0, -(PhaseBarH + StatBarH + 40f));
            rect.sizeDelta = new Vector2(640, 54);
            var bg = rect.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(bg, new Color(0.07f, 0.06f, 0.12f, 0.95f));
            bg.raycastTarget = false;
            _opponentStatusOutline = AddOutline(rect, "Edge", 3f, SearchingColor, inset: 0f);

            _opponentStatusLabel = AddLabel(rect, "Text", Vector2.zero, Vector2.one, 22, TextAnchor.MiddleCenter);
            _opponentStatusLabel.fontStyle = FontStyle.Bold;
            _opponentStatusLabel.color = SearchingColor;

            _opponentStatus = rect.gameObject;
            _opponentStatus.SetActive(false);
        }

        void RedrawOpponentStatus(Player opponent)
        {
            bool searching = opponent.PendingTutors > 0;
            bool placing = opponent.PendingEnemyPlacements.Count > 0;
            _opponentStatus.SetActive(searching || placing);
            if (searching)
                _opponentStatusLabel.text = $"OPPONENT (P{opponent.Id + 1}) IS SEARCHING THEIR DECK FOR A CARD...";
            else if (placing)
                _opponentStatusLabel.text = $"OPPONENT (P{opponent.Id + 1}) IS PUTTING A " +
                    $"{(_db?.Get(opponent.PendingEnemyPlacements[0])?.DisplayName ?? "CARD").ToUpperInvariant()} ON YOUR SIDE...";
        }

        /// <summary>While the viewer owes an enemy-board placement (Rubble Master),
        /// every EMPTY enemy slot glows gold and takes the click. Only touches the
        /// far-row outlines when a placement is (or just was) owed, so it never
        /// stomps on a spell drag's target outlines.</summary>
        void RedrawEnemyPlacement(GameState state, int viewerPlayerId)
        {
            bool owed = state.Players[viewerPlayerId].PendingEnemyPlacements.Count > 0;
            if (!owed && !_enemyPlacementShown) return;
            _enemyPlacementShown = owed;

            int enemyId = 1 - viewerPlayerId;
            for (int lane = 0; lane < state.Lanes.Length && lane < _enemySlotPickers.GetLength(0); lane++)
            {
                var side = state.Lanes[lane].SublaneOf(enemyId);
                for (int slot = 0; slot < side.Slots.Length && slot < _enemySlotPickers.GetLength(1); slot++)
                {
                    bool pickable = owed && side.Slots[slot] == null;
                    _enemySlotPickers[lane, slot]?.SetActive(pickable);
                    var highlight = _targetHighlights[lane, 1, slot];
                    if (highlight == null) continue;
                    highlight.SetActive(pickable);
                    if (pickable) SetOutlineColor(highlight, AccentGold);
                }
            }
        }

        /// <summary>The augment chip + its hover box (hidden until hovered; see TickAmbient).</summary>
        void BuildAugmentList(Transform canvas)
        {
            float top = -(PhaseBarH + 10f);

            var chip = AddRect(canvas, "AugmentChip", new Vector2(0, 1), new Vector2(0, 1));
            chip.pivot = new Vector2(0, 1);
            chip.anchoredPosition = new Vector2(20f, top);
            chip.sizeDelta = new Vector2(AugmentChipW, AugmentChipH);
            var chipImage = chip.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(chipImage, new Color(0.08f, 0.09f, 0.14f, 0.92f), 1.4f);
            chipImage.raycastTarget = true;   // the hover target
            AddOutline(chip, "Edge", 2f, new Color(1f, 1f, 1f, 0.12f), inset: 0f);
            _augmentChipLabel = AddLabel(chip, "Label", Vector2.zero, Vector2.one, 15, TextAnchor.MiddleCenter);
            _augmentChipLabel.fontStyle = FontStyle.Bold;
            _augmentChipLabel.color = TextDim;
            var chipHover = chip.gameObject.AddComponent<PointerHoverRelay>();
            chipHover.Enter = () => _overAugmentChip = true;
            chipHover.Exit = () => _overAugmentChip = false;

            // The box hangs right under the chip (touching it, so moving the pointer
            // down into it never closes it).
            var box = AddRect(canvas, "AugmentBox", new Vector2(0, 1), new Vector2(0, 1));
            box.pivot = new Vector2(0, 1);
            box.anchoredPosition = new Vector2(20f, top - AugmentChipH + 2f);
            box.sizeDelta = new Vector2(AugmentBoxW, AugmentBoxH);
            var boxImage = box.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(boxImage, new Color(0.06f, 0.07f, 0.11f, 0.97f), 1.4f);
            boxImage.raycastTarget = true;
            AddOutline(box, "Edge", 2f, AccentGold * new Color(1f, 1f, 1f, 0.6f), inset: 0f);
            var boxHover = box.gameObject.AddComponent<PointerHoverRelay>();
            boxHover.Enter = () => _overAugmentBox = true;
            boxHover.Exit = () => _overAugmentBox = false;

            // Scroll area (RectMask2D clips; see ShopView on why not Mask).
            var scrollGo = new GameObject("Scroll", typeof(RectTransform), typeof(Image), typeof(ScrollRect), typeof(RectMask2D));
            var scrollRect = (RectTransform)scrollGo.transform;
            scrollRect.SetParent(box, false);
            scrollRect.anchorMin = Vector2.zero;
            scrollRect.anchorMax = Vector2.one;
            scrollRect.offsetMin = new Vector2(10f, 10f);
            scrollRect.offsetMax = new Vector2(-10f, -10f);
            scrollGo.GetComponent<Image>().color = Color.clear;   // invisible, but catches the scroll wheel

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            _augmentContent = (RectTransform)content.transform;
            _augmentContent.SetParent(scrollRect, false);
            _augmentContent.anchorMin = new Vector2(0, 1);
            _augmentContent.anchorMax = new Vector2(1, 1);
            _augmentContent.pivot = new Vector2(0.5f, 1);
            _augmentContent.offsetMin = _augmentContent.offsetMax = Vector2.zero;
            var col = content.GetComponent<VerticalLayoutGroup>();
            col.spacing = 6f;
            col.childControlWidth = true;
            col.childControlHeight = true;
            col.childForceExpandWidth = true;
            col.childForceExpandHeight = false;
            content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var scroll = scrollGo.GetComponent<ScrollRect>();
            scroll.content = _augmentContent;
            scroll.viewport = scrollRect;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 30f;

            _augmentBox = box.gameObject;
            _augmentBox.SetActive(false);
        }

        /// <summary>The chip's counts, and (only when they change) the box's two lists.</summary>
        void RedrawAugmentList(GameState state, int viewerPlayerId)
        {
            var you = state.Players[viewerPlayerId];
            var opponent = state.Players[1 - viewerPlayerId];
            _augmentChipLabel.text = $"AUGMENTS  ·  YOU {you.Augments.Count}  ·  OPP {opponent.Augments.Count}";

            string key = viewerPlayerId + "|" + string.Join(",", you.Augments) + "|" + string.Join(",", opponent.Augments);
            if (key == _augmentListKey) return;
            _augmentListKey = key;

            ClearChildren(_augmentContent);
            AddAugmentSection($"YOU (P{you.Id + 1})", you, AccentBlue);
            AddAugmentSection($"OPPONENT (P{opponent.Id + 1})", opponent, AccentRed);
        }

        void AddAugmentSection(string title, Player player, Color titleColor)
        {
            var header = AddLabel(_augmentContent, "Header", Vector2.zero, Vector2.one, 15, TextAnchor.MiddleLeft);
            header.text = title;
            header.color = titleColor;
            header.fontStyle = FontStyle.Bold;

            if (player.Augments.Count == 0)
            {
                var none = AddLabel(_augmentContent, "None", Vector2.zero, Vector2.one, 14, TextAnchor.MiddleLeft);
                none.text = "   none yet";
                none.color = TextDim;
                return;
            }

            foreach (var augmentId in player.Augments)
            {
                var def = AugmentCatalogRuntime.Get(augmentId);
                string name = def?.DisplayName ?? augmentId;
                string color = Hex(def != null ? CardPalette.OfRarity(def.Rarity) : TextBright);
                var entry = AddLabel(_augmentContent, "Augment", Vector2.zero, Vector2.one, 14, TextAnchor.UpperLeft);
                entry.horizontalOverflow = HorizontalWrapMode.Wrap;
                entry.text = $"<b><color=#{color}>{name.ToUpperInvariant()}</color></b>\n" +
                             $"<color=#{Hex(TextDim)}>{def?.Description ?? ""}</color>";
            }
        }

        void BuildGameOverOverlay(Transform canvas)
        {
            _gameOverOverlay = new GameObject("GameOver", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)_gameOverOverlay.transform;
            rect.SetParent(canvas, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            _gameOverOverlay.GetComponent<Image>().color = new Color(0.02f, 0.03f, 0.05f, 0.86f);  // blocks clicks

            _gameOverLabel = AddLabel(rect, "Result", new Vector2(0, 0.5f), new Vector2(1, 0.75f),
                                      68, TextAnchor.MiddleCenter);
            _gameOverLabel.fontStyle = FontStyle.Bold;

            // Online: Back to Room (a rematch with the same opponent) or Leave.
            // Local: just Main Menu. RedrawGameOver arranges them.
            _gameOverRoomButton = UiKit.Button(rect, "BackToRoomButton", "Back to Room", UiKit.Go,
                new Vector2(0.5f, 0.38f), new Vector2(-160f, 0f), new Vector2(280f, 72f),
                () => _controller.OnBackToRoomClicked(), 26);
            _gameOverMenuButton = UiKit.Button(rect, "MainMenuButton", "Main Menu", UiKit.Go,
                new Vector2(0.5f, 0.38f), Vector2.zero, new Vector2(280f, 72f),
                () => _controller.ReturnToMainMenu(), 26);
            ((RectTransform)_gameOverRoomButton.transform).pivot = new Vector2(0.5f, 0.5f);
            ((RectTransform)_gameOverMenuButton.transform).pivot = new Vector2(0.5f, 0.5f);

            _gameOverOverlay.SetActive(false);
        }

        public bool Visible => _canvasRoot != null && _canvasRoot.activeSelf;

        /// <summary>Shows/hides the whole board canvas — used when backing out
        /// of an online match to the main menu, where the board would
        /// otherwise still be sitting behind the lobby screen.</summary>
        public void SetVisible(bool visible)
        {
            if (!visible) _animator.Cancel();   // before the canvas (and its coroutines) switch off
            _canvasRoot.SetActive(visible);
            if (!visible)
            {
                _preview.Hide();
                HideLaneTooltip();
                ClearSpellTargets();
                _eventBanner.SetActive(false);
                _turnPopup.SetActive(false);
                _announcements.Clear();
                _preview.Unpin();
            }
        }

        // ------------------------------------------------------------------
        // Redraw (every event batch)
        // ------------------------------------------------------------------

        /// <param name="viewerPlayerId">Whose eyes this BoardView is rendering
        /// for: the local hot-seat active player (so "you" always means
        /// whoever's turn it is — the banner will say YOUR TURN for them, never
        /// OPPONENT'S TURN, since hot-seat has no separate fixed viewer), or
        /// (online) this client's fixed player id. Drives which hand is shown,
        /// which side of the board is "near" (yours) vs "far" (opponent's),
        /// the you/opponent labeling, the phase banner, and the End Phase
        /// button's enabled state.</param>
        public void Redraw(GameState state, int viewerPlayerId)
        {
            // Hot-seat handover: a pinned hand card belongs to the player who just
            // left the screen, and the other one must not read it.
            if (viewerPlayerId != _lastViewerPlayerId) _preview.Unpin();

            _lastState = state;
            _lastViewerPlayerId = viewerPlayerId;
            ClearDropPreview();   // slots are about to be rebuilt/retinted from scratch
            _preview.Hide();      // whatever it was anchored to is about to change

            // Mid-drag the highlights describe the card still in the player's
            // hand, so they must survive a redraw the opponent triggered.
            if (!_handDragInProgress) ClearSpellTargets();

            int opponentId = 1 - viewerPlayerId;
            // Nobody's turn has started while the post-combat beat plays out.
            bool turnLive = state.CurrentSlotType == SlotType.Action && !state.IsNewTurnPending();
            bool viewerActive = turnLive && state.ActivePlayerId == viewerPlayerId;
            bool opponentActive = turnLive && state.ActivePlayerId == opponentId;

            Color yourTint = viewerActive ? YourSideActiveColor : YourSideColor;
            Color opponentTint = opponentActive ? OpponentSideActiveColor : OpponentSideColor;

            _boardViews.Clear();
            for (int lane = 0; lane < state.Lanes.Length; lane++)
            {
                RedrawSublane(state.Lanes[lane].SublaneOf(viewerPlayerId), lane, screenRow: 0, yourTint);
                RedrawSublane(state.Lanes[lane].SublaneOf(opponentId), lane, screenRow: 1, opponentTint);
            }

            RedrawEnemyPlacement(state, viewerPlayerId);
            RedrawLaneBanners(state);
            RedrawHand(state, viewerPlayerId);
            RedrawTutorPicker(state.Players[viewerPlayerId]);
            RedrawLabels(state, viewerPlayerId, viewerActive, opponentActive);
            _turnTracker.Redraw(state, viewerPlayerId);
            RedrawGameOver(state, viewerPlayerId);

            _endPhaseButton.interactable = viewerActive;
            _endPhaseImage.color = viewerActive
                ? new Color(0.22f, 0.45f, 0.78f)
                : new Color(0.18f, 0.20f, 0.25f);
            _endPhaseLabel.color = viewerActive ? TextBright : TextDim;
            _endPhaseLive = viewerActive;
            if (_sending) ShowEndPhaseSending();
            FadeSendingCard();

            RedrawOpponentHand(state.Players[opponentId]);
            RedrawOpponentStatus(state.Players[opponentId]);
            RedrawAugmentList(state, viewerPlayerId);
            RedrawDeckPile(_deckPiles[0], state.Players[viewerPlayerId].Deck.Count);
            RedrawDeckPile(_deckPiles[1], state.Players[opponentId].Deck.Count);
        }

        /// <summary>
        /// Called every frame a hand card is dragged over a lane, previewing
        /// exactly where PlayCard(forPlayerId's card, laneIndex, slotIndex)
        /// would land: requestedSlot's own front(0)/back(1) slot if it's
        /// empty, or (requestedSlot -1, meaning "somewhere in this lane, not a
        /// specific tile") the closest empty one — the same resolution
        /// Sublane.ResolveSlot/CardZones.TryPlaceInLane use server-side, so
        /// the preview can never show something the drop won't actually do.
        /// Always forPlayerId's own row, never the opponent's, regardless of
        /// whether the pointer is over the near (yours) or far (opponent's)
        /// half of the lane column, since that's the only place it could land.
        /// </summary>
        public void ShowDropPreview(int laneIndex, int requestedSlot, int forPlayerId)
        {
            ClearDropPreview();
            if (_lastState == null || laneIndex < 0 || laneIndex >= _lastState.Lanes.Length) return;

            var sublane = _lastState.Lanes[laneIndex].SublaneOf(forPlayerId);
            int slot = sublane.ResolveSlot(requestedSlot);
            if (slot < 0) return;   // requested slot taken, or the lane's full — nowhere to preview

            int screenRow = forPlayerId == _lastViewerPlayerId ? 0 : 1;
            var overlay = _dropPreviewOverlays[laneIndex, screenRow, slot];
            if (overlay == null) return;

            overlay.gameObject.SetActive(true);
            _activeDropPreview = overlay;
        }

        public void ClearDropPreview()
        {
            if (_activeDropPreview != null) _activeDropPreview.gameObject.SetActive(false);
            _activeDropPreview = null;
        }

        // ------------------------------------------------------------------
        // Spell targeting
        // ------------------------------------------------------------------

        /// <summary>
        /// Outlines everything a spell being dragged is actually allowed to hit,
        /// so "deal 2 damage to anything" shows its legal targets instead of
        /// making the player guess and eat a rejection. Mirrors the resolver's
        /// own rules (CommandResolver.TryResolveSpellTarget); the server still
        /// re-validates, this only saves the player a wasted drag.
        /// </summary>
        public void ShowValidSpellTargets(CardInstance spellCard)
        {
            ClearSpellTargets();
            if (_lastState == null || spellCard == null) return;
            if (!(_db?.Get(spellCard.DefinitionId) is SpellCardDefinition def) || !def.NeedsTarget) return;

            _draggedSpell = spellCard;
            _targetsShown = true;
            PaintBaseTargets(def);
        }

        /// <summary>Outlines every legal target in yellow and hides the rest —
        /// the resting state each frame, before the hovered one is recolored.</summary>
        void PaintBaseTargets(SpellCardDefinition def)
        {
            int casterId = _draggedSpell.OwnerId;

            for (int lane = 0; lane < _lastState.Lanes.Length && lane < _targetHighlights.GetLength(0); lane++)
            {
                for (int screenRow = 0; screenRow < 2; screenRow++)
                {
                    int ownerId = screenRow == 0 ? _lastViewerPlayerId : 1 - _lastViewerPlayerId;
                    var sublane = _lastState.Lanes[lane].SublaneOf(ownerId);

                    for (int slot = 0; slot < sublane.Slots.Length && slot < _targetHighlights.GetLength(2); slot++)
                    {
                        var highlight = _targetHighlights[lane, screenRow, slot];
                        if (highlight == null) continue;

                        var card = sublane.Slots[slot];
                        bool valid = card != null && card.CurrentHealth > 0
                                     && (def.Target != SpellTarget.FriendlyGuy || card.OwnerId == casterId)
                                     && (!def.Destroy || def.CanDestroy(card));   // too big for a limited destroy
                        highlight.SetActive(valid);
                        if (valid) SetOutlineColor(highlight, ValidTargetColor);
                    }
                }
            }

            // Only "anything" reaches past the guys to the heroes themselves.
            bool heroesValid = def.Target == SpellTarget.AnyCharacter;
            foreach (var highlight in _heroHighlights)
            {
                if (highlight == null) continue;
                highlight.SetActive(heroesValid);
                if (heroesValid) SetOutlineColor(highlight, ValidTargetColor);
            }
        }

        /// <summary>
        /// Recolors whatever the dragged spell is currently over: green if it's a
        /// legal hit, red if not — so aiming at an illegal target reads as a
        /// refusal before the drop. Called every frame of a spell drag.
        /// </summary>
        public void UpdateSpellHover(int hoveredCardId, int hoveredHeroPlayerId)
        {
            if (!_targetsShown || _draggedSpell == null || _lastState == null) return;
            if (!(_db?.Get(_draggedSpell.DefinitionId) is SpellCardDefinition def) || !def.NeedsTarget) return;

            PaintBaseTargets(def);   // reset last frame's hover coloring first

            if (hoveredHeroPlayerId >= 0)
            {
                int panel = hoveredHeroPlayerId == _lastViewerPlayerId ? 0 : 1;
                var hl = _heroHighlights[panel];
                if (hl == null) return;
                hl.SetActive(true);
                SetOutlineColor(hl, def.Target == SpellTarget.AnyCharacter ? HoverValidColor : HoverInvalidColor);
            }
            else if (hoveredCardId >= 0 && FindCardCell(hoveredCardId, out int lane, out int row, out int slot))
            {
                var hl = _targetHighlights[lane, row, slot];
                if (hl == null) return;

                int ownerId = row == 0 ? _lastViewerPlayerId : 1 - _lastViewerPlayerId;
                var card = _lastState.Lanes[lane].SublaneOf(ownerId).Slots[slot];
                bool valid = card != null && card.CurrentHealth > 0
                             && (def.Target != SpellTarget.FriendlyGuy || card.OwnerId == _draggedSpell.OwnerId)
                             && (!def.Destroy || def.CanDestroy(card));

                hl.SetActive(true);
                SetOutlineColor(hl, valid ? HoverValidColor : HoverInvalidColor);
            }
        }

        bool FindCardCell(int cardId, out int lane, out int row, out int slot)
        {
            for (int l = 0; l < _lastState.Lanes.Length && l < _targetHighlights.GetLength(0); l++)
                for (int r = 0; r < 2; r++)
                {
                    int ownerId = r == 0 ? _lastViewerPlayerId : 1 - _lastViewerPlayerId;
                    var sub = _lastState.Lanes[l].SublaneOf(ownerId);
                    for (int s = 0; s < sub.Slots.Length && s < _targetHighlights.GetLength(2); s++)
                        if (sub.Slots[s] != null && sub.Slots[s].InstanceId == cardId)
                        {
                            lane = l; row = r; slot = s; return true;
                        }
                }
            lane = row = slot = -1;
            return false;
        }

        static void SetOutlineColor(GameObject outline, Color color)
        {
            foreach (var img in outline.GetComponentsInChildren<Image>(true))
                img.color = color;
        }

        public void ClearSpellTargets()
        {
            _draggedSpell = null;
            if (!_targetsShown) return;

            foreach (var highlight in _targetHighlights)
                if (highlight != null) highlight.SetActive(false);
            foreach (var highlight in _heroHighlights)
                if (highlight != null) highlight.SetActive(false);

            _targetsShown = false;
        }

        // ------------------------------------------------------------------
        // Lane tooltip
        // ------------------------------------------------------------------

        void ShowLaneTooltip(int laneIndex, RectTransform source)
        {
            if (_lastState == null || laneIndex < 0 || laneIndex >= _lastState.Lanes.Length) return;

            var def = LaneCatalog.Get(_lastState.Lanes[laneIndex].LaneTypeId);
            if (def == null) return;   // a plain lane has nothing to enlarge

            _laneTooltipName.text = def.DisplayName.ToUpperInvariant();
            _laneTooltipDesc.text = def.Description;
            _laneTooltipRect.anchoredPosition = ClampedCanvasPosition(source, _laneTooltipRect.sizeDelta, 0f);
            _laneTooltip.SetActive(true);
        }

        void HideLaneTooltip()
        {
            if (_laneTooltip != null) _laneTooltip.SetActive(false);
        }

        /// <summary>Canvas-local position centred on a hovered rect, clamped so
        /// the panel stays fully on screen.</summary>
        Vector2 ClampedCanvasPosition(RectTransform source, Vector2 size, float yNudge)
        {
            Vector2 local = Vector2.zero;
            if (source != null)
            {
                Vector2 screenPoint = RectTransformUtility.WorldToScreenPoint(null, source.position);
                RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvasRect, screenPoint, null, out local);
            }
            local.y += yNudge;

            Vector2 canvasSize = _canvasRect.rect.size;
            float maxX = Mathf.Max(0f, (canvasSize.x - size.x) * 0.5f);
            float maxY = Mathf.Max(0f, (canvasSize.y - size.y) * 0.5f);
            local.x = Mathf.Clamp(local.x, -maxX, maxX);
            local.y = Mathf.Clamp(local.y, -maxY, maxY);
            return local;
        }

        // ------------------------------------------------------------------
        // Redraw parts
        // ------------------------------------------------------------------

        void RedrawSublane(Sublane sublane, int lane, int screenRow, Color tint)
        {
            for (int slot = 0; slot < sublane.Slots.Length; slot++)
            {
                var card = sublane.Slots[slot];

                var background = _slotContainers[lane, screenRow, slot].GetComponent<Image>();
                // An occupied slot gets the side tint; an empty one stays a
                // near-neutral well, so "where can I still play" reads instantly.
                if (background != null) background.color = card != null ? tint : SlotEmptyColor;

                // Whose row this is, for spell targeting (see SlotDropTarget).
                var dropTarget = _slotContainers[lane, screenRow, slot].GetComponent<SlotDropTarget>();
                if (dropTarget != null) dropTarget.OwnerPlayerId = sublane.PlayerId;

                var cardHolder = _cardHolders[lane, screenRow, slot];
                ClearChildren(cardHolder);

                // Slot containers persist across redraws, so this just points
                // the existing hover target at whatever occupies the slot now —
                // null for an empty slot, which previews nothing.
                _preview.Attach(_slotContainers[lane, screenRow, slot].gameObject, card, pinOnClick: true, inPlay: true);

                if (card == null) continue;

                var view = CardViewFactory.Spawn(card, cardHolder, _db, _skins, inPlay: true);
                if (view == null) continue;
                PlaceCardView(view, SlotScale);
                _boardViews[card.InstanceId] = (RectTransform)view.transform;
            }
        }

        /// <summary>Lane effects are read straight off replicated state
        /// (Lane.LaneTypeId), so both players always see the same board.</summary>
        void RedrawLaneBanners(GameState state)
        {
            for (int lane = 0; lane < _laneBanners.Length && lane < state.Lanes.Length; lane++)
            {
                var def = LaneCatalog.Get(state.Lanes[lane].LaneTypeId);

                _laneBanners[lane].color = def != null ? LaneEffectColor : LanePlainColor;
                _laneNameLabels[lane].text = def != null ? def.DisplayName.ToUpperInvariant() : "";
                _laneDescLabels[lane].text = def != null ? def.Description : "";
            }
        }

        void RedrawHand(GameState state, int viewerPlayerId)
        {
            // A hand-reorder drag keeps its wrapper parented under _handRoot
            // for the whole gesture (see DraggableHandCard) — rebuilding out
            // from under it would destroy the very object Unity's EventSystem
            // is still calling OnDrag/OnEndDrag on. Online, this can genuinely
            // happen: the opponent's rejected action still broadcasts a state
            // update to you. Skip the rebuild until the drag settles; nothing
            // about your own hand can legitimately change while you're the one
            // holding the mouse down on it.
            if (_handDragInProgress) return;

            ClearChildren(_handRoot);
            _handViews.Clear();
            var player = state.Players[viewerPlayerId];

            bool spellTurn = state.CurrentSlotType == SlotType.Action
                             && state.ActivePlayerId == viewerPlayerId
                             && !state.IsMainActionSlot;
            bool mainTurn = state.CurrentSlotType == SlotType.Action
                            && state.ActivePlayerId == viewerPlayerId
                            && state.IsMainActionSlot;

            var hand = OrderedHand(player.cardsInHand);
            float cardW = CardW * HandScale + 8, cardH = CardH * HandScale + 8;

            // Owing a hand choice (Trasher's trash, Discard...): clicking a hand card
            // makes the choice instead of pinning it, and the whole hand is
            // ringed red (discard) or gold (put on top of the deck).
            bool choosing = player.HasPendingHandChoice;
            RedrawChoicePrompt(player);

            // A held fan, built around the hand cap (CommandResolver.MaxHandSize
            // = 9): every card overlaps the last by the same amount, so the fan
            // keeps one shape from 2 cards to a full hand, and a full hand still
            // fits the strip. See HandFan* for the knobs.
            var row = _handRoot.GetComponent<HorizontalLayoutGroup>();
            int n = hand.Count;
            row.spacing = cardW * HandFanStep - cardW;   // negative = overlap
            float mid = (n - 1) * 0.5f;

            for (int index = 0; index < n; index++)
            {
                var card = hand[index];
                var wrapper = new GameObject("HandCard",
                    typeof(RectTransform), typeof(Image), typeof(DraggableHandCard), typeof(LayoutElement));
                var rect = (RectTransform)wrapper.transform;
                rect.SetParent(_handRoot, false);
                float w = cardW, h = cardH;
                rect.sizeDelta = new Vector2(w, h);
                var le = wrapper.GetComponent<LayoutElement>();
                le.preferredWidth = w;
                le.preferredHeight = h;

                bool isSpell = _db?.Get(card.DefinitionId) is SpellCardDefinition;

                // Dim whatever this slot type can't play, so the hand shows what
                // you can actually do right now instead of a wall of cards.
                bool playableNow = (isSpell && spellTurn) || (!isSpell && mainTurn);
                bool affordable = card.CurrentCost <= player.CurrentEnergy;
                // The wrapper is the drag/hover hit area only; the visuals live on
                // a tilted child (below) so the layout group and drag code that
                // move the wrapper never fight the fan.
                wrapper.GetComponent<Image>().color = Color.clear;

                // Fan: tilt each card away from the middle and drop the outer
                // ones a little, so the hand reads as held, not laid in a row.
                float off = index - mid;
                var tilt = AddRect(rect, "Tilt", Vector2.zero, Vector2.one);
                tilt.localRotation = Quaternion.Euler(0f, 0f, -off * HandFanDegrees);
                tilt.anchoredPosition = new Vector2(0f, -off * off * HandFanDrop);

                if (choosing || (playableNow && affordable))
                {
                    // A blue halo on what you can play right now (Arena's glow); red /
                    // gold on every card while a discard / put-back choice is owed.
                    var halo = AddRect(tilt, "Halo", Vector2.zero, Vector2.one);
                    halo.offsetMin = new Vector2(-5f, -5f);
                    halo.offsetMax = new Vector2(5f, 5f);
                    var haloImage = halo.gameObject.AddComponent<Image>();
                    var haloColor = !choosing ? new Color(0.40f, 0.78f, 1f, 0.75f)
                                  : ChoiceHaloColor(player.NextHandChoice);
                    UiSprites.MakeRounded(haloImage, haloColor, 1.3f);
                    haloImage.raycastTarget = false;
                }
                if (choosing)
                {
                    var chosen = card;
                    wrapper.AddComponent<Button>().onClick.AddListener(() => _controller.ChooseHandCard(chosen));
                }

                var drag = wrapper.GetComponent<DraggableHandCard>();
                drag.Card = card;
                drag.Controller = _controller;
                drag.HandRoot = _handRoot;
                // A spell is aimed at a target, not placed in a slot — the view
                // knows the definition, so the drag doesn't have to look it up.
                drag.IsSpell = isSpell;

                _preview.Attach(wrapper, card, pinOnClick: !choosing);   // choosing: the click picks it

                var view = CardViewFactory.Spawn(card, tilt, _db, _skins);
                if (view != null)
                {
                    PlaceCardView(view, HandScale);
                    var group = view.gameObject.AddComponent<CanvasGroup>();
                    group.alpha = playableNow && affordable ? 1f : 0.55f;
                    _handViews[card.InstanceId] = (RectTransform)view.transform;
                }
            }
        }

        /// <summary>
        /// RedrawHand rebuilds the whole strip from scratch every event batch,
        /// so a purely visual drag-reorder would snap back on the very next
        /// redraw. _handOrder is what actually survives: the player's own
        /// left-to-right preference (by instance id), reconciled against the
        /// server's real hand contents — drop ids that got played, append ids
        /// that just got drawn (which naturally land at the end, undisturbed).
        /// </summary>
        List<CardInstance> OrderedHand(List<CardInstance> hand)
        {
            _handOrder.RemoveAll(id => !hand.Exists(c => c.InstanceId == id));
            foreach (var card in hand)
                if (!_handOrder.Contains(card.InstanceId))
                    _handOrder.Add(card.InstanceId);

            var ordered = new List<CardInstance>(_handOrder.Count);
            foreach (var id in _handOrder)
                ordered.Add(hand.Find(c => c.InstanceId == id));
            return ordered;
        }

        /// <summary>Called once a hand-reorder drag settles (see
        /// DraggableHandCard): reads the hand strip's current child order —
        /// already live-updated during the drag — back into _handOrder so it
        /// survives the next RedrawHand.</summary>
        public void CommitHandOrder()
        {
            _handOrder.Clear();
            for (int i = 0; i < _handRoot.childCount; i++)
            {
                var draggable = _handRoot.GetChild(i).GetComponent<DraggableHandCard>();
                if (draggable != null) _handOrder.Add(draggable.Card.InstanceId);
            }
        }

        public void SetHandDragInProgress(bool inProgress)
        {
            _handDragInProgress = inProgress;
            // A giant preview pinned under the cursor is only ever in the way
            // while you're aiming a card.
            _preview.SetSuppressed(inProgress);
            if (inProgress) HideLaneTooltip();
        }

        /// <summary>Center a spawned CardView in its container at the given scale.</summary>
        static void PlaceCardView(CardView view, float scale)
        {
            var rect = (RectTransform)view.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(CardW, CardH);
            rect.localScale = new Vector3(scale, scale, 1f);

            // Clicks must reach the wrapper (hand) or the slot (board).
            var rootImage = view.GetComponent<Image>();
            if (rootImage != null) rootImage.raycastTarget = false;
        }

        void RedrawLabels(GameState state, int viewerPlayerId, bool viewerActive, bool opponentActive)
        {
            int opponentId = 1 - viewerPlayerId;

            RefreshHeroPanel(_heroPanels[0], state.Players[viewerPlayerId], "YOU", viewerPlayerId);
            RefreshHeroPanel(_heroPanels[1], state.Players[opponentId], "OPPONENT", opponentId);

            _heroDropTargets[0].PlayerId = viewerPlayerId;
            _heroDropTargets[1].PlayerId = opponentId;

            // Which interlude this rotation builds to (augment -> shop -> event -> shop).
            string interlude = Rotation.InterludeFor(state.RotationIndex).ToString().ToUpperInvariant();
            _rotationLabel.text = $"ROTATION {state.RotationIndex + 1}  ·  ENDS WITH {interlude}";
            _rotationLabel.color = new Color(0f, 0f, 0f, 0.45f);

            // "Spell turn" is a player's bonus, guy-free action slot
            // (GameState.IsMainActionSlot false) — same green/grey as their main
            // turn, but named so the slot rule is never a surprise.
            if (viewerActive)
            {
                _phaseLabel.text = state.IsMainActionSlot ? "YOUR TURN — PLAY A GUY" : "YOUR SPELL TURN — CAST A SPELL";
                _phaseBarImage.color = PhaseYourTurnColor;
                _phaseLabel.color = TextBright;
            }
            else if (opponentActive)
            {
                _phaseLabel.text = state.IsMainActionSlot ? "OPPONENT'S TURN" : "OPPONENT'S SPELL TURN";
                _phaseBarImage.color = PhaseOpponentTurnColor;
                _phaseLabel.color = TextBright;
            }
            else
            {
                _phaseLabel.text = InterludePauseText(state)
                                   ?? CombatChoiceText(state)
                                   ?? NewTurnPauseText(state)
                                   ?? state.CurrentSlotType.ToString().ToUpperInvariant() + "...";
                _phaseBarImage.color = PhaseNeutralColor;
                _phaseLabel.color = TextBright;
            }
        }

        /// <param name="playerId">Absolute 0/1 player id, shown 1-indexed (P1/P2) — plainer for
        /// players than the internal 0-indexed id, and unambiguous alongside "YOU"/"OPPONENT".</param>
        static string FormatPlayerStats(string label, int playerId, Player p, bool active)
        {
            string name = active
                ? $"<b><color=#{Hex(AccentGold)}>{label} (P{playerId + 1})</color></b>"
                : $"<b><color=#{Hex(TextBright)}>{label} (P{playerId + 1})</color></b>";

            return name + "   "
                 + Stat("HP", $"{p.Health}/{p.MaxHealth}", p.Health <= 10 ? AccentRed : AccentGreen) + "  "
                 + Stat("EN", $"{p.CurrentEnergy}/{p.EnergyPerTurn}", AccentBlue) + "  "
                 + Stat("GOLD", p.Gold, AccentGold) + "  "
                 + Stat("HAND", p.cardsInHand.Count, TextBright) + "  "
                 + Stat("DECK", p.Deck.Count, TextBright);
        }

        static string Stat(string label, object value, Color valueColor) =>
            $"<color=#{Hex(TextDim)}><size=13>{label}</size></color> " +
            $"<color=#{Hex(valueColor)}><b>{value}</b></color>";

        static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);

        void RedrawGameOver(GameState state, int viewerPlayerId)
        {
            if (!state.IsGameOver)
            {
                _gameOverOverlay.SetActive(false);
                return;
            }

            bool viewerDead = state.Players[viewerPlayerId].Health <= 0;
            bool opponentDead = state.Players[1 - viewerPlayerId].Health <= 0;
            _gameOverLabel.text = (viewerDead && opponentDead) ? "Draw!"
                : viewerDead ? "You lose!" : "You win!";
            _gameOverLabel.color = (viewerDead && opponentDead) ? TextBright
                : viewerDead ? AccentRed : AccentGreen;

            bool online = _controller.IsOnline;
            _gameOverRoomButton.gameObject.SetActive(online);
            ((RectTransform)_gameOverMenuButton.transform).anchoredPosition = new Vector2(online ? 160f : 0f, 0f);
            UiKit.SetButton(_gameOverMenuButton, true, online ? UiKit.Quiet : UiKit.Go, online ? "Leave" : "Main Menu");
            _gameOverOverlay.SetActive(true);
        }

        // ---- online guest: a move is on its way to the host (GameController.TickSending) ----

        const float SendingCardAlpha = 0.45f;   // the hand card just played, until the host answers
        bool _sending;
        int _sendingCardId = -1;

        /// <summary>This hand card was just played and is waiting for the host.</summary>
        public void MarkSending(int cardInstanceId) => _sendingCardId = cardInstanceId;

        /// <summary>A move was sent (End Phase goes quiet and says so) or answered.</summary>
        public void SetSending(bool sending)
        {
            _sending = sending;
            if (sending)
            {
                ShowEndPhaseSending();
                FadeSendingCard();
                return;
            }
            // Answered: whatever arrived has redrawn (or is about to). A rejected
            // card is still in the hand, so bring it back to full.
            _endPhaseLabel.text = "END PHASE";
            var group = HandGroup(_sendingCardId);
            if (group != null) group.alpha = 1f;
            _sendingCardId = -1;
        }

        void ShowEndPhaseSending()
        {
            _endPhaseLabel.text = "SENDING...";
            _endPhaseButton.interactable = false;
            _endPhaseLive = false;
        }

        void FadeSendingCard()
        {
            if (!_sending) return;
            var group = HandGroup(_sendingCardId);
            if (group != null) group.alpha = SendingCardAlpha;
        }

        CanvasGroup HandGroup(int cardInstanceId)
        {
            if (!_handViews.TryGetValue(cardInstanceId, out var rect) || rect == null) return null;
            var group = rect.GetComponent<CanvasGroup>();
            return group != null ? group : rect.gameObject.AddComponent<CanvasGroup>();
        }

        /// <summary>Round trip to the other player, next to MENU; -1 (local, or not
        /// known yet) shows nothing.</summary>
        public void SetPing(int ms)
        {
            if (_pingLabel == null || ms == _pingShown) return;
            _pingShown = ms;
            _pingLabel.text = ms < 0 ? "" : $"{ms} ms";
            _pingLabel.color = ms < 150 ? UiKit.InkDim : UiKit.Warn;
        }

        public void ShowMessage(string message) => _messageLabel.text = message ?? "";

        /// <summary>Per frame while a shop/augment is still in its short pause:
        /// keeps the "opens in N" countdown in the phase bar current.</summary>
        public void TickInterludePause(GameState state)
        {
            string text = InterludePauseText(state);
            if (text != null) _phaseLabel.text = text;
        }

        /// <summary>"COMBAT RESULTS — SHOP OPENS IN 3" while a shop/augment phase is
        /// inside its pause (GameState.InterludeOpensUtc); null otherwise.</summary>
        static string InterludePauseText(GameState state)
        {
            var slot = state.CurrentSlotType;
            if ((slot != SlotType.Shop && slot != SlotType.Augment && slot != SlotType.Event) ||
                !state.InterludeOpensUtc.HasValue) return null;

            double left = (state.InterludeOpensUtc.Value - System.DateTime.UtcNow).TotalSeconds;
            if (left <= 0) return null;

            string phase = slot == SlotType.Shop ? "SHOP" : slot == SlotType.Augment ? "AUGMENT" : "FREE PACK";
            return $"COMBAT RESULTS  —  {phase} OPENS IN {Mathf.CeilToInt((float)left)}";
        }

        /// <summary>Per frame during the post-combat beat: keeps the "next turn
        /// in N" countdown in the phase bar current.</summary>
        public void TickNewTurnPause(GameState state)
        {
            string text = NewTurnPauseText(state);
            if (text != null) _phaseLabel.text = text;
        }

        /// <summary>"COMBAT OVER — WAITING FOR P2 TO CHOOSE (12s)" while the rotation
        /// is parked on a post-combat hand choice; null otherwise.</summary>
        static string CombatChoiceText(GameState state)
        {
            if (!state.AwaitingChoicesAfterCombat) return null;
            foreach (var p in state.Players)
            {
                if (!p.HasPendingHandChoice) continue;
                string left = p.HandChoiceDeadlineUtc.HasValue
                    ? $" ({System.Math.Ceiling(System.Math.Max(0, (p.HandChoiceDeadlineUtc.Value - System.DateTime.UtcNow).TotalSeconds)):0}s)"
                    : "";
                return $"COMBAT OVER  —  WAITING FOR P{p.Id + 1} TO CHOOSE{left}";
            }
            return "COMBAT OVER";
        }

        /// <summary>"COMBAT OVER — NEXT TURN IN 2" while GameState.NewTurnStartsUtc
        /// is still ahead; null otherwise.</summary>
        static string NewTurnPauseText(GameState state)
        {
            if (!state.IsNewTurnPending()) return null;
            double left = (state.NewTurnStartsUtc.Value - System.DateTime.UtcNow).TotalSeconds;
            return $"COMBAT OVER  —  NEXT TURN IN {Mathf.CeilToInt((float)left)}";
        }

        // ------------------------------------------------------------------
        // Announcements: one at a time
        // ------------------------------------------------------------------

        // Everything that takes the middle of the screen — "COMBAT", "YOUR TURN",
        // a match event's banner — goes through one queue and plays strictly one
        // after another, in the order it was raised, with a short gap between, so
        // two never overlap. (Easily changeable.)
        const float AnnouncementGap = 0.15f;
        readonly Queue<System.Action> _announcements = new Queue<System.Action>();
        float _announcementFreeAt;

        /// <summary>Something is showing or waiting to show.</summary>
        public bool AnnouncementsBusy =>
            _announcements.Count > 0 || _turnPopup.activeSelf || _eventBanner.activeSelf;

        /// <summary>Something is still waiting its turn (not yet on screen).</summary>
        public bool AnnouncementsWaiting => _announcements.Count > 0;

        void Announce(System.Action show)
        {
            _announcements.Enqueue(show);
            TickAnnouncements();   // shows at once if the stage is free
        }

        /// <summary>Per frame (from TickTurnPopup): the next announcement goes up
        /// once the current one has faded and the gap has passed.</summary>
        void TickAnnouncements()
        {
            if (_announcements.Count == 0) return;
            if (_turnPopup.activeSelf || _eventBanner.activeSelf)
            {
                _announcementFreeAt = Time.unscaledTime + AnnouncementGap;
                return;
            }
            if (Time.unscaledTime < _announcementFreeAt) return;
            _announcements.Dequeue()();
        }

        /// <summary>Queues a match event's banner by id (no-op for an unknown id).</summary>
        public void AnnounceMatchEvent(string eventId)
        {
            var matchEvent = Game.Core.MatchEvents.MatchEventCatalog.Get(eventId);
            if (matchEvent != null) ShowEventBanner(matchEvent.DisplayName, matchEvent.Description);
        }

        /// <summary>Pops a big "YOUR TURN" (or, hot-seat, "PLAYER 2'S TURN") in
        /// the middle of the board — queued behind any announcement already up; it
        /// fades by itself (see TickTurnPopup) and never blocks clicks.</summary>
        public void ShowTurnPopup(string text) => ShowTurnPopup(text, AccentGreen);

        public void ShowTurnPopup(string text, Color color) => Announce(() =>
        {
            _turnPopupLabel.text = text;
            _turnPopupLabel.color = color;
            _turnPopupGroup.alpha = 1f;
            _turnPopup.SetActive(true);
            _turnPopupShownAt = Time.unscaledTime;
        });

        /// <summary>Per frame: the announcement queue, then hold the turn popup briefly and fade it out.</summary>
        public void TickTurnPopup()
        {
            TickAnnouncements();
            if (_turnPopup == null || !_turnPopup.activeSelf) return;

            float fading = Time.unscaledTime - _turnPopupShownAt - TurnPopupHoldSeconds;
            if (fading <= 0f) return;

            float alpha = 1f - fading / TurnPopupFadeSeconds;
            if (alpha <= 0f)
            {
                _turnPopup.SetActive(false);
                return;
            }
            _turnPopupGroup.alpha = alpha;
        }

        /// <summary>Announces a match event: its name and rules text on a
        /// centered plate (queued like every announcement) that fades out by itself
        /// (see TickEventBanner).</summary>
        public void ShowEventBanner(string title, string description) => Announce(() =>
        {
            _eventBannerTitle.text = (title ?? "").ToUpperInvariant();
            _eventBannerDesc.text = description ?? "";
            _eventBannerGroup.alpha = 1f;
            _eventBanner.SetActive(true);
            _eventBannerShownAt = Time.unscaledTime;
        });

        /// <summary>Per frame: hold the event banner, then fade it out and hide it.</summary>
        public void TickEventBanner()
        {
            if (_eventBanner == null || !_eventBanner.activeSelf) return;

            float fading = Time.unscaledTime - _eventBannerShownAt - EventBannerHoldSeconds;
            if (fading <= 0f) return;

            float alpha = 1f - fading / EventBannerFadeSeconds;
            if (alpha <= 0f)
            {
                _eventBanner.SetActive(false);
                return;
            }
            _eventBannerGroup.alpha = alpha;
        }

        // ------------------------------------------------------------------
        // Animation hooks (used by BoardAnimator — positions, views, fx spawns)
        // ------------------------------------------------------------------

        public int ViewerId => _lastViewerPlayerId;
        public const float HandCardScale = HandScale;
        public const float BoardCardScale = SlotScale;
        public const float OpponentBackScale = OpponentHandScale;
        public const float DeckBackScale = DeckPileScale;

        int PanelOf(int playerId) => playerId == _lastViewerPlayerId ? 0 : 1;

        /// <summary>The CardView on screen for this instance (board or your hand), or null.</summary>
        public RectTransform FindCardView(int instanceId)
        {
            if (_boardViews.TryGetValue(instanceId, out var rect) && rect != null) return rect;
            if (_handViews.TryGetValue(instanceId, out rect) && rect != null) return rect;
            return null;
        }

        public bool IsInHandView(int instanceId) => _handViews.TryGetValue(instanceId, out var rect) && rect != null;

        public Vector3 HeroPoint(int playerId) => _heroPanels[PanelOf(playerId)].Portrait.position;
        public RectTransform HeroPortrait(int playerId) => _heroPanels[PanelOf(playerId)].Portrait;
        public Vector3 DeckPoint(int playerId) => _deckPiles[PanelOf(playerId)].Top.position;
        public RectTransform DeckPile(int playerId) => _deckPiles[PanelOf(playerId)].Root;

        /// <summary>Middle of a player's hand: your fan at the bottom, or the
        /// opponent's backs along the top.</summary>
        public Vector3 HandPoint(int playerId)
        {
            if (PanelOf(playerId) == 0) return _handRoot.TransformPoint(_handRoot.rect.center);
            var backs = OpponentHandBacks();
            return backs.Count > 0 ? backs[backs.Count / 2].position : _opponentHandRoot.position;
        }

        public Vector3 LanePoint(int lane) =>
            lane >= 0 && lane < _laneBanners.Length ? _laneBanners[lane].rectTransform.position : _canvasRect.position;

        /// <summary>A point on screen by fraction (0,0 bottom-left .. 1,1 top-right).</summary>
        public Vector3 ScreenPoint(Vector2 fraction) =>
            _canvasRect.TransformPoint(_canvasRect.rect.min + Vector2.Scale(_canvasRect.rect.size, fraction));

        /// <summary>The opponent's card backs as laid out by the last redraw, left to right.</summary>
        public List<RectTransform> OpponentHandBacks()
        {
            var backs = new List<RectTransform>();
            for (int i = 0; i < _opponentHandRoot.childCount; i++)
            {
                var child = (RectTransform)_opponentHandRoot.GetChild(i);
                if (child.gameObject.activeSelf) backs.Add(child);   // inactive = cleared, awaiting Destroy
            }
            return backs;
        }

        /// <summary>Lifts a card's view out of the board/hand onto the fx layer
        /// (same spot on screen), so the next redraw can't destroy it mid-animation.
        /// The caller owns it from here and destroys it.</summary>
        public RectTransform StealCardView(int instanceId)
        {
            var rect = FindCardView(instanceId);
            if (rect == null) return null;
            _boardViews.Remove(instanceId);
            _handViews.Remove(instanceId);
            rect.SetParent(_fxLayer, true);
            var group = rect.GetComponent<CanvasGroup>();
            if (group == null) group = rect.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 1f;
            group.blocksRaycasts = false;
            return rect;
        }

        /// <summary>A face-up copy of a card (by definition) on the fx layer — e.g. the
        /// opponent's spell, shown as it's cast.</summary>
        public RectTransform SpawnFxCard(string definitionId, int ownerId, Vector3 worldPos, float scale)
        {
            var def = _db?.Get(definitionId);
            if (def == null) return null;
            var inst = new CardInstance
            {
                InstanceId = -1, DefinitionId = definitionId, OwnerId = ownerId, CurrentCost = def.EnergyCost,
            };
            if (def is GuyCardDefinition guy)
            {
                inst.CurrentAttack = guy.BaseAttack;
                inst.CurrentHealth = inst.MaxHealth = guy.BaseHealth;
            }
            var view = CardViewFactory.Spawn(inst, _fxLayer, _db, _skins);
            if (view == null) return null;
            PlaceCardView(view, scale);
            var rect = (RectTransform)view.transform;
            rect.position = worldPos;
            view.gameObject.AddComponent<CanvasGroup>().blocksRaycasts = false;
            return rect;
        }

        /// <summary>A loose card back on the fx layer (a card flying to or from a deck / the opponent's hand).</summary>
        public RectTransform SpawnFxBack(Vector3 worldPos, float scale)
        {
            var rect = AddRect(_fxLayer, "FlyingBack", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            rect.sizeDelta = new Vector2(CardW, CardH);
            rect.localScale = new Vector3(scale, scale, 1f);
            rect.position = worldPos;
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = UiSprites.CardBack;
            image.color = image.sprite != null ? Color.white : new Color(0.12f, 0.14f, 0.24f);
            image.raycastTarget = false;
            rect.gameObject.AddComponent<CanvasGroup>().blocksRaycasts = false;
            return rect;
        }

        /// <summary>A bold outlined number/word on the fx layer ("-3", "+2", "+5g").</summary>
        public Text SpawnFxText(string text, Color color, int size, Vector3 worldPos)
        {
            var label = AddLabel(_fxLayer, "FxText", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), size, TextAnchor.MiddleCenter);
            var rect = (RectTransform)label.transform;
            rect.sizeDelta = new Vector2(220f, 60f);
            rect.position = worldPos;
            label.text = text;
            label.color = color;
            label.fontStyle = FontStyle.Bold;
            var outline = label.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.9f);
            outline.effectDistance = new Vector2(2f, -2f);
            return label;
        }

        /// <summary>A gold coin on the fx layer (goldgen): a round gold disc with a soft glow behind it.</summary>
        public RectTransform SpawnFxCoin(Vector3 worldPos) =>
            SpawnFxOrb(worldPos, new Color(1f, 0.8f, 0.25f), new Color(1f, 0.8f, 0.3f, 0.7f), "G");

        /// <summary>A glowing disc on the fx layer, optionally marked with a letter
        /// (the goldgen coin; the overkill spill-over flying to the hero).</summary>
        public RectTransform SpawnFxOrb(Vector3 worldPos, Color discColor, Color glowColor, string mark = null)
        {
            var rect = AddRect(_fxLayer, "Orb", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            rect.sizeDelta = new Vector2(30f, 30f);
            rect.position = worldPos;

            if (UiSprites.Glow != null)
            {
                var glow = AddRect(rect, "Glow", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
                glow.sizeDelta = new Vector2(78f, 78f);
                var glowImage = glow.gameObject.AddComponent<Image>();
                glowImage.sprite = UiSprites.Glow;
                glowImage.color = glowColor;
                glowImage.raycastTarget = false;
                UiSprites.MakeAdditive(glowImage);
            }
            var disc = AddRect(rect, "Disc", Vector2.zero, Vector2.one);
            var discImage = disc.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(discImage, discColor, 0.5f);   // corners wider than the disc = round
            discImage.raycastTarget = false;
            if (!string.IsNullOrEmpty(mark))
            {
                var label = AddLabel(disc, "Mark", Vector2.zero, Vector2.one, 18, TextAnchor.MiddleCenter);
                label.text = mark;
                label.fontStyle = FontStyle.Bold;
                label.color = discColor * new Color(0.55f, 0.45f, 0.2f, 1f);   // a dark shade of the disc
            }
            return rect;
        }

        /// <summary>A straight bar on the fx layer from one point to another (a spell
        /// aiming at its target). Pivoted at `from`, so growing sizeDelta.x draws it out.</summary>
        public RectTransform SpawnFxLine(Vector3 from, Vector3 to, Color color, float thickness)
        {
            Vector3 a = _fxLayer.InverseTransformPoint(from);
            Vector3 b = _fxLayer.InverseTransformPoint(to);
            Vector2 d = b - a;
            var rect = AddRect(_fxLayer, "AimLine", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            rect.pivot = new Vector2(0f, 0.5f);
            rect.localPosition = a;
            rect.sizeDelta = new Vector2(d.magnitude, thickness);
            rect.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            rect.gameObject.AddComponent<CanvasGroup>().blocksRaycasts = false;
            return rect;
        }

        /// <summary>A bright frame around a spell's target (a card view or a hero
        /// portrait), sized for its scale. The caller destroys it.</summary>
        public GameObject AddTargetRing(RectTransform target, Color color)
        {
            float scale = Mathf.Max(0.05f, target.localScale.x);
            var ring = AddOutline(target, "SpellTarget", 4f / scale, color, inset: -6f / scale);
            var group = ring.AddComponent<CanvasGroup>();
            group.blocksRaycasts = false;
            return ring;
        }

        /// <summary>A rounded colour wash over a card view (hit flash), invisible until faded up.</summary>
        public Image AddFlash(RectTransform view, Color color)
        {
            var rect = AddRect(view, "Flash", Vector2.zero, Vector2.one);
            var image = rect.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(image, color);
            image.raycastTarget = false;
            return image;
        }

        /// <summary>Lays the hand out now (not at end of frame), so positions read right after a redraw are final.</summary>
        public void SettleLayout()
        {
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_handRoot);
        }

        /// <summary>Holds every click and hover on the board while an animation plays.</summary>
        public void SetInputBlocked(bool blocked)
        {
            if (_inputGroup != null) _inputGroup.blocksRaycasts = !blocked;
            if (blocked) _preview.Hide();
        }

        public void ClearFx() => ClearChildren(_fxLayer);

        // ------------------------------------------------------------------
        // Hero corner panels
        // ------------------------------------------------------------------

        /// <summary>Sub-elements of one corner hero readout, refreshed each Redraw.</summary>
        class HeroPanelRefs
        {
            public Text PlayerName;
            public Text HeroName;
            public Text HealthText;
            public Text GoldText;
            public EnergyOrb Energy;       // sits outside the panel, see BuildStatBar
            public RectTransform Portrait;
            public Image PortraitImage;
            public HeroDropTarget DropTarget;
            public GameObject Highlight;
            public UiShaker HealthShaker;
        }

        /// <summary>
        /// Builds one corner readout: player name, portrait (which is also the
        /// spell drop target for aiming at this hero), hero name, gold, and the
        /// health total in red. Energy has its own orb (EnergyOrb).
        /// Stacked top-to-bottom by a VerticalLayoutGroup so the pieces keep
        /// their order whichever corner the panel is pinned to.
        /// </summary>
        HeroPanelRefs BuildHeroPanel(Transform canvas, string name, Vector2 anchor, Vector2 pivot, Vector2 offset)
        {
            var refs = new HeroPanelRefs();

            var root = AddRect(canvas, name, anchor, anchor);
            root.pivot = pivot;
            root.anchoredPosition = offset;
            root.sizeDelta = new Vector2(HeroPanelW, HeroPanelH);

            var col = root.gameObject.AddComponent<VerticalLayoutGroup>();
            col.childAlignment = TextAnchor.UpperCenter;
            col.spacing = 3f;
            col.childControlWidth = true;
            col.childControlHeight = true;
            col.childForceExpandWidth = true;
            col.childForceExpandHeight = false;

            // 1. player name (straight for now; curved is a later polish pass)
            refs.PlayerName = AddPanelLabel(root, "PlayerName", 18, FontStyle.Bold, TextBright, 24f);

            // 2. portrait (square, centered) — doubles as the hero drop target/highlight
            var portraitRow = AddRect(root, "PortraitRow", Vector2.zero, Vector2.one);
            AddLayoutHeight(portraitRow, PortraitSize);
            var portrait = AddRect(portraitRow, "Portrait", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            portrait.sizeDelta = new Vector2(PortraitSize, PortraitSize);
            refs.Portrait = portrait;
            var pImg = portrait.gameObject.AddComponent<Image>();
            pImg.sprite = HeroPortraits.For(null);
            refs.PortraitImage = pImg;
            pImg.preserveAspect = true;
            pImg.raycastTarget = true;   // catches spell drops aimed at this hero
            refs.DropTarget = portrait.gameObject.AddComponent<HeroDropTarget>();
            refs.Highlight = AddOutline(portrait, "ValidTarget", 3f, ValidTargetColor, inset: 2f);
            refs.Highlight.SetActive(false);

            // 3. hero name
            refs.HeroName = AddPanelLabel(root, "HeroName", 15, FontStyle.Normal, TextDim, 20f);

            // 4. gold
            refs.GoldText = AddPanelLabel(root, "Gold", 15, FontStyle.Bold, AccentGold, 20f);

            // 5. health total in red, shaken when this hero is hurt
            var healthSlot = AddRect(root, "HealthSlot", Vector2.zero, Vector2.one);
            AddLayoutHeight(healthSlot, HealthTextH);
            var shake = AddRect(healthSlot, "Shake", Vector2.zero, Vector2.one);
            refs.HealthShaker = shake.gameObject.AddComponent<UiShaker>();

            refs.HealthText = AddLabel(shake, "HP", Vector2.zero, Vector2.one, 32, TextAnchor.MiddleCenter);
            refs.HealthText.color = HealthNumberColor;
            refs.HealthText.fontStyle = FontStyle.Bold;

            return refs;
        }

        void RefreshHeroPanel(HeroPanelRefs refs, Player p, string playerLabel, int playerId)
        {
            refs.PlayerName.text = $"{playerLabel} (P{playerId + 1})";

            string heroName = "—";   // em dash when no hero picked
            if (!string.IsNullOrEmpty(p.HeroId) && HeroRuntime.Database.TryGet(p.HeroId, out var hero))
                heroName = hero.DisplayName;
            refs.HeroName.text = heroName;
            refs.PortraitImage.sprite = HeroPortraits.For(p.HeroId, p.Look?.HeroSkinId);

            refs.HealthText.text = $"{p.Health}/{p.MaxHealth}";
            refs.Energy.Show(playerId, p.CurrentEnergy, p.EnergyPerTurn);
            refs.GoldText.text = $"Gold {p.Gold}";
        }

        /// <summary>Jolt a player's health readout — called when they take damage.</summary>
        public void ShakeHero(int playerId)
        {
            if (_lastState == null) return;
            int panel = playerId == _lastViewerPlayerId ? 0 : 1;
            if (_heroPanels[panel] != null && _heroPanels[panel].HealthShaker != null)
                _heroPanels[panel].HealthShaker.Shake();
        }

        Text AddPanelLabel(RectTransform parent, string name, int size, FontStyle style, Color color, float height)
        {
            var label = AddLabel(parent, name, Vector2.zero, Vector2.one, size, TextAnchor.MiddleCenter);
            label.color = color;
            label.fontStyle = style;
            AddLayoutHeight((RectTransform)label.transform, height);
            return label;
        }

        static void AddLayoutHeight(RectTransform rect, float preferredHeight)
        {
            rect.gameObject.AddComponent<LayoutElement>().preferredHeight = preferredHeight;
        }

        // ------------------------------------------------------------------
        // helpers
        // ------------------------------------------------------------------

        /// <summary>
        /// A hollow rectangle drawn as four thin bars, so it frames whatever
        /// it's over without covering it — an alpha-blended fill would wash out
        /// the card art underneath.
        /// </summary>
        static GameObject AddOutline(Transform parent, string name, float thickness, Color color, float inset)
        {
            var root = AddRect(parent, name, Vector2.zero, Vector2.one);
            root.offsetMin = new Vector2(inset, inset);
            root.offsetMax = new Vector2(-inset, -inset);

            // (anchorMin, anchorMax, sizeDelta) per edge: each bar stretches
            // along one axis and is `thickness` thick on the other.
            AddBar(root, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, thickness), color);   // top
            AddBar(root, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, thickness), color);   // bottom
            AddBar(root, new Vector2(0, 0), new Vector2(0, 1), new Vector2(thickness, 0), color);   // left
            AddBar(root, new Vector2(1, 0), new Vector2(1, 1), new Vector2(thickness, 0), color);   // right

            return root.gameObject;
        }

        static void AddBar(Transform parent, Vector2 anchorMin, Vector2 anchorMax, Vector2 sizeDelta, Color color)
        {
            var go = new GameObject("Bar", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            rect.sizeDelta = sizeDelta;
            var image = go.GetComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
        }

        static void ClearChildren(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                var child = parent.GetChild(i).gameObject;
                child.SetActive(false);        // hide immediately (Destroy is end-of-frame)
                Object.Destroy(child);
            }
        }

        internal static RectTransform AddRect(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            return rect;
        }

        static Text AddLabel(Component parent, string name, Vector2 anchorMin, Vector2 anchorMax,
                             int size, TextAnchor align)
            => AddLabel(parent.transform, name, anchorMin, anchorMax, size, align);

        internal static Text AddLabel(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax,
                             int size, TextAnchor align)
        {
            var rect = AddRect(parent, name, anchorMin, anchorMax);
            var text = rect.gameObject.AddComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = size;
            text.alignment = align;
            text.color = TextBright;
            text.supportRichText = true;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }
    }
}
