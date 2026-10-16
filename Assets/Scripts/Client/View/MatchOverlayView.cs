using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// What sits above every match screen (board, shop, augment, draft — its
    /// canvas is drawn over all of them):
    ///   - a connection BANNER under the top bar: "Your opponent lost
    ///     connection — waiting for them to rejoin", "Reconnecting...", with the
    ///     buttons that matter right then (End Match, Main Menu...). It can hold
    ///     the board's input while it's up (a guest mid-reconnect can't act).
    ///   - the LEAVE CONFIRMATION opened from the board's Menu button.
    /// Pure view: GameController decides what to say and what the buttons do.
    /// </summary>
    public class MatchOverlayView
    {
        const float BannerW = 900f, BannerH = 58f;
        const float BannerButtonW = 156f, BannerButtonH = 38f;

        GameObject _root;
        GameObject _blocker;   // swallows clicks on the screens below while a banner holds input

        GameObject _banner;
        Image _bannerDot;
        Text _bannerText;
        RectTransform _bannerButtons;
        readonly List<GameObject> _bannerButtonViews = new List<GameObject>();
        Color _tone;
        bool _pulse;
        float _autoHideAt = -1f;

        GameObject _confirm;
        Text _confirmTitle, _confirmBody;
        Button _confirmGo;
        Action _onConfirm;

        public void Build()
        {
            _root = UiKit.NewCanvas("MatchOverlayCanvas", 45);   // over board/shop/draft/augment, under the dev panel

            _blocker = UiKit.Fill(_root.transform, "InputBlocker").gameObject;
            var blockImage = _blocker.AddComponent<Image>();
            blockImage.color = new Color(0f, 0f, 0f, 0.25f);
            blockImage.raycastTarget = true;
            _blocker.SetActive(false);

            BuildBanner();
            BuildConfirm();
        }

        void BuildBanner()
        {
            var rect = UiKit.Rect(_root.transform, "ConnectionBanner", new Vector2(0.5f, 1f),
                                  new Vector2(0f, -56f), new Vector2(BannerW, BannerH));
            UiKit.Rounded(rect, new Color(0.06f, 0.07f, 0.10f, 0.97f), 14f, raycast: true);

            var dot = UiKit.Rect(rect, "Dot", new Vector2(0f, 0.5f), new Vector2(26f, 0f), new Vector2(12f, 12f),
                                 new Vector2(0.5f, 0.5f));
            _bannerDot = UiKit.Rounded(dot, UiKit.Warn, 6f);

            var textRect = UiKit.Rect(rect, "Message", new Vector2(0f, 0.5f), new Vector2(46f, 0f),
                                      new Vector2(BannerW - 46f - 16f, BannerH - 8f), new Vector2(0f, 0.5f));
            _bannerText = UiKit.Label(textRect, "", 18, UiKit.Ink);
            // Up to two lines; anything longer shrinks to fit instead of spilling out of the banner.
            _bannerText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _bannerText.verticalOverflow = VerticalWrapMode.Truncate;
            _bannerText.resizeTextForBestFit = true;
            _bannerText.resizeTextMinSize = 12;
            _bannerText.resizeTextMaxSize = 18;

            _bannerButtons = UiKit.Rect(rect, "Buttons", new Vector2(1f, 0.5f), new Vector2(-10f, 0f),
                                        new Vector2(0f, BannerH), new Vector2(1f, 0.5f));
            _banner = rect.gameObject;
            _banner.SetActive(false);
        }

        void BuildConfirm()
        {
            var dim = UiKit.Fill(_root.transform, "LeaveConfirm");
            var dimImage = dim.gameObject.AddComponent<Image>();
            dimImage.color = new Color(0f, 0f, 0f, 0.6f);
            dimImage.raycastTarget = true;   // modal: nothing behind it takes clicks

            var card = UiKit.Rect(dim, "Card", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(580f, 250f));
            UiKit.Rounded(card, UiKit.PanelRaised, 18f, raycast: true);

            _confirmTitle = UiKit.Label(card, "Title", "", 28, UiKit.Ink, new Vector2(0.5f, 1f), new Vector2(0f, -30f),
                                        new Vector2(520f, 40f), TextAnchor.MiddleCenter, FontStyle.Bold);
            _confirmBody = UiKit.Label(card, "Body", "", 17, UiKit.InkDim, new Vector2(0.5f, 1f), new Vector2(0f, -78f),
                                       new Vector2(500f, 70f), TextAnchor.UpperCenter);
            _confirmBody.horizontalOverflow = HorizontalWrapMode.Wrap;

            UiKit.Button(card, "Stay", "Stay", UiKit.Quiet, new Vector2(0.5f, 0f), new Vector2(-120f, 34f),
                         new Vector2(210f, 54f), HideConfirm);
            _confirmGo = UiKit.Button(card, "Leave", "Leave", UiKit.Danger, new Vector2(0.5f, 0f), new Vector2(120f, 34f),
                                      new Vector2(210f, 54f), () =>
                                      {
                                          var go = _onConfirm;
                                          HideConfirm();
                                          go?.Invoke();
                                      });
            _confirm = dim.gameObject;
            _confirm.SetActive(false);
        }

        // ------------------------------------------------------------------
        // Banner
        // ------------------------------------------------------------------

        /// <param name="tone">The dot's colour: UiKit.Warn (waiting), Bad (lost), Good (all well again).</param>
        /// <param name="pulse">The dot breathes — something is in progress.</param>
        /// <param name="blockInput">Hold clicks on the screens below while it's up.</param>
        /// <param name="autoHideSeconds">0 = stays until replaced or hidden.</param>
        /// <param name="buttons">Left to right; the first is the highlighted one.</param>
        public void ShowBanner(string text, Color tone, bool pulse = false, bool blockInput = false,
                               float autoHideSeconds = 0f, (string label, Action onClick)[] buttons = null)
        {
            buttons = buttons ?? Array.Empty<(string, Action)>();
            _bannerText.text = text;
            _tone = tone;
            _pulse = pulse;
            _bannerDot.color = tone;
            _autoHideAt = autoHideSeconds > 0f ? Time.unscaledTime + autoHideSeconds : -1f;

            foreach (var view in _bannerButtonViews) UnityEngine.Object.Destroy(view);
            _bannerButtonViews.Clear();
            float x = 0f;
            for (int i = buttons.Length - 1; i >= 0; i--)   // right to left, so the first sits leftmost
            {
                var (label, onClick) = buttons[i];
                bool primary = i == 0;
                var button = UiKit.Button(_bannerButtons, label, label, primary ? UiKit.Primary : UiKit.Quiet,
                                          new Vector2(1f, 0.5f), new Vector2(x, 0f),
                                          new Vector2(BannerButtonW, BannerButtonH), onClick, 16, 10f);
                ((RectTransform)button.transform).pivot = new Vector2(1f, 0.5f);
                ((RectTransform)button.transform).anchoredPosition = new Vector2(x, 0f);
                _bannerButtonViews.Add(button.gameObject);
                x -= BannerButtonW + 8f;
            }
            // Leave room for the buttons so a long message wraps instead of running under them.
            var textRect = _bannerText.rectTransform.parent as RectTransform;
            if (textRect != null) textRect.sizeDelta = new Vector2(BannerW - 46f - 16f + x, BannerH - 8f);

            _banner.SetActive(true);
            _blocker.SetActive(blockInput);
        }

        public void HideBanner()
        {
            _banner.SetActive(false);
            _blocker.SetActive(false);
            _autoHideAt = -1f;
        }

        public bool BannerVisible => _banner != null && _banner.activeSelf;

        // ------------------------------------------------------------------
        // Leave confirmation
        // ------------------------------------------------------------------

        public void ShowConfirm(string title, string body, string confirmLabel, Action onConfirm)
        {
            _confirmTitle.text = title;
            _confirmBody.text = body;
            UiKit.LabelOf(_confirmGo).text = confirmLabel;
            _onConfirm = onConfirm;
            _confirm.SetActive(true);
        }

        public void HideConfirm()
        {
            _confirm.SetActive(false);
            _onConfirm = null;
        }

        public void HideAll()
        {
            HideBanner();
            HideConfirm();
        }

        /// <summary>Per frame: the dot breathes, and a timed banner goes away.</summary>
        public void Tick()
        {
            if (_banner == null || !_banner.activeSelf) return;
            if (_autoHideAt > 0f && Time.unscaledTime >= _autoHideAt)
            {
                HideBanner();
                return;
            }
            if (_pulse)
            {
                var c = _tone;
                c.a = 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 4f));
                _bannerDot.color = c;
            }
        }
    }
}
