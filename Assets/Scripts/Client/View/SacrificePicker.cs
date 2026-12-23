using System;
using System.Collections.Generic;
using Game.Cards;
using Game.Core.State;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// "CHOOSE A GUY TO SACRIFICE": the pick a spell with SacrificeGuy (Ritual
    /// Dagger) asks for after it has been aimed. Its own canvas just above the
    /// board: a dim layer that swallows every click, bright red-ringed copies of
    /// the guys you may pick (exactly over the real ones), and a plate across the
    /// hand with a Cancel button.
    ///
    /// Display only. Who may be picked, and when the pick is off, is decided by
    /// GameController.Sacrifice.cs; nothing reaches the server until a guy is clicked.
    ///
    /// The real card views are rebuilt on every board redraw, so this never holds
    /// on to one: it looks them up by instance id every frame.
    /// </summary>
    public class SacrificePicker
    {
        // ---- easily changeable ----
        const int SortingOrder = 5;           // above the board (0), below shop / draft / overlays (10+)
        const float DimAlpha = 0.6f;
        const float HaloPad = 6f;             // red edge around a guy, px (slots are 5 apart)
        const float HaloPulseSpeed = 4f;
        const float PlateW = 900f, PlateH = 136f;
        const float PlateBottom = 44f;        // over the hand strip, so it never covers a lane
        static readonly Color HaloColor = new Color(1f, 0.35f, 0.30f, 1f);   // the discard prompt's red
        static readonly Color PlateColor = new Color(0.06f, 0.07f, 0.11f, 0.97f);

        BoardView _board;
        CardDatabase _db;
        CardSkinLibrary _skins;

        GameObject _root;
        RectTransform _cardLayer;
        Image _plateEdge;
        Text _detail;

        Action<int> _onPick;
        Action _onCancel;
        bool _stale;   // the copies no longer match the board: respawn them

        /// <summary>One copy on screen: the board (or hand) card it sits over.</summary>
        class Copy
        {
            public int InstanceId;
            public RectTransform Holder;
            public Image Halo;   // null = the spell itself, shown but not clickable
        }
        readonly List<Copy> _copies = new List<Copy>();

        public bool IsOpen { get; private set; }

        public void Build(BoardView board, CardDatabase db, CardSkinLibrary skins, Action<int> onPick, Action onCancel)
        {
            _board = board;
            _db = db;
            _skins = skins;
            _onPick = onPick;
            _onCancel = onCancel;

            _root = UiKit.NewCanvas("SacrificePickerCanvas", SortingOrder);

            // Takes the click for everything that isn't a candidate: the board
            // underneath is inert for as long as this is up.
            var dim = UiKit.Fill(_root.transform, "Dim").gameObject.AddComponent<Image>();
            dim.color = new Color(0f, 0f, 0f, DimAlpha);
            dim.raycastTarget = true;

            var bottom = new Vector2(0.5f, 0f);
            var edge = UiKit.Rect(_root.transform, "Plate", bottom, new Vector2(0f, PlateBottom), new Vector2(PlateW, PlateH));
            _plateEdge = UiKit.Rounded(edge, HaloColor, 16f);
            var plate = UiKit.Fill(edge, "Face", 3f);
            UiKit.Rounded(plate, PlateColor, 14f);

            var topLeft = new Vector2(0f, 1f);
            UiKit.Label(plate, "Title", "CHOOSE A GUY TO SACRIFICE", 28, UiKit.Bad,
                        topLeft, new Vector2(24f, -12f), new Vector2(640f, 42f),
                        TextAnchor.MiddleCenter, FontStyle.Bold);
            _detail = UiKit.Label(plate, "Detail", "", 17, UiKit.Ink,
                                  topLeft, new Vector2(24f, -56f), new Vector2(640f, 66f),
                                  TextAnchor.UpperCenter);
            _detail.horizontalOverflow = HorizontalWrapMode.Wrap;
            UiKit.Button(plate, "Cancel", "CANCEL", UiKit.Quiet,
                         new Vector2(1f, 0.5f), new Vector2(-24f, 0f), new Vector2(180f, 60f),
                         () => _onCancel?.Invoke());

            _cardLayer = UiKit.Fill(_root.transform, "Cards");
            _root.SetActive(false);
        }

        /// <summary>Puts the prompt up. The cards follow on the next Tick.</summary>
        public void Open(string detail)
        {
            _detail.text = detail;
            IsOpen = true;
            _stale = true;
            _root.SetActive(true);
        }

        public void Close()
        {
            IsOpen = false;
            ClearCopies();
            if (_root != null) _root.SetActive(false);
        }

        /// <summary>The board was just redrawn: stats may differ, so copy the cards again.</summary>
        public void MarkStale() => _stale = true;

        /// <summary>
        /// Every frame while open, with the CURRENT instances (an online guest's
        /// state is replaced wholesale, so last frame's objects may be dead).
        /// While the board plays an animation its cards move about, so the whole
        /// prompt steps aside until that's done (the board blocks its own input).
        /// </summary>
        public void Tick(CardInstance spell, List<CardInstance> candidates, bool boardBusy)
        {
            if (!IsOpen) return;
            if (_root.activeSelf == boardBusy) _root.SetActive(!boardBusy);
            if (boardBusy) return;

            if (_stale)
            {
                _stale = false;
                ClearCopies();
                Canvas.ForceUpdateCanvases();   // both canvases laid out before positions are read
                AddCopy(spell, pickable: false);
                foreach (var guy in candidates) AddCopy(guy, pickable: true);
            }

            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * HaloPulseSpeed);
            var glow = HaloColor;
            glow.a = Mathf.Lerp(0.6f, 1f, pulse);
            _plateEdge.color = glow;

            foreach (var copy in _copies)
            {
                if (copy.Halo == null) continue;   // the spell sits in its fixed spot by the plate
                var real = _board.FindCardView(copy.InstanceId);
                copy.Holder.gameObject.SetActive(real != null);
                if (real == null) continue;
                copy.Holder.position = real.position;   // overlay canvases share screen space
                copy.Halo.color = glow;
            }
        }

        void AddCopy(CardInstance card, bool pickable)
        {
            var real = card == null ? null : _board.FindCardView(card.InstanceId);
            if (real == null) return;

            // Same size as the card it stands in for, whatever scale the board uses.
            float scale = real.localScale.x;
            Vector2 size = real.sizeDelta * scale;
            var centre = new Vector2(0.5f, 0.5f);

            RectTransform holder;
            Image halo = null;
            if (pickable)
            {
                holder = UiKit.Rect(_cardLayer, "Candidate", centre, Vector2.zero, size + Vector2.one * (HaloPad * 2f));
                halo = UiKit.Rounded(holder, HaloColor, 12f, raycast: true);
                var button = holder.gameObject.AddComponent<Button>();
                button.targetGraphic = halo;
                int id = card.InstanceId;
                button.onClick.AddListener(() => _onPick?.Invoke(id));
            }
            else
            {
                // The spell being cast, bright beside the plate (its card in hand is under the dim).
                holder = UiKit.Rect(_cardLayer, "Spell", new Vector2(0.5f, 0f),
                                    new Vector2(-(PlateW * 0.5f + 18f), 12f), size, new Vector2(1f, 0f));
            }

            var view = CardViewFactory.Spawn(card, holder, _db, _skins, inPlay: pickable);   // the guys are on the board
            if (view != null)
            {
                var rect = (RectTransform)view.transform;
                rect.anchorMin = rect.anchorMax = rect.pivot = centre;
                rect.anchoredPosition = Vector2.zero;
                rect.sizeDelta = real.sizeDelta;
                rect.localScale = new Vector3(scale, scale, 1f);
                view.gameObject.AddComponent<CanvasGroup>().blocksRaycasts = false;   // the holder takes the click
            }
            _copies.Add(new Copy { InstanceId = card.InstanceId, Holder = holder, Halo = halo });
        }

        void ClearCopies()
        {
            foreach (var copy in _copies)
            {
                if (copy.Holder == null) continue;
                copy.Holder.gameObject.SetActive(false);   // hidden now; Destroy is end-of-frame
                UnityEngine.Object.Destroy(copy.Holder.gameObject);
            }
            _copies.Clear();
        }

        /// <summary>Esc or a right click this frame.</summary>
        public static bool CancelPressed()
        {
#if ENABLE_INPUT_SYSTEM
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            var mouse = UnityEngine.InputSystem.Mouse.current;
            return (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) ||
                   (mouse != null && mouse.rightButton.wasPressedThisFrame);
#else
            return UnityEngine.Input.GetKeyDown(KeyCode.Escape) || UnityEngine.Input.GetMouseButtonDown(1);
#endif
        }
    }
}
