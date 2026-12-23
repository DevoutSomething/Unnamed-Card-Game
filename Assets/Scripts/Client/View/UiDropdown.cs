using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// A drop-down list in the UiKit style: a button showing the current choice,
    /// and a scrolling list that opens under it (or over it, near the bottom of
    /// the screen). Can offer a search box, and can take several choices at once.
    ///
    /// Built from code with <see cref="Create"/>. The open list hangs off the root
    /// canvas so nothing can clip or cover it; pressing anywhere else closes it,
    /// and so does its screen going away.
    /// </summary>
    public class UiDropdown : MonoBehaviour
    {
        /// <summary>One line of the list. Value is what the code sees ("" is a
        /// fine value, e.g. for "Any"), Label what the player reads.</summary>
        public class Option
        {
            public string Value;
            public string Label;
            public string Detail;   // small dim text on the right, optional
            public Sprite Icon;     // small picture on the left, optional

            public Option(string value, string label, string detail = null, Sprite icon = null)
            {
                Value = value;
                Label = label;
                Detail = detail;
                Icon = icon;
            }
        }

        // Easily changeable
        const float RowH = 40f, IconRowH = 56f;
        const float MaxListH = 420f;
        const float MinListW = 240f;
        const float SearchH = 40f;
        const float Pad = 8f;
        static readonly Color ListColor = new Color(0.10f, 0.115f, 0.16f, 1f);   // opaque: it's read over other things
        static readonly Color RowColor = new Color(1f, 1f, 1f, 0.04f);
        static readonly Color RowOnColor = new Color(0.16f, 0.30f, 0.52f, 1f);

        RectTransform _rect;
        Button _button;
        Image _icon;
        Text _label;
        bool _multi, _search;
        string _placeholder;
        Action _changed;

        readonly List<Option> _options = new List<Option>();
        readonly List<string> _selected = new List<string>();

        /// <summary>What an open list is called under its canvas, so a screen can
        /// tell that a press is about to close one.</summary>
        public const string ListName = "DropdownList";

        RectTransform _popup;
        RectTransform _rows;
        ScrollRect _scroll;
        string _filter = "";

        // ------------------------------------------------------------------
        // Building and using one
        // ------------------------------------------------------------------

        /// <param name="placeholder">Shown while nothing is chosen ("Any class").</param>
        /// <param name="onPick">Told the value a player picks. Never raised by SetSelected.</param>
        public static UiDropdown Create(Transform parent, string name, string placeholder, Vector2 anchor, Vector2 pos,
                                        Vector2 size, Action<string> onPick, bool searchable = false, int fontSize = 18)
        {
            var dropdown = Build(parent, name, placeholder, anchor, pos, size, searchable, fontSize);
            dropdown._changed = () => onPick?.Invoke(dropdown.Selected);
            return dropdown;
        }

        /// <summary>A list where several lines can be ticked; it stays open while
        /// they are. onChange is told everything ticked right now.</summary>
        public static UiDropdown CreateMulti(Transform parent, string name, string placeholder, Vector2 anchor, Vector2 pos,
                                             Vector2 size, Action<IReadOnlyList<string>> onChange,
                                             bool searchable = false, int fontSize = 18)
        {
            var dropdown = Build(parent, name, placeholder, anchor, pos, size, searchable, fontSize);
            dropdown._multi = true;
            dropdown._changed = () => onChange?.Invoke(dropdown.SelectedAll);
            return dropdown;
        }

        static UiDropdown Build(Transform parent, string name, string placeholder, Vector2 anchor, Vector2 pos,
                                Vector2 size, bool searchable, int fontSize)
        {
            var button = UiKit.Button(parent, name, "", UiKit.Quiet, anchor, pos, size, null, fontSize, 10f);
            var dropdown = button.gameObject.AddComponent<UiDropdown>();
            dropdown._rect = (RectTransform)button.transform;
            dropdown._button = button;
            dropdown._placeholder = placeholder;
            dropdown._search = searchable;
            // Space ends the phase in a match and presses a selected button: don't be one.
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(dropdown.Toggle);

            var icon = UiKit.Rect(dropdown._rect, "Icon", new Vector2(0f, 0.5f), new Vector2(6f, 0f),
                                  new Vector2(size.y - 12f, size.y - 12f));
            dropdown._icon = icon.gameObject.AddComponent<Image>();
            dropdown._icon.preserveAspect = true;
            dropdown._icon.raycastTarget = false;
            icon.gameObject.SetActive(false);

            dropdown._label = UiKit.LabelOf(button);
            dropdown._label.alignment = TextAnchor.MiddleLeft;
            dropdown._label.supportRichText = false;
            var arrow = UiKit.Label(dropdown._rect, "Arrow", "▾", fontSize, UiKit.InkDim, new Vector2(1f, 0.5f),
                                    new Vector2(-10f, 0f), new Vector2(20f, size.y), TextAnchor.MiddleCenter);
            arrow.raycastTarget = false;
            dropdown.RefreshHeader();
            return dropdown;
        }

        /// <summary>The single choice, or null for none.</summary>
        public string Selected => _selected.Count > 0 ? _selected[0] : null;

        public IReadOnlyList<string> SelectedAll => _selected;

        public bool IsOpen => _popup != null;

        /// <summary>Replaces the list. Choices that are no longer on it are dropped.</summary>
        public void SetOptions(IEnumerable<Option> options)
        {
            _options.Clear();
            _options.AddRange(options);
            _selected.RemoveAll(value => _options.All(o => o.Value != value));
            RefreshHeader();
            if (IsOpen) FillRows();
        }

        /// <summary>Shows a choice without telling anyone (null = none).</summary>
        public void SetSelected(string value) => SetSelectedAll(value == null ? new string[0] : new[] { value });

        public void SetSelectedAll(IEnumerable<string> values)
        {
            _selected.Clear();
            _selected.AddRange(values.Where(v => _options.Any(o => o.Value == v)).Distinct());
            RefreshHeader();
            if (IsOpen) FillRows();
        }

        /// <summary>Changes one option's picture (a hero's skin, say). An open list
        /// is left alone, and shows it the next time it opens.</summary>
        public void SetIcon(string value, Sprite icon)
        {
            var option = _options.FirstOrDefault(o => o.Value == value);
            if (option == null || option.Icon == icon) return;
            option.Icon = icon;
            RefreshHeader();
        }

        public void SetInteractable(bool on)
        {
            _button.interactable = on;
            if (!on) Close();
        }

        void RefreshHeader()
        {
            var chosen = _options.Where(o => _selected.Contains(o.Value)).ToList();
            var icon = chosen.Count == 1 ? chosen[0].Icon : null;
            _icon.gameObject.SetActive(icon != null);
            _icon.sprite = icon;

            float left = icon != null ? _rect.sizeDelta.y : 14f, right = 32f;
            _label.rectTransform.offsetMin = new Vector2(left, 0f);
            _label.rectTransform.offsetMax = new Vector2(-right, 0f);
            _label.color = chosen.Count > 0 ? UiKit.Ink : UiKit.InkDim;
            float room = _rect.sizeDelta.x - left - right;
            string all = chosen.Count > 0 ? string.Join(", ", chosen.Select(o => o.Label)) : _placeholder;
            UiKit.SetFitted(_label, all, room);
            // "Common +1" says more than "Common, R…".
            if (chosen.Count > 1 && _label.text != all)
                UiKit.SetFitted(_label, $"{chosen[0].Label} +{chosen.Count - 1}", room);
        }

        // ------------------------------------------------------------------
        // The open list
        // ------------------------------------------------------------------

        void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        public void Close()
        {
            if (_popup != null)
            {
                _popup.gameObject.SetActive(false);   // hidden now; Destroy waits for the end of the frame
                Destroy(_popup.gameObject);
            }
            _popup = null;
        }

        void OnDisable() => Close();
        void OnDestroy() => Close();

        void Open()
        {
            var canvas = GetComponentInParent<Canvas>().rootCanvas;
            var root = (RectTransform)canvas.transform;
            _filter = "";

            // Where the button is, in the canvas's own units from its centre.
            var corners = new Vector3[4];
            _rect.GetWorldCorners(corners);
            Vector2 bottomLeft = root.InverseTransformPoint(corners[0]);
            Vector2 topRight = root.InverseTransformPoint(corners[2]);
            float below = bottomLeft.y - root.rect.yMin - 2f * Pad;
            float above = root.rect.yMax - topRight.y - 2f * Pad;

            float top = _search ? SearchH + Pad : 0f;
            float wanted = Mathf.Min(MaxListH, _options.Count * (RowHeight + 2f) + top + 2f * Pad);
            bool down = below >= wanted || below >= above;
            float height = Mathf.Min(wanted, Mathf.Max(120f, down ? below : above));
            float width = Mathf.Max(MinListW, topRight.x - bottomLeft.x);
            float x = Mathf.Min(bottomLeft.x, root.rect.xMax - width - Pad);

            _popup = UiKit.Rect(root, ListName, new Vector2(0.5f, 0.5f),
                                new Vector2(x, down ? bottomLeft.y - 4f : topRight.y + 4f), new Vector2(width, height),
                                new Vector2(0f, down ? 1f : 0f));
            _popup.SetAsLastSibling();
            UiKit.Rounded(_popup, ListColor, 12f, raycast: true);
            _popup.gameObject.AddComponent<PointerPressRelay>().Pressed = OnPressed;

            if (_search)
            {
                var field = UiKit.Input(_popup, "Search", "Search...", new Vector2(0.5f, 1f), new Vector2(0f, -Pad),
                                        new Vector2(width - 2f * Pad, SearchH), 17);
                field.onValueChanged.AddListener(text => { _filter = text.Trim(); FillRows(); });
                field.ActivateInputField();
            }

            _scroll = UiKit.Scroll(_popup, "Rows", out _rows, 2f);
            var view = (RectTransform)_scroll.transform;
            view.offsetMin = new Vector2(Pad, Pad);
            view.offsetMax = new Vector2(-Pad, -(Pad + top));
            FillRows();

            // Open on the current choice rather than at the top of a long list.
            int at = _options.FindIndex(o => _selected.Contains(o.Value));
            Canvas.ForceUpdateCanvases();
            if (at > 0 && _options.Count > 1) _scroll.verticalNormalizedPosition = 1f - at / (_options.Count - 1f);
        }

        float RowHeight => _options.Any(o => o.Icon != null) ? IconRowH : RowH;

        void FillRows()
        {
            for (int i = _rows.childCount - 1; i >= 0; i--)
            {
                var old = _rows.GetChild(i).gameObject;
                old.SetActive(false);
                Destroy(old);
            }

            var shown = _options.Where(o => _filter.Length == 0 ||
                                            o.Label.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            foreach (var option in shown) AddRow(option);
            if (shown.Count == 0) UiKit.FlowLabel(_rows, "Nothing", "Nothing matches.", 16, UiKit.InkDim, FontStyle.Italic);
        }

        void AddRow(Option option)
        {
            bool on = _selected.Contains(option.Value);
            float height = RowHeight;
            var button = UiKit.FlowButton(_rows, "Row", "", on ? RowOnColor : RowColor, height, () => Pick(option), 17);
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            var rect = (RectTransform)button.transform;

            float left = 12f;
            if (option.Icon != null)
            {
                var icon = UiKit.Rect(rect, "Icon", new Vector2(0f, 0.5f), new Vector2(6f, 0f), new Vector2(height - 10f, height - 10f));
                var image = icon.gameObject.AddComponent<Image>();
                image.sprite = option.Icon;
                image.preserveAspect = true;
                image.raycastTarget = false;
                left = height + 6f;
            }

            float width = Mathf.Max(MinListW, _popup.sizeDelta.x) - 2f * Pad;
            float right = 12f;
            if (!string.IsNullOrEmpty(option.Detail))
            {
                float detailW = width * 0.45f;
                var detail = UiKit.Label(rect, "Detail", "", 14, UiKit.InkDim, new Vector2(1f, 0.5f), new Vector2(-12f, 0f),
                                         new Vector2(detailW, height), TextAnchor.MiddleRight);
                UiKit.SetFitted(detail, option.Detail, detailW);
                right += detailW + 6f;
            }

            var label = UiKit.LabelOf(button);
            label.alignment = TextAnchor.MiddleLeft;
            label.supportRichText = false;
            label.fontStyle = on ? FontStyle.Bold : FontStyle.Normal;
            label.rectTransform.offsetMin = new Vector2(left, 0f);
            label.rectTransform.offsetMax = new Vector2(-right, 0f);
            UiKit.SetFitted(label, option.Label, width - left - right);
        }

        void Pick(Option option)
        {
            if (_multi)
            {
                if (!_selected.Remove(option.Value)) _selected.Add(option.Value);
                FillRows();
            }
            else
            {
                _selected.Clear();
                _selected.Add(option.Value);
                Close();
            }
            RefreshHeader();
            _changed?.Invoke();
        }

        /// <summary>A press anywhere: outside the list it closes it. On the button
        /// it's left alone, since that click is about to do the same.</summary>
        void OnPressed(Vector2 screenPoint)
        {
            if (_popup == null) return;
            var canvas = GetComponentInParent<Canvas>().rootCanvas;
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            if (RectTransformUtility.RectangleContainsScreenPoint(_popup, screenPoint, camera)) return;
            if (RectTransformUtility.RectangleContainsScreenPoint(_rect, screenPoint, camera)) return;
            Close();
        }
    }
}
