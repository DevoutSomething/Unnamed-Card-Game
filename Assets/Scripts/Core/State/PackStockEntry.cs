namespace Game.Core.State
{
    /// <summary>
    /// One shop slot's worth of a pack: which pack sits there, and how many
    /// purchases that slot has left this visit.
    ///
    /// Stock is per SLOT, not per pack. If the same pack is rolled into two
    /// shop slots it gets two independent stocks, so the player really can buy
    /// it twice — a slot's supply is a property of the slot, not of the pack's
    /// identity. A pack decides how much stock it brings when it lands in a
    /// slot (PackDefinition.Stock), and a player's PackStockBonus adds on top.
    ///
    /// Re-stocked from scratch every time the shop opens.
    /// </summary>
    public class PackStockEntry
    {
        /// <summary>Which shop slot this is. Today every pack gets exactly one
        /// slot, so this is the pack id; once the v2 shop rolls a lineup it
        /// becomes the slot's own key and duplicates become possible.</summary>
        public string SlotKey;

        public string PackId;

        /// <summary>Purchases left. 0 = sold out,
        /// <see cref="Unlimited"/> = never runs out.</summary>
        public int Remaining;

        /// <summary>Sentinel for a slot that never runs out (the Test Pack).</summary>
        public const int Unlimited = -1;

        public bool IsUnlimited => Remaining == Unlimited;
        public bool CanBuy => IsUnlimited || Remaining > 0;

        public void TakeOne()
        {
            if (!IsUnlimited && Remaining > 0) Remaining--;
        }
    }
}
