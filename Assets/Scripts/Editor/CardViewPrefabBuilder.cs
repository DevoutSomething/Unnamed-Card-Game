#if UNITY_EDITOR
using System.IO;
using Game.Client.View;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Cards.EditorTools {

    /// <summary>
    /// Builds every card layout from the table below: one uGUI prefab plus the
    /// CardLayout asset that points at it. The table is the ONLY place a card's
    /// proportions live, so change it here and re-run the menu item; anything
    /// moved by hand in a generated prefab is lost on the next run.
    ///
    /// To add a layout, add a Spec. A skin picks one by its Id ("layout" in
    /// Assets/GameData/skins.json).
    /// </summary>
    public static class CardViewPrefabBuilder {

        const string PrefabDir = "Assets/Prefabs/Cards";
        const string LayoutDir = "Assets/Resources/Skins/Layouts";
        public const string MenuPath = "Cards/Setup/Build Card Layouts";

        // ------------------------------------------------------ easily changeable
        // Everything is in card units (a card is 240 x 336), measured from the
        // card's BOTTOM LEFT corner: new Rect(left, bottom, width, height). The
        // frame covers the outer 13 units on every side, so text stays inside it.
        const float CardW = 240f, CardH = 336f;

        const int NameSize = 16, NameMinSize = 10;     // a long name shrinks to fit
        const int RulesSize = 15, RulesMinSize = 9;    // so does a long rules text
        const int OriginalSize = 10;
        const int CostSize = 22;
        const int StatSize = 29;
        const int BountySize = 13;
        const int SpellSize = 18;

        static readonly Color BodyColor = new Color(0.15f, 0.15f, 0.18f);
        static readonly Color PlateColor = new Color(0.04f, 0.05f, 0.08f, 0.92f);   // behind text that sits on art; lighter than this is unreadable on a white picture
        static readonly Color CostColor = new Color(0.45f, 0.75f, 1f);
        static readonly Color AttackColor = new Color(1f, 0.75f, 0.35f);
        static readonly Color HealthColor = Color.white;
        static readonly Color BountyColor = new Color(1f, 0.85f, 0.30f);
        static readonly Color SpellColor = new Color(0.85f, 0.70f, 1f);
        static readonly Color OriginalColor = new Color(0.82f, 0.85f, 0.92f);

        sealed class Spec {
            public string Id;
            public string Prefab;
            public Rect Art;         // the picture's window
            public Rect Name;
            public Rect Original;    // the real name, under a skin's own name
            public Rect Cost;
            public Rect Rules;
            public Rect Attack;
            public Rect Health;
            public Rect Strip;       // bounty (guys) or SPELL (spells), between attack and health
            public bool PlateTop;    // name and cost sit on the picture, so back them with a plate
            public bool PlateRules;
            public bool PlateBottom;
        }

        // tools/carddata.py layout_windows() reads Id and Art out of this table, so
        // Card Studio can show how a picture will be cropped. Keep them on one line.
        static readonly Spec[] Layouts = {
            new Spec {   // the normal card: picture on top, rules text under it
                Id = "default", Art = new Rect(17f, 140f, 206f, 156f),
                Prefab = "CardView_Default",
                Name = new Rect(41f, 297f, 158f, 26f),
                Original = new Rect(17f, 280f, 206f, 16f),
                Cost = new Rect(13f, 297f, 28f, 26f),
                Rules = new Rect(20f, 43f, 200f, 94f),
                Attack = new Rect(14f, 13f, 44f, 30f),
                Health = new Rect(182f, 13f, 44f, 30f),
                Strip = new Rect(58f, 14f, 124f, 26f),
            },
            new Spec {   // a tall picture, with the rules text over its lower part
                Id = "fullart", Art = new Rect(17f, 43f, 206f, 253f),
                Prefab = "CardView_FullArt",
                Name = new Rect(41f, 297f, 158f, 26f),
                Original = new Rect(17f, 280f, 206f, 16f),
                Cost = new Rect(13f, 297f, 28f, 26f),
                Rules = new Rect(17f, 43f, 206f, 82f),
                Attack = new Rect(14f, 13f, 44f, 30f),
                Health = new Rect(182f, 13f, 44f, 30f),
                Strip = new Rect(58f, 14f, 124f, 26f),
                PlateRules = true,
            },
            new Spec {   // the picture IS the card
                Id = "fullcard", Art = new Rect(0f, 0f, 240f, 336f),
                Prefab = "CardView_FullCard",
                Name = new Rect(46f, 297f, 148f, 24f),
                Original = new Rect(46f, 280f, 148f, 16f),
                Cost = new Rect(15f, 295f, 29f, 26f),
                Rules = new Rect(15f, 48f, 210f, 82f),
                Attack = new Rect(15f, 15f, 42f, 30f),
                Health = new Rect(183f, 15f, 42f, 30f),
                Strip = new Rect(61f, 15f, 118f, 24f),
                PlateTop = true, PlateRules = true, PlateBottom = true,
            },
        };

        static readonly Font UiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        [MenuItem(MenuPath)]
        public static void Build() {
            foreach (var spec in Layouts) BuildLayout(spec);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[CardViewPrefabBuilder] Built {Layouts.Length} card layouts.");
        }

        /// <summary>Builds only the layouts that have never been built, so Import All
        /// on a fresh checkout just works. Returns how many that was.</summary>
        internal static int BuildMissing() {
            int built = 0;
            foreach (var spec in Layouts) {
                var layout = AssetDatabase.LoadAssetAtPath<CardLayout>(LayoutPath(spec));
                if (layout != null && layout.Template != null) continue;
                BuildLayout(spec);
                built++;
            }
            return built;
        }

        static string LayoutPath(Spec spec) => $"{LayoutDir}/{spec.Id}.asset";

        static void BuildLayout(Spec spec) {
            Directory.CreateDirectory(CardPipeline.Abs(PrefabDir));
            Directory.CreateDirectory(CardPipeline.Abs(LayoutDir));

            var root = BuildCard(spec);
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, $"{PrefabDir}/{spec.Prefab}.prefab");
            Object.DestroyImmediate(root);

            var layout = AssetDatabase.LoadAssetAtPath<CardLayout>(LayoutPath(spec));
            if (layout == null) {
                layout = ScriptableObject.CreateInstance<CardLayout>();
                AssetDatabase.CreateAsset(layout, LayoutPath(spec));
            }
            layout.name = spec.Id;
            layout.LayoutId = spec.Id;
            layout.Template = prefab;
            EditorUtility.SetDirty(layout);
        }

        // ---------------------------------------------------------------- hierarchy

        /// <summary>Also what the tests bind against, so they check the real cards.</summary>
        internal static GameObject BuildCard(string layoutId) =>
            BuildCard(System.Array.Find(Layouts, l => l.Id == layoutId));

        static GameObject BuildCard(Spec spec) {
            var root = new GameObject(spec.Prefab, typeof(RectTransform), typeof(Image), typeof(CardView));
            ((RectTransform)root.transform).sizeDelta = new Vector2(CardW, CardH);
            root.GetComponent<Image>().color = BodyColor;

            var view = root.GetComponent<CardView>();
            view.ArtImage = AddImage(root, "Art", spec.Art);

            view.NameText = AddText(root, "Name", spec.Name, NameSize, FontStyle.Bold, Color.white, spec.PlateTop);
            Shrink(view.NameText, NameMinSize);
            view.CostText = AddText(root, "Cost", spec.Cost, CostSize, FontStyle.Bold, CostColor, spec.PlateTop);
            view.OriginalNameText = AddText(root, "OriginalName", spec.Original, OriginalSize,
                                            FontStyle.Italic, OriginalColor, plate: true);

            view.DescriptionText = AddText(root, "Description", spec.Rules, RulesSize, FontStyle.Normal,
                                           Color.white, spec.PlateRules);
            view.DescriptionText.alignment = spec.PlateRules ? TextAnchor.MiddleCenter : TextAnchor.UpperCenter;
            Shrink(view.DescriptionText, RulesMinSize);

            view.AttackText = AddText(root, "Attack", spec.Attack, StatSize, FontStyle.Bold, AttackColor, spec.PlateBottom);
            view.HealthText = AddText(root, "Health", spec.Health, StatSize, FontStyle.Bold, HealthColor, spec.PlateBottom);
            view.KillGoldText = AddText(root, "KillGold", spec.Strip, BountySize, FontStyle.Bold, BountyColor, spec.PlateBottom);
            view.SpellText = AddText(root, "Spell", spec.Strip, SpellSize, FontStyle.Bold, SpellColor, spec.PlateBottom);

            // The frame last, so it draws on top of everything.
            view.BorderImage = AddImage(root, "Border", new Rect(0f, 0f, CardW, CardH));
            return root;
        }

        /// <summary>A child covering <paramref name="at"/> (card units). Anchored by
        /// fraction, so the card can be drawn at any size.</summary>
        static RectTransform AddChild(Transform parent, string name, Rect at, params System.Type[] components) {
            var rect = (RectTransform)new GameObject(name, components).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = new Vector2(at.xMin / CardW, at.yMin / CardH);
            rect.anchorMax = new Vector2(at.xMax / CardW, at.yMax / CardH);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            return rect;
        }

        static Image AddImage(GameObject root, string name, Rect at) {
            var image = AddChild(root.transform, name, at, typeof(Image)).GetComponent<Image>();
            image.raycastTarget = false;
            return image;
        }

        /// <summary>A label, on a dark plate when it sits on the picture. The label is
        /// the plate's child: CardView hides the two together.</summary>
        static Text AddText(GameObject root, string name, Rect at, int size, FontStyle style, Color color, bool plate) {
            Text text;
            if (plate) {
                var backing = AddImage(root, name + "Plate", at);
                backing.color = PlateColor;
                text = AddChild(backing.transform, name, new Rect(0f, 0f, CardW, CardH), typeof(Text)).GetComponent<Text>();
                text.rectTransform.offsetMin = new Vector2(4f, 0f);
                text.rectTransform.offsetMax = new Vector2(-4f, 0f);
            }
            else text = AddChild(root.transform, name, at, typeof(Text)).GetComponent<Text>();

            text.font = UiFont;
            text.fontSize = size;
            text.fontStyle = style;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = color;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;   // a number never disappears for want of a pixel
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }

        /// <summary>Text that wraps, and shrinks rather than losing its last line.</summary>
        static void Shrink(Text text, int minSize) {
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = minSize;
            text.resizeTextMaxSize = text.fontSize;
        }
    }
}
#endif
