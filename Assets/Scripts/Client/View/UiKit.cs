using System;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The small set of building blocks the online screens share (room, match
    /// overlay, Play Online): one palette, rounded panels, buttons that light up
    /// on hover, and text inputs — so every new screen looks like one product.
    /// All absolute layout (anchor + position + size), same as BoardView.
    /// </summary>
    public static class UiKit
    {
        // ---- palette (matches BoardView / the turn box) ----
        public static readonly Color Ink = new Color(0.96f, 0.97f, 1f);
        public static readonly Color InkDim = new Color(0.62f, 0.66f, 0.76f);
        public static readonly Color Panel = new Color(0.07f, 0.08f, 0.115f, 0.96f);
        public static readonly Color PanelRaised = new Color(0.10f, 0.115f, 0.16f, 0.98f);
        public static readonly Color Field = new Color(1f, 1f, 1f, 0.07f);
        public static readonly Color Quiet = new Color(0.20f, 0.22f, 0.28f);
        public static readonly Color Primary = new Color(0.25f, 0.52f, 0.95f);
        public static readonly Color Go = new Color(0.20f, 0.60f, 0.36f);
        public static readonly Color Danger = new Color(0.72f, 0.27f, 0.25f);
        public static readonly Color You = new Color(0.30f, 0.60f, 1f);
        public static readonly Color Them = new Color(0.94f, 0.40f, 0.36f);
        public static readonly Color Good = new Color(0.46f, 0.86f, 0.56f);
        public static readonly Color Warn = new Color(1f, 0.74f, 0.32f);
        public static readonly Color Bad = new Color(1f, 0.48f, 0.45f);

        /// <summary>UiSprites.Rounded's corner radius in px.</summary>
        private const float SpriteCornerPx = 16f;

        /// <summary>A full-screen overlay canvas at the 1920x1080 reference size.</summary>
        public static GameObject NewCanvas(string name, int sortingOrder)
        {
            var go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            return go;
        }

        /// <summary>A rect pinned to <paramref name="anchor"/> of its parent, its
        /// own <paramref name="pivot"/> (default: same as the anchor) at <paramref name="pos"/>.</summary>
        public static RectTransform Rect(Transform parent, string name, Vector2 anchor, Vector2 pos, Vector2 size,
                                         Vector2? pivot = null)
        {
            var rect = BoardView.AddRect(parent, name, anchor, anchor);
            rect.pivot = pivot ?? anchor;
            rect.sizeDelta = size;
            rect.anchoredPosition = pos;
            return rect;
        }

        /// <summary>A rect filling its parent, inset by <paramref name="inset"/> on every side.</summary>
        public static RectTransform Fill(Transform parent, string name, float inset = 0f)
        {
            var rect = BoardView.AddRect(parent, name, Vector2.zero, Vector2.one);
            rect.offsetMin = new Vector2(inset, inset);
            rect.offsetMax = new Vector2(-inset, -inset);
            return rect;
        }

        public static Image Rounded(RectTransform rect, Color color, float radius = 12f, bool raycast = false)
        {
            // (Not `??`: in the Editor a missing component comes back as a fake-null object.)
            var image = rect.gameObject.GetComponent<Image>();
            if (image == null) image = rect.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(image, color, SpriteCornerPx / Mathf.Max(1f, radius));
            image.raycastTarget = raycast;
            return image;
        }

        /// <summary>A label filling <paramref name="rect"/>.</summary>
        public static Text Label(RectTransform rect, string text, int size, Color color,
                                 TextAnchor align = TextAnchor.MiddleLeft, FontStyle style = FontStyle.Normal)
        {
            var label = BoardView.AddLabel(rect, "Text", Vector2.zero, Vector2.one, size, align);
            label.text = text;
            label.color = color;
            label.fontStyle = style;
            return label;
        }

        /// <summary>A positioned label (its own rect).</summary>
        public static Text Label(Transform parent, string name, string text, int size, Color color,
                                 Vector2 anchor, Vector2 pos, Vector2 boxSize,
                                 TextAnchor align = TextAnchor.MiddleLeft, FontStyle style = FontStyle.Normal)
        {
            var rect = Rect(parent, name, anchor, pos, boxSize);
            return Label(rect, text, size, color, align, style);
        }

        /// <summary>A rounded button: dims slightly at rest and brightens on hover,
        /// so it reads as clickable without a border.</summary>
        public static Button Button(Transform parent, string name, string label, Color color,
                                    Vector2 anchor, Vector2 pos, Vector2 size, Action onClick,
                                    int fontSize = 20, float radius = 12f)
        {
            var rect = Rect(parent, name, anchor, pos, size);
            var image = Rounded(rect, color, radius, raycast: true);
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            var colors = button.colors;
            colors.normalColor = new Color(0.9f, 0.9f, 0.9f, 1f);
            colors.highlightedColor = Color.white;
            colors.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f);
            colors.selectedColor = colors.normalColor;
            colors.disabledColor = new Color(0.55f, 0.55f, 0.55f, 0.55f);
            colors.fadeDuration = 0.08f;
            button.colors = colors;
            if (onClick != null) button.onClick.AddListener(() => onClick());

            var text = Label(rect, label, fontSize, Ink, TextAnchor.MiddleCenter, FontStyle.Bold);
            text.name = "Label";
            return button;
        }

        public static Text LabelOf(Button button) => button.GetComponentInChildren<Text>(true);

        /// <summary>Recolours / relabels / enables a button built by Button().</summary>
        public static void SetButton(Button button, bool interactable, Color? color = null, string label = null)
        {
            button.interactable = interactable;
            if (color.HasValue && button.targetGraphic is Image image) image.color = color.Value;
            if (label != null) LabelOf(button).text = label;
        }

        /// <summary>A single-line text field with a placeholder.</summary>
        public static InputField Input(Transform parent, string name, string placeholder,
                                       Vector2 anchor, Vector2 pos, Vector2 size, int fontSize = 18)
        {
            var rect = Rect(parent, name, anchor, pos, size);
            var background = Rounded(rect, Field, 10f, raycast: true);
            var input = rect.gameObject.AddComponent<InputField>();
            input.targetGraphic = background;

            var hint = BoardView.AddLabel(rect, "Placeholder", Vector2.zero, Vector2.one, fontSize, TextAnchor.MiddleLeft);
            hint.text = placeholder;
            hint.fontStyle = FontStyle.Italic;
            hint.color = new Color(1f, 1f, 1f, 0.35f);
            Inset(hint.rectTransform, 14f);

            var text = BoardView.AddLabel(rect, "Text", Vector2.zero, Vector2.one, fontSize, TextAnchor.MiddleLeft);
            text.supportRichText = false;
            text.color = Ink;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            Inset(text.rectTransform, 14f);

            input.textComponent = text;
            input.placeholder = hint;
            input.lineType = InputField.LineType.SingleLine;
            input.customCaretColor = true;
            input.caretColor = Ink;
            input.selectionColor = new Color(0.30f, 0.60f, 1f, 0.45f);
            return input;
        }

        private static void Inset(RectTransform rect, float x)
        {
            rect.offsetMin = new Vector2(x, rect.offsetMin.y);
            rect.offsetMax = new Vector2(-x, rect.offsetMax.y);
        }

        // ------------------------------------------------------------------
        // Text that never overlaps
        // ------------------------------------------------------------------

        /// <summary>
        /// Puts <paramref name="text"/> on ONE line no wider than
        /// <paramref name="maxWidth"/>: shortened with "…" if it would spill —
        /// for names and other single-line labels in fixed-size spots.
        /// </summary>
        public static void SetFitted(Text label, string text, float maxWidth)
        {
            text = text ?? "";
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.text = text;
            if (maxWidth <= 0f || label.font == null) return;

            var settings = label.GetGenerationSettings(Vector2.zero);
            var generator = label.cachedTextGeneratorForLayout;
            float Width(string s) => generator.GetPreferredWidth(s, settings) / Mathf.Max(0.0001f, label.pixelsPerUnit);
            if (Width(text) <= maxWidth) return;

            string shortened = text;
            while (shortened.Length > 1 && Width(shortened + "…") > maxWidth)
                shortened = shortened.Substring(0, shortened.Length - 1);
            label.text = shortened.TrimEnd() + "…";
        }

        /// <summary>Breaks any run of more than <paramref name="maxRun"/> characters
        /// without a space (a pasted link, "aaaaaaa...") so wrapped text can't run
        /// out of its box sideways.</summary>
        public static string BreakLongWords(string text, int maxRun = 28)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var sb = new System.Text.StringBuilder(text.Length + 8);
            int run = 0;
            foreach (char c in text)
            {
                run = char.IsWhiteSpace(c) ? 0 : run + 1;
                if (run > maxRun) { sb.Append(' '); run = 1; }
                sb.Append(c);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------
        // Flow layout: cards whose rows size themselves (no fixed text heights)
        // ------------------------------------------------------------------

        /// <summary>
        /// A rounded card that grows to fit its rows: a vertical layout that
        /// asks every child its height — a wrapping label simply gets taller,
        /// pushing what's below it down instead of overlapping it.
        /// </summary>
        public static RectTransform Card(Transform parent, string name, Vector2 anchor, Vector2 pos, float width,
                                         int padding = 28, float spacing = 10f, Color? color = null)
        {
            var card = Rect(parent, name, anchor, pos, new Vector2(width, 100f));
            Rounded(card, color ?? Panel, 20f, raycast: true);
            var layout = card.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(padding, padding, padding, padding);
            layout.spacing = spacing;
            layout.childAlignment = TextAnchor.UpperLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            card.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return card;
        }

        /// <summary>A wrapping label in a flow layout: as tall as its text needs.</summary>
        public static Text FlowLabel(Transform parent, string name, string text, int size, Color color,
                                     FontStyle style = FontStyle.Normal, TextAnchor align = TextAnchor.UpperLeft)
        {
            var rect = BoardView.AddRect(parent, name, Vector2.zero, Vector2.zero);
            var label = rect.gameObject.AddComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = size;
            label.fontStyle = style;
            label.alignment = align;
            label.color = color;
            label.text = text;
            label.supportRichText = true;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.raycastTarget = false;
            return label;
        }

        /// <summary>A fixed-height row in a flow layout (for buttons, fields, custom rows).</summary>
        public static RectTransform FlowRow(Transform parent, string name, float height)
        {
            var rect = BoardView.AddRect(parent, name, Vector2.zero, Vector2.zero);
            var element = rect.gameObject.AddComponent<LayoutElement>();
            element.minHeight = height;
            element.preferredHeight = height;
            return rect;
        }

        public static Button FlowButton(Transform parent, string name, string label, Color color, float height,
                                        Action onClick, int fontSize = 20)
        {
            var row = FlowRow(parent, name, height);
            var button = Button(row, "Button", label, color, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, onClick, fontSize);
            var rect = (RectTransform)button.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return button;
        }

        /// <summary>Empty space in a flow layout.</summary>
        public static void FlowGap(Transform parent, float height) => FlowRow(parent, "Gap", height);

        /// <summary>
        /// A vertical scroll area filling its parent (inset it through the returned
        /// ScrollRect's transform). Put rows in <paramref name="content"/>: it's a
        /// flow layout, as tall as what's in it. Give it a GridLayoutGroup instead
        /// by passing <paramref name="grid"/>.
        /// </summary>
        public static ScrollRect Scroll(Transform parent, string name, out RectTransform content, float spacing = 6f,
                                        Vector2? grid = null)
        {
            var view = Fill(parent, name);
            var catcher = view.gameObject.AddComponent<Image>();
            catcher.color = Color.clear;   // invisible, but catches the wheel and drags
            view.gameObject.AddComponent<RectMask2D>();
            var scroll = view.gameObject.AddComponent<ScrollRect>();

            content = BoardView.AddRect(view, "Content", new Vector2(0f, 1f), new Vector2(1f, 1f));
            content.pivot = new Vector2(0.5f, 1f);
            if (grid.HasValue)
            {
                var cells = content.gameObject.AddComponent<GridLayoutGroup>();
                cells.cellSize = grid.Value;
                cells.spacing = new Vector2(spacing, spacing);
                cells.childAlignment = TextAnchor.UpperCenter;
            }
            else
            {
                var column = content.gameObject.AddComponent<VerticalLayoutGroup>();
                column.spacing = spacing;
                column.childControlWidth = column.childControlHeight = true;
                column.childForceExpandWidth = true;
                column.childForceExpandHeight = false;
            }
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            scroll.content = content;
            scroll.viewport = view;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 40f;
            return scroll;
        }

        /// <summary>The backdrop every menu screen shares: the lit table, dimmed.
        /// Takes the clicks, so nothing behind the screen does.</summary>
        public static void MenuBackground(Transform canvas)
        {
            var image = Fill(canvas, "Background").gameObject.AddComponent<Image>();
            image.sprite = UiSprites.Load("fx/board_bg");
            image.color = image.sprite != null ? new Color(0.62f, 0.64f, 0.70f) : new Color(0.06f, 0.07f, 0.09f);
            image.raycastTarget = true;
        }

        /// <summary>A menu screen's heading, top centre.</summary>
        public static void ScreenTitle(Transform screen, string text, string subtitle = null)
        {
            Label(screen, "Title", text, 40, Ink, new Vector2(0.5f, 1f), new Vector2(0f, -40f),
                  new Vector2(1000f, 56f), TextAnchor.MiddleCenter, FontStyle.Bold);
            if (subtitle != null)
                Label(screen, "Subtitle", subtitle, 17, InkDim, new Vector2(0.5f, 1f), new Vector2(0f, -96f),
                      new Vector2(1000f, 26f), TextAnchor.MiddleCenter);
        }

        /// <summary>The Back button every menu screen has, top left.</summary>
        public static Button BackButton(Transform screen, Action onClick) =>
            Button(screen, "Back", "‹  Back", Quiet, new Vector2(0f, 1f), new Vector2(40f, -40f),
                   new Vector2(150f, 46f), onClick, 18);

        /// <summary>Removes everything under a rect, hidden at once (Destroy itself
        /// waits for the end of the frame).</summary>
        public static void Clear(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                var child = parent.GetChild(i).gameObject;
                child.SetActive(false);
                UnityEngine.Object.Destroy(child);
            }
        }

        /// <summary>Stretches a rect over its whole parent, inset left/right.</summary>
        public static void Stretch(RectTransform rect, float left = 0f, float right = 0f)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(left, 0f);
            rect.offsetMax = new Vector2(-right, 0f);
        }

        /// <summary>A round avatar: a tinted disc with an initial in it.</summary>
        public static Text Avatar(Transform parent, string name, Vector2 anchor, Vector2 pos, float size, Color color,
                                  out Image disc)
        {
            var rect = Rect(parent, name, anchor, pos, new Vector2(size, size));
            disc = Rounded(rect, color, size * 0.5f);
            return Label(rect, "", Mathf.RoundToInt(size * 0.46f), Ink, TextAnchor.MiddleCenter, FontStyle.Bold);
        }

        /// <summary>The first letter of a name, for an avatar ("?" if none).</summary>
        public static string Initial(string name)
        {
            foreach (char c in name ?? "")
                if (char.IsLetterOrDigit(c)) return char.ToUpperInvariant(c).ToString();
            return "?";
        }

        /// <summary>Hex for rich-text colour tags.</summary>
        public static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);

        /// <summary>Makes player-typed text safe inside rich text (no tags).</summary>
        public static string Plain(string text) => (text ?? "").Replace("<", "‹").Replace(">", "›");

        /// <summary>Enter (or keypad Enter) went down this frame — for chat boxes.</summary>
        public static bool EnterPressed()
        {
#if ENABLE_INPUT_SYSTEM
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            return keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame);
#else
            return UnityEngine.Input.GetKeyDown(KeyCode.Return) || UnityEngine.Input.GetKeyDown(KeyCode.KeypadEnter);
#endif
        }
    }
}
