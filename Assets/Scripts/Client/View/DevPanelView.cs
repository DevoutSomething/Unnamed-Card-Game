using System;
using System.Linq;
using Game.Cards;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The F1 dev tools panel: set gold/energy/health, draw or give cards, add
    /// packs to the shop, and jump straight to any phase — for testing quickly.
    /// Only exists in the Unity Editor or a development build
    /// (<see cref="Enabled"/>), and only does anything in a local test match:
    /// every button sends a DevCommand, which the resolver refuses unless
    /// GameState.TestMode is on.
    /// </summary>
    public class DevPanelView
    {
        /// <summary>Editor or development build only — never a release build.</summary>
        public static bool Enabled => Application.isEditor || Debug.isDebugBuild;

        static readonly Color PanelColor = new Color(0.05f, 0.06f, 0.09f, 0.96f);
        static readonly Color ButtonColor = new Color(0.25f, 0.30f, 0.42f);
        static readonly Color TargetOnColor = new Color(0.85f, 0.55f, 0.15f);
        static readonly Color JumpColor = new Color(0.30f, 0.45f, 0.30f);
        static readonly Color ListRowColor = new Color(0.13f, 0.15f, 0.21f);

        // Heights, on a 1080-tall reference screen. Everything in the panel has
        // to add up to less than PanelHeight, or the layout squeezes every row —
        // which is why both lists scroll. Easily changeable.
        const float PanelHeight = 1050f;
        const float CardListHeight = 200f;
        const float PackListHeight = 176f;
        const float ListRowHeight = 30f;

        GameController _controller;
        GameObject _canvasRoot;
        Text _status;
        int _target = 0;                       // 0 = P1, 1 = P2, -1 = both
        readonly Image[] _targetButtons = new Image[3];
        InputField _cardFilter;
        RectTransform _cardList;

        public bool Visible => _canvasRoot != null && _canvasRoot.activeSelf;

        public void Build(GameController controller)
        {
            _controller = controller;

            var canvasGo = new GameObject("DevCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            _canvasRoot = canvasGo;
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 50;   // over the board, shop and augment screens
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            var panel = Rect(canvasGo.transform, "Panel");
            panel.anchorMin = panel.anchorMax = new Vector2(1f, 0.5f);
            panel.pivot = new Vector2(1f, 0.5f);
            panel.anchoredPosition = new Vector2(-12f, 0f);
            panel.sizeDelta = new Vector2(420f, PanelHeight);
            var bg = panel.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(bg, PanelColor);

            var col = panel.gameObject.AddComponent<VerticalLayoutGroup>();
            col.padding = new RectOffset(16, 16, 14, 14);
            col.spacing = 6f;
            col.childControlWidth = true;
            col.childControlHeight = true;
            col.childForceExpandWidth = true;
            col.childForceExpandHeight = false;

            Label(panel, "DEV TOOLS   <size=14><color=#A0A8B8>F1 to hide · local matches only</color></size>", 22, 30);

            // Who the stat/card/pack buttons affect.
            var targetRow = Row(panel);
            Label(targetRow, "Affects", 16, 34, width: 70);
            string[] names = { "P1", "P2", "Both" };
            int[] ids = { 0, 1, -1 };
            for (int i = 0; i < 3; i++)
            {
                int id = ids[i];
                _targetButtons[i] = Button(targetRow, names[i], ButtonColor, () => { _target = id; RefreshTargets(); }).image;
            }
            RefreshTargets();

            var goldRow = Row(panel);
            Label(goldRow, "Gold", 16, 34, width: 70);
            var gold = Input(goldRow, "999");
            Button(goldRow, "Set", ButtonColor, () => Send("gold", Num(gold, 999)));
            Button(goldRow, "+100", ButtonColor, () => Send("addgold", 100));
            Button(goldRow, "+1000", ButtonColor, () => Send("addgold", 1000));

            var statRow = Row(panel);
            Label(statRow, "Energy", 16, 34, width: 70);
            var energy = Input(statRow, "10");
            Button(statRow, "Set", ButtonColor, () => Send("energy", Num(energy, 10)));
            Label(statRow, "Health", 16, 34, width: 70);
            var health = Input(statRow, "30");
            Button(statRow, "Set", ButtonColor, () => Send("health", Num(health, 30)));

            // "Who am I?" answers "why was I offered that?" — it prints the hero
            // the game actually gave this player and every card it can deal them.
            // Checking the hero is the first thing to do when a card looks
            // off-class, because an unpicked seat silently defaults to the
            // first hero on the roster.
            var drawRow = Row(panel);
            Label(drawRow, "Cards", 16, 34, width: 70);
            Button(drawRow, "Draw 1", ButtonColor, () => Send("draw", 1));
            Button(drawRow, "Draw 3", ButtonColor, () => Send("draw", 3));
            Button(drawRow, "Who am I?", JumpColor, () => Send("pool"));

            // Add any card to the hand: type to filter, click a card to give it.
            Label(panel, "ADD CARD TO HAND   <size=13><color=#A0A8B8>type to filter · click to add</color></size>", 16, 24);
            var filterRow = Row(panel);
            _cardFilter = Input(filterRow, "search by name, id or rarity...", wide: true);
            _cardFilter.onValueChanged.AddListener(_ => RefreshCardList());
            _cardList = ScrollList(panel, CardListHeight);

            // Add any pack to the shop, free (it opens the shop if it isn't
            // open). "Test x1000" opens it a thousand times on a scratch state
            // instead and reports what actually comes out — rarity spread, price
            // vs worth, any dead filter: the authored weights say what you MEANT,
            // this says what it does. Full report in the Console.
            Label(panel, "ADD PACK TO SHOP   <size=13><color=#A0A8B8>free · opens the shop</color></size>", 16, 24);
            var packList = ScrollList(panel, PackListHeight);
            foreach (var pack in Game.Core.Packs.PackCatalog.All)
                PackRow(packList, pack.DisplayName, pack.Id);

            Label(panel, "JUMP TO", 16, 24);
            var jumpA = Row(panel);
            Button(jumpA, "Skip Draft", JumpColor, () => Send("skipdraft"));
            Button(jumpA, "P1 Turn", JumpColor, () => Send("goto", 0, "Turn"));
            Button(jumpA, "Combat", JumpColor, () => Send("goto", 0, "Combat"));
            var jumpB = Row(panel);
            Button(jumpB, "Augment", JumpColor, () => Send("goto", 0, "Augment"));
            Button(jumpB, "Event", JumpColor, () => Send("goto", 0, "Event"));
            Button(jumpB, "Shop", JumpColor, () => Send("goto", 0, "Shop"));

            // The shop-slot effects. Nothing in the game grants these yet
            // (that is the augment/tag plumbing), so this is how you see them
            // work — open a shop first, since they act on its lineup.
            Label(panel, "SHOP SLOTS   <size=13><color=#A0A8B8>open a shop first</color></size>", 16, 24);
            var shopA = Row(panel);
            Button(shopA, "+1 Reroll (all)", ButtonColor, () => Send("rerolls", 1));
            Button(shopA, "+1 Reroll (2 slots)", ButtonColor, () => Send("rerolls2", 1));
            var shopB = Row(panel);
            Button(shopB, "+2 Stock", ButtonColor, () => Send("packstock", 2));
            Button(shopB, "Reroll All", JumpColor, () => Send("rerollshop"));
            Button(shopB, "Bump a Tier", JumpColor, () => Send("bumpshop", 1));

            // Shrinks to fit: a pack or card-pool report runs to several lines.
            _status = Label(panel, "", 15, 60);
            _status.color = new Color(1f, 0.82f, 0.35f);
            _status.resizeTextForBestFit = true;
            _status.resizeTextMinSize = 9;
            _status.resizeTextMaxSize = 15;

            _canvasRoot.SetActive(false);
        }

        public void Toggle() => SetVisible(!Visible);

        public void SetVisible(bool visible)
        {
            if (_canvasRoot == null) return;
            _canvasRoot.SetActive(visible);
            if (visible)
            {
                ShowStatus(_controller.DevToolsUsable ? "" : "Dev tools only work in a local match.");
                RefreshCardList();
            }
        }

        /// <summary>Rebuilds the add-card list for the current filter: every card
        /// (tokens and test cards included — it's a dev tool), sorted by name.</summary>
        void RefreshCardList()
        {
            if (_cardList == null) return;
            for (int i = _cardList.childCount - 1; i >= 0; i--) UnityEngine.Object.Destroy(_cardList.GetChild(i).gameObject);

            string filter = (_cardFilter?.text ?? "").Trim().ToLowerInvariant();
            foreach (var def in _controller.AllCards.OrderBy(d => d.DisplayName))
            {
                string hay = $"{def.DisplayName} {def.CardId} {def.Rarity} {(def is SpellCardDefinition ? "spell" : "guy")}".ToLowerInvariant();
                if (filter.Length > 0 && !hay.Contains(filter)) continue;

                AddGiveButton(def, def.DisplayName, $"{def.Rarity} · {def.CardId}", def.CardId);

                // One more row per alternate art, so a skin can be looked at in a
                // match before anything in the game hands it out.
                foreach (var art in _controller.ArtsOf(def))
                    if (art.ArtId != CardArt.BaseId)
                        AddGiveButton(def, "    " + (string.IsNullOrEmpty(art.DisplayName) ? def.DisplayName : art.DisplayName),
                                      $"art: {art.ArtId}", $"{def.CardId}:{art.ArtId}");
            }
        }

        void AddGiveButton(CardDefinition def, string name, string detail, string arg)
        {
            var button = Button(_cardList, name, ListRowColor, () => Send("give", 0, arg));
            button.gameObject.AddComponent<LayoutElement>().preferredHeight = ListRowHeight;
            var label = button.GetComponentInChildren<Text>();
            label.alignment = TextAnchor.MiddleLeft;
            label.rectTransform.offsetMin = new Vector2(10f, 0f);
            label.supportRichText = true;
            label.text = $"<color=#{CardPalette.RarityHex(def.Rarity)}>{name}</color>" +
                         $"  <size=12><color=#7A8090>{detail}</color></size>";
        }

        /// <summary>One pack in the add-pack list: its name (click it or Add to
        /// put a free one in the shop) and the x1000 test beside it.</summary>
        void PackRow(Transform list, string packName, string packId)
        {
            var rect = Rect(list, packId);
            rect.gameObject.AddComponent<LayoutElement>().preferredHeight = ListRowHeight;
            var row = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            row.spacing = 4f;
            row.childControlWidth = true;
            row.childControlHeight = true;
            row.childForceExpandWidth = false;   // the name takes the slack, the buttons keep their size
            row.childForceExpandHeight = true;

            var name = Button(rect, packName, ListRowColor, () => Send("addpack", 0, packId));
            name.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            var label = name.GetComponentInChildren<Text>();
            label.alignment = TextAnchor.MiddleLeft;
            label.rectTransform.offsetMin = new Vector2(10f, 0f);

            var add = Button(rect, "Add", JumpColor, () => Send("addpack", 0, packId));
            add.gameObject.AddComponent<LayoutElement>().preferredWidth = 60f;
            var test = Button(rect, "Test x1000", ButtonColor, () => Send("simpack", 0, packId));
            test.gameObject.AddComponent<LayoutElement>().preferredWidth = 96f;
        }

        /// <summary>A scrollable column (a fixed-height slot in the panel's
        /// layout), for the card and pack lists.</summary>
        static RectTransform ScrollList(Transform parent, float height)
        {
            var area = Rect(parent, "ScrollList");
            area.gameObject.AddComponent<LayoutElement>().preferredHeight = height;
            var bg = area.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(bg, new Color(1f, 1f, 1f, 0.04f), 1.6f);

            var scrollGo = new GameObject("Scroll", typeof(RectTransform), typeof(ScrollRect), typeof(RectMask2D));
            var scrollRect = (RectTransform)scrollGo.transform;
            scrollRect.SetParent(area, false);
            scrollRect.anchorMin = Vector2.zero;
            scrollRect.anchorMax = Vector2.one;
            scrollRect.offsetMin = new Vector2(4f, 4f);
            scrollRect.offsetMax = new Vector2(-4f, -4f);

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            var contentRect = (RectTransform)content.transform;
            contentRect.SetParent(scrollRect, false);
            contentRect.anchorMin = new Vector2(0, 1);
            contentRect.anchorMax = new Vector2(1, 1);
            contentRect.pivot = new Vector2(0.5f, 1);
            contentRect.offsetMin = contentRect.offsetMax = Vector2.zero;
            var col = content.GetComponent<VerticalLayoutGroup>();
            col.spacing = 3f;
            col.childControlWidth = true;
            col.childControlHeight = true;
            col.childForceExpandWidth = true;
            col.childForceExpandHeight = false;
            content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var scroll = scrollGo.GetComponent<ScrollRect>();
            scroll.content = contentRect;
            scroll.horizontal = false;
            scroll.scrollSensitivity = 30f;
            return contentRect;
        }

        public void ShowStatus(string text)
        {
            if (_status != null) _status.text = text ?? "";
        }

        void Send(string action, int value = 0, string arg = null)
        {
            if (!_controller.DevToolsUsable)
            {
                ShowStatus("Dev tools only work in a local match.");
                return;
            }
            _controller.Dev(_target, action, value, arg);
        }

        void RefreshTargets()
        {
            int[] ids = { 0, 1, -1 };
            for (int i = 0; i < 3; i++)
                if (_targetButtons[i] != null)
                    _targetButtons[i].color = ids[i] == _target ? TargetOnColor : ButtonColor;
        }

        static int Num(InputField field, int fallback) =>
            int.TryParse(field.text.Trim(), out int v) ? v : fallback;

        // ------------------------------------------------------------------
        // tiny UI helpers
        // ------------------------------------------------------------------

        static RectTransform Rect(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            return rect;
        }

        static RectTransform Row(Transform parent)
        {
            var rect = Rect(parent, "Row");
            rect.gameObject.AddComponent<LayoutElement>().preferredHeight = 38f;
            var row = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            row.spacing = 6f;
            row.childControlWidth = true;
            row.childControlHeight = true;
            row.childForceExpandWidth = true;
            row.childForceExpandHeight = true;
            return rect;
        }

        static Text Label(Transform parent, string text, int size, float height, float width = -1f)
        {
            var rect = Rect(parent, "Label");
            var le = rect.gameObject.AddComponent<LayoutElement>();
            le.preferredHeight = height;
            if (width > 0) { le.preferredWidth = width; le.flexibleWidth = 0f; }
            var label = rect.gameObject.AddComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = size;
            label.fontStyle = FontStyle.Bold;
            label.color = Color.white;
            label.alignment = TextAnchor.MiddleLeft;
            label.supportRichText = true;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.raycastTarget = false;
            label.text = text;
            return label;
        }

        static Button Button(Transform parent, string text, Color color, Action onClick)
        {
            var rect = Rect(parent, text);
            var image = rect.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(image, color, 1.6f);
            var button = rect.gameObject.AddComponent<Button>();
            button.onClick.AddListener(() => onClick());
            var label = Label(rect, text, 15, 0f);
            label.alignment = TextAnchor.MiddleCenter;
            var lr = label.rectTransform;
            lr.anchorMin = Vector2.zero;
            lr.anchorMax = Vector2.one;
            lr.offsetMin = lr.offsetMax = Vector2.zero;
            UnityEngine.Object.Destroy(label.GetComponent<LayoutElement>());
            return button;
        }

        static InputField Input(Transform parent, string placeholder, bool wide = false)
        {
            var rect = Rect(parent, "Input");
            var le = rect.gameObject.AddComponent<LayoutElement>();
            le.flexibleWidth = wide ? 3f : 1f;
            var image = rect.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(image, new Color(1f, 1f, 1f, 0.10f), 1.6f);
            var input = rect.gameObject.AddComponent<InputField>();

            Text Inner(string name, Color color, FontStyle style)
            {
                var t = Rect(rect, name);
                t.anchorMin = Vector2.zero;
                t.anchorMax = Vector2.one;
                t.offsetMin = new Vector2(8f, 0f);
                t.offsetMax = new Vector2(-8f, 0f);
                var text = t.gameObject.AddComponent<Text>();
                text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                text.fontSize = 15;
                text.fontStyle = style;
                text.color = color;
                text.alignment = TextAnchor.MiddleLeft;
                text.supportRichText = false;
                text.raycastTarget = false;
                return text;
            }

            var ph = Inner("Placeholder", new Color(1f, 1f, 1f, 0.35f), FontStyle.Italic);
            ph.text = placeholder;
            input.placeholder = ph;
            input.textComponent = Inner("Text", Color.white, FontStyle.Normal);
            return input;
        }
    }
}
