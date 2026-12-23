using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// Swipe-to-decide for the draft card (Reels / Tinder style): drag it right
    /// to KEEP, left to CUT. The card follows your finger and tilts toward where
    /// it's going while a KEEP / CUT stamp fades in; let go past the threshold and
    /// it's decided, short of it and the card springs back. A direction you can't
    /// take (no keeps or cuts left) only gives a little and never commits.
    /// </summary>
    public class DraftSwipe : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        public RectTransform Card;     // the rect the card view lives in; moved by the swipe
        public Text KeepStamp;
        public Text CutStamp;
        public Func<bool> CanKeep, CanCut;
        public Func<bool> Keep, Cut;   // true if the decision went through
        public Action<bool> Dragging;  // a swipe started (true) or was let go (false)

        const float Threshold = 170f;   // px of swipe that decides
        const float Resist = 0.25f;     // how much a blocked direction still gives

        float _offset;                  // current horizontal swipe, px
        float _dragStartX;
        bool _dragging;

        /// <summary>A new card is up: back to the centre, no stamps.</summary>
        public void ResetCard()
        {
            _offset = 0f;
            _dragging = false;
            Apply();
        }

        float PointerX(PointerEventData e)
        {
            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                (RectTransform)transform, e.position, e.pressEventCamera, out var p);
            return p.x;
        }

        public void OnBeginDrag(PointerEventData e)
        {
            _dragging = true;
            _dragStartX = PointerX(e) - _offset;
            Dragging?.Invoke(true);
        }

        public void OnDrag(PointerEventData e)
        {
            if (!_dragging) return;
            float raw = PointerX(e) - _dragStartX;
            bool allowed = raw >= 0f ? (CanKeep?.Invoke() ?? false) : (CanCut?.Invoke() ?? false);
            _offset = allowed ? raw : raw * Resist;
            Apply();
        }

        public void OnEndDrag(PointerEventData e)
        {
            _dragging = false;
            Dragging?.Invoke(false);
            bool decided = false;
            if (_offset >= Threshold && (CanKeep?.Invoke() ?? false)) decided = Keep?.Invoke() ?? false;
            else if (_offset <= -Threshold && (CanCut?.Invoke() ?? false)) decided = Cut?.Invoke() ?? false;
            if (decided) ResetCard();   // the next card arrives centred
        }

        void Update()
        {
            if (_dragging || Mathf.Approximately(_offset, 0f)) return;
            _offset = Mathf.Lerp(_offset, 0f, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 14f));   // spring back
            if (Mathf.Abs(_offset) < 0.5f) _offset = 0f;
            Apply();
        }

        void Apply()
        {
            if (Card != null)
            {
                Card.anchoredPosition = new Vector2(_offset, -Mathf.Abs(_offset) * 0.06f);
                Card.localRotation = Quaternion.Euler(0f, 0f, -_offset * 0.045f);
            }
            float k = Mathf.Clamp01(Mathf.Abs(_offset) / Threshold);
            SetAlpha(KeepStamp, _offset > 0f ? k : 0f);
            SetAlpha(CutStamp, _offset < 0f ? k : 0f);
        }

        static void SetAlpha(Text text, float a)
        {
            if (text == null) return;
            var c = text.color;
            c.a = a;
            text.color = c;
        }
    }
}
