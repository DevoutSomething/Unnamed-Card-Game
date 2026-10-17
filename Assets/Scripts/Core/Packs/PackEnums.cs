namespace Game.Core.Packs
{
    /// <summary>
    /// How good a PACK is, as opposed to how rare its cards are. Deliberately
    /// separate from <see cref="Game.Cards.Rarity"/>: a Basic pack can still
    /// contain a Legendary, and a shop slot wants to ask "Premium or better"
    /// without saying anything about rarity.
    ///
    /// Ordinal, low to high — so "tier or better" is a comparison and an
    /// upgrade effect is tier + 1 clamped at <see cref="Apex"/>. Unlike Rarity
    /// this is never stored in a .asset file, so inserting a tier later needs
    /// no renumbering anywhere.
    /// </summary>
    public enum PackTier
    {
        Basic,
        Standard,
        Premium,
        Feature,
        Apex,
    }

    /// <summary>Which slice of the catalog a slot may roll. Any = no
    /// restriction, so it's the zero value and therefore the default.</summary>
    public enum PackCardKind
    {
        Any,
        Guy,
        Spell,
    }

    /// <summary>
    /// What the player is allowed to do with what a slot rolled. Also sets the
    /// slot's realization factor when pricing — see docs/PACKS_DESIGN.md.
    /// Any is the zero value: today's behaviour, and the default.
    /// </summary>
    public enum KeepMode
    {
        /// <summary>See it, tick it or bin it.</summary>
        Any,
        /// <summary>Goes straight in, no choice.</summary>
        Auto,
        /// <summary>See everything, keep at most KeepCount.</summary>
        AtMost,
        /// <summary>The slot deals KeepCount candidates; take exactly one.</summary>
        PickOne,
        /// <summary>Must take KeepCount, dud or not.</summary>
        Exactly,
    }

    /// <summary>
    /// What a slot actually hands over. Card is the zero value and the normal
    /// case; the rest let a pack contain something other than a card.
    /// </summary>
    public enum SlotPayload
    {
        Card,
        Gold,
        Augment,
        MaxEnergy,
        Pack,
    }
}
