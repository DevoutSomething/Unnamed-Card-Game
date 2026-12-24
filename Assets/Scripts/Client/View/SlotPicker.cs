using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// "CHOOSE WHERE IT GOES": the pick a spell that moves a guy (Shadow Step) asks
    /// for after it has been aimed. Its own canvas just above the board, built like
    /// SacrificePicker: a dim layer that swallows every click, a glowing button over
    /// each slot you may pick, a ring around the guy that's moving, and a plate
    /// across the hand with a Cancel button.
    ///
    /// Display only. Which slots may be picked, and when the pick is off, is decided
    /// by GameController.Move.cs; nothing reaches the server until a slot is clicked.
    /// </summary>
    public class SlotPicker
    {
        // ---- easily changeable ----
        const int SortingOrder = 5;           // above the board (0), below shop / draft / overlays (10+)
        const float DimAlpha = 0.4f;          // lighter than a sacrifice: you're judging the whole board
        const float GlowPulseSpeed = 4f;
        const float RingPad = 5f;             // the frame around the moving guy, px
        const float PlateW = 900f, PlateH = 136f;
        const float PlateBottom = 44f;        // over the hand strip, so it never covers a lane
        static readonly Color SlotColor = new Color(0.35f, 1f, 0.45f, 1f);   // the board's "legal" green
        static readonly Color RingColor = new Color(1f, 0.9f, 0.3f, 0.55f);  // see-through: the guy is under it
        static readonly Color PlateColor = new Color(0.06f, 0.07f, 0.11f, 1f);

        BoardView _board;
        GameObject _root;
        RectTransform _slotLayer;
        RectTransform _ring;
        Image _plateEdge;
        Text _detail;

        Action<int, int> _onPick;
        Action _onCancel;

        // The board's own slots, looked up on each Open. Which player a slot belongs
        // to is set on every redraw, so that part is read live.
        SlotDropTarget[] _boardSlots = Array.Empty<SlotDropTarget>();

        // One button per slot, made the first time it's needed and then reused.
        readonly Dictionary<(int lane, int slot), Image> _buttons = new Dictionary<(int lane, int slot), Image>();

        public bool IsOpen { get; private set; }

        public void Build(BoardView board, Action<int, int> onPick, Action onCancel)
        {
            _board = board;
            _onPick = onPick;
            _onCancel = onCancel;

            _root = UiKit.NewCanvas("SlotPickerCanvas", SortingOrder);

            // Takes the click for everything that isn't a slot on offer: the board
            // underneath is inert for as long as this is up.
            var dim = UiKit.Fill(_root.transform, "Dim").gameObject.AddComponent<Image>();
            dim.color = new Color(0f, 0f, 0f, DimAlpha);
            dim.raycastTarget = true;

            _slotLayer = UiKit.Fill(_root.transform, "Slots");
            _ring = UiKit.Rect(_slotLayer, "Mover", new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            UiKit.Rounded(_ring, RingColor, 12f);

            var bottom = new Vector2(0.5f, 0f);
            var edge = UiKit.Rect(_root.transform, "Plate", bottom, new Vector2(0f, PlateBottom), new Vector2(PlateW, PlateH));
            _plateEdge = UiKit.Rounded(edge, SlotColor, 16f);
            var plate = UiKit.Fill(edge, "Face", 3f);
            UiKit.Rounded(plate, PlateColor, 14f);

            var topLeft = new Vector2(0f, 1f);
            UiKit.Label(plate, "Title", "CHOOSE WHERE IT GOES", 28, SlotColor,
                        topLeft, new Vector2(24f, -12f), new Vector2(640f, 42f),
                        TextAnchor.MiddleCenter, FontStyle.Bold);
            _detail = UiKit.Label(plate, "Detail", "", 17, UiKit.Ink,
                                  topLeft, new Vector2(24f, -56f), new Vector2(640f, 66f),
                                  TextAnchor.UpperCenter);
            _detail.horizontalOverflow = HorizontalWrapMode.Wrap;
            UiKit.Button(plate, "Cancel", "CANCEL", UiKit.Quiet,
                         new Vector2(1f, 0.5f), new Vector2(-24f, 0f), new Vector2(180f, 60f),
                         () => _onCancel?.Invoke());

            _root.SetActive(false);
        }

        /// <summary>Puts the prompt up. The slots follow on the next Tick.</summary>
        public void Open(string detail)
        {
            _boardSlots = UnityEngine.Object.FindObjectsByType<SlotDropTarget>(FindObjectsSortMode.None);
            _detail.text = detail;
            IsOpen = true;
            foreach (var button in _buttons.Values) button.gameObject.SetActive(false);
            _ring.gameObject.SetActive(false);
            _root.SetActive(true);
        }

        public void Close()
        {
            IsOpen = false;
            if (_root != null) _root.SetActive(false);
        }

        /// <summary>
        /// Every frame while open, with the slots empty right now. While the board
        /// plays an animation the whole prompt steps aside until it's done.
        /// </summary>
        public void Tick(int playerId, int moverInstanceId, List<(int lane, int slot)> empty, bool boardBusy)
        {
            if (!IsOpen) return;
            if (_root.activeSelf == boardBusy) _root.SetActive(!boardBusy);
            if (boardBusy) return;

            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * GlowPulseSpeed);
            var edge = SlotColor;
            edge.a = Mathf.Lerp(0.6f, 1f, pulse);
            _plateEdge.color = edge;
            var fill = SlotColor;
            fill.a = Mathf.Lerp(0.25f, 0.5f, pulse);

            foreach (var pair in _buttons)
                if (!empty.Contains(pair.Key)) pair.Value.gameObject.SetActive(false);

            foreach (var target in _boardSlots)
            {
                if (target == null || target.OwnerPlayerId != playerId
                    || !empty.Contains((target.LaneIndex, target.SlotIndex))) continue;
                var real = (RectTransform)target.transform;
                var button = ButtonFor(target.LaneIndex, target.SlotIndex);
                button.gameObject.SetActive(true);
                button.rectTransform.sizeDelta = real.sizeDelta;
                button.rectTransform.position = real.position;   // overlay canvases share screen space
                button.color = fill;
            }

            var mover = _board.FindCardView(moverInstanceId);
            _ring.gameObject.SetActive(mover != null);
            if (mover == null) return;
            _ring.sizeDelta = mover.sizeDelta * mover.localScale.x + Vector2.one * (RingPad * 2f);
            _ring.position = mover.position;
        }

        Image ButtonFor(int lane, int slot)
        {
            if (_buttons.TryGetValue((lane, slot), out var image)) return image;

            var rect = UiKit.Rect(_slotLayer, $"Slot{lane}_{slot}", new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            image = UiKit.Rounded(rect, SlotColor, 10f, raycast: true);
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(() => _onPick?.Invoke(lane, slot));
            _buttons[(lane, slot)] = image;
            return image;
        }
    }
}
