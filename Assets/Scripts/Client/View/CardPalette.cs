using Game.Cards;
using UnityEngine;

namespace Game.Client.View
{
    /// <summary>
    /// The one place rarity colours are written down. Every screen asks here, so a
    /// rarity is the same colour in the shop, on an augment, in the dev panel and on
    /// the board. The card frames are pictures, so their half lives in
    /// tools/gen_placeholder_art.py (BORDER_COLORS); keep the two in step.
    /// </summary>
    public static class CardPalette
    {
        public static Color OfRarity(Rarity rarity) => rarity switch
        {
            Rarity.Rare => new Color(0.35f, 0.62f, 1f),
            Rarity.Epic => new Color(0.75f, 0.45f, 1f),
            Rarity.Mythic => new Color(1f, 0.30f, 0.28f),
            Rarity.Legendary => new Color(1f, 0.78f, 0.22f),
            _ => new Color(0.75f, 0.77f, 0.80f),
        };

        /// <summary>Hex for rich-text colour tags.</summary>
        public static string RarityHex(Rarity rarity) => ColorUtility.ToHtmlStringRGB(OfRarity(rarity));
    }
}
