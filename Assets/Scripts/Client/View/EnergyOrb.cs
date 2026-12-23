using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// A player's energy as one big glowing ball: what's left in large digits, the
    /// maximum smaller beside it. Energy decides every play, so it has to be
    /// readable without looking for it. It pops when the number changes and goes
    /// grey at 0, so "can I still do something?" is answered from the corner of
    /// your eye. Display only: it shows whatever number it is handed.
    /// </summary>
    public class EnergyOrb : MonoBehaviour
    {
        // easily changeable
        const float NumberShare = 0.41f;    // digit height, as a share of the orb's size
        const float MaxShare = 0.19f;       // the "/12" beside it
        const float CaptionShare = 0.085f;  // the word ENERGY underneath
        const int MinCaptionSize = 13;      // smaller than this isn't readable, so it's left out
        const float PopSeconds = 0.28f;
        const float PopScale = 0.16f;       // how much bigger the orb gets at the top of a pop
        static readonly Color FullColor = new Color(0.30f, 0.60f, 1f);
        static readonly Color EmptyColor = new Color(0.34f, 0.37f, 0.45f);
        static readonly Color NumberColor = Color.white;
        static readonly Color EmptyNumberColor = new Color(0.78f, 0.80f, 0.86f);

        const int BallPixels = 256;

        static Sprite _ball;

        RectTransform _body;
        Image _image, _glow;
        Text _number;
        int _numberSize, _maxSize;
        int _shownPlayer = -1, _shownEnergy;
        float _pop;   // seconds left of the current pop

        public static EnergyOrb Create(Transform parent, string name, Vector2 anchor, Vector2 centre, float size)
        {
            var root = BoardView.AddRect(parent, name, anchor, anchor);
            root.anchoredPosition = centre;
            root.sizeDelta = new Vector2(size, size);
            var orb = root.gameObject.AddComponent<EnergyOrb>();
            orb.Build(root, size);
            return orb;
        }

        void Build(RectTransform root, float size)
        {
            // The pop scales this child, never the root, so nothing that measures
            // the orb sees it breathe.
            _body = BoardView.AddRect(root, "Body", Vector2.zero, Vector2.one);

            var glow = BoardView.AddRect(_body, "Glow", Vector2.zero, Vector2.one);
            glow.offsetMin = Vector2.one * (-size * 0.12f);
            glow.offsetMax = Vector2.one * (size * 0.12f);
            _glow = glow.gameObject.AddComponent<Image>();
            _glow.sprite = UiSprites.Glow;
            _glow.enabled = _glow.sprite != null;
            _glow.raycastTarget = false;

            _image = BoardView.AddRect(_body, "Ball", Vector2.zero, Vector2.one).gameObject.AddComponent<Image>();
            _image.sprite = Ball;
            _image.raycastTarget = false;   // never in the way of a card being dragged

            _numberSize = Mathf.RoundToInt(size * NumberShare);
            _maxSize = Mathf.RoundToInt(size * MaxShare);
            int captionSize = Mathf.RoundToInt(size * CaptionShare);
            bool hasCaption = captionSize >= MinCaptionSize;

            _number = BoardView.AddLabel(_body, "Number", Vector2.zero, Vector2.one, _numberSize, TextAnchor.MiddleCenter);
            _number.fontStyle = FontStyle.Bold;
            if (hasCaption) _number.rectTransform.anchoredPosition = new Vector2(0f, size * 0.05f);
            AddShadow(_number, size);

            if (!hasCaption) return;
            var caption = BoardView.AddLabel(_body, "Caption", new Vector2(0f, 0.14f), new Vector2(1f, 0.26f),
                                             captionSize, TextAnchor.MiddleCenter);
            caption.text = "ENERGY";
            caption.fontStyle = FontStyle.Bold;
            caption.color = new Color(1f, 1f, 1f, 0.85f);
        }

        static void AddShadow(Text text, float size)
        {
            var shadow = text.gameObject.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0.04f, 0.14f, 0.75f);
            shadow.effectDistance = new Vector2(size * 0.012f, -size * 0.018f);
        }

        /// <summary>Shows this player's energy. Pops only when the same player's
        /// number moved: handing the seat over in hot-seat isn't a change.</summary>
        public void Show(int playerId, int energy, int max)
        {
            if (playerId == _shownPlayer && energy != _shownEnergy) _pop = PopSeconds;
            _shownPlayer = playerId;
            _shownEnergy = energy;

            bool empty = energy <= 0;
            _number.text = $"{energy}<size={_maxSize}>/{max}</size>";
            _number.color = empty ? EmptyNumberColor : NumberColor;
            _image.color = empty ? EmptyColor : FullColor;
            var glow = FullColor;
            glow.a = empty ? 0f : 0.45f;
            _glow.color = glow;
        }

        void Update()
        {
            if (_pop <= 0f) return;
            _pop = Mathf.Max(0f, _pop - Time.unscaledDeltaTime);
            float rise = Mathf.Sin(_pop / PopSeconds * Mathf.PI);   // up, then back to exactly 1
            _body.localScale = Vector3.one * (1f + PopScale * rise);
        }

        void OnDisable()
        {
            _pop = 0f;
            if (_body != null) _body.localScale = Vector3.one;
        }

        // ------------------------------------------------------------------
        // The ball itself
        // ------------------------------------------------------------------

        /// <summary>A shaded white ball drawn once in code and tinted by the Image,
        /// so the orb needs no art file and stays round at any size.</summary>
        static Sprite Ball
        {
            get
            {
                if (_ball != null) return _ball;
                var tex = new Texture2D(BallPixels, BallPixels, TextureFormat.RGBA32, true)
                {
                    name = "EnergyOrb (runtime)",
                    wrapMode = TextureWrapMode.Clamp,
                };
                var pixels = new Color[BallPixels * BallPixels];
                float r = BallPixels * 0.5f;
                for (int y = 0; y < BallPixels; y++)
                for (int x = 0; x < BallPixels; x++)
                {
                    float dx = (x + 0.5f - r) / r, dy = (y + 0.5f - r) / r;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);

                    // Dark enough in the middle for white digits, a bright rim round it.
                    float lit = Mathf.Lerp(0.38f, 0.70f, (dy + 1f) * 0.5f);
                    float shade = lit * Mathf.Lerp(1f, 0.72f, dist * dist);
                    float rim = Mathf.SmoothStep(0f, 1f, (dist - 0.88f) / 0.03f);
                    shade = Mathf.Lerp(shade, 1f, rim);

                    float alpha = Mathf.Clamp01((1f - dist) * r);   // one soft pixel of edge
                    pixels[y * BallPixels + x] = new Color(shade, shade, shade, alpha);
                }
                tex.SetPixels(pixels);
                tex.Apply(true, true);
                _ball = Sprite.Create(tex, new Rect(0, 0, BallPixels, BallPixels), new Vector2(0.5f, 0.5f));
                return _ball;
            }
        }
    }
}
