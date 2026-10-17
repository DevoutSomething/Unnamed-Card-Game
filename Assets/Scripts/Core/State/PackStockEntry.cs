namespace Game.Core.State
{
    /// <summary>
    /// One shop slot: which pack is sitting there this visit, how many
    /// purchases it has left, and the handful of slot properties the resolver
    /// and the view both need without going back to the catalog.
    ///
    /// Stock is per SLOT, not per pack. The v2 shop rolls a lineup that can
    /// land the same pack in two slots, and each of those is an independent
    /// supply — a slot's stock is a property of the slot, not of the pack's
    /// identity. A pack declares what it brings (PackDefinition.Stock), a slot
    /// may override it (ShopSlot.StockOverride), and the player's
    /// PackStockBonus deepens every limited slot on top.
    ///
    /// This is STATE: the shop lineup lives here and the view renders it, so
    /// the view can never decide for itself which packs exist. Re-rolled from
    /// scratch every time the shop opens (CommandResolver.StockShopPacks).
    /// </summary>
    public class PackStockEntry
    {
        /// <summary>Which authored shop slot this is — the index into
        /// <see cref="Game.Core.Packs.PackCatalog.ShopSlots"/>. It identifies
        /// the slot for a buy or a reroll, and is how the resolver finds the
        /// pool to re-roll from.</summary>
        public int SlotIndex;

        public string PackId;

        /// <summary>Purchases left. 0 = sold out,
        /// <see cref="Unlimited"/> = never runs out.</summary>
        public int Remaining;

        /// <summary>This slot's pack costs nothing here, however the model
        /// prices it — the guaranteed free slot. A property of the SLOT, so the
        /// same pack can be free in one slot and full price in another.</summary>
        public bool Free;

        /// <summary>Rerolls and slot effects skip this slot entirely.</summary>
        public bool Locked;

        /// <summary>A reroll effect may replace which pack sits here. Always
        /// false for a locked slot, so one check covers both.</summary>
        public bool Rerollable;

        /// <summary>Reroll charges on THIS slot.
        ///
        /// Per slot rather than one pool per player, so an effect has somewhere
        /// to be specific: "+1 reroll on every slot", "+2 on two random slots",
        /// "+1 on the slots holding a Premium pack" are all different things,
        /// and a single shared pool could only ever express the first. Seeded
        /// from the authored <see cref="Game.Core.Packs.ShopSlot.Rerolls"/> plus
        /// the player's ShopRerollBonus when the shop is stocked.</summary>
        public int RerollsLeft;

        /// <summary>A charge is available here. Says nothing about whether
        /// there is another pack to roll — see ShopSlotEffects.CanReroll.</summary>
        public bool HasReroll => Rerollable && RerollsLeft > 0;

        /// <summary>Sentinel for a slot that never runs out (the Test Pack).</summary>
        public const int Unlimited = -1;

        public bool IsUnlimited => Remaining == Unlimited;
        public bool CanBuy => IsUnlimited || Remaining > 0;

        public void TakeOne()
        {
            if (!IsUnlimited && Remaining > 0) Remaining--;
        }

        /// <summary>Add reroll charges to this slot. A slot that may not be
        /// rerolled at all can't be given one — that is what locked means.</summary>
        public void AddRerolls(int amount)
        {
            if (!Rerollable || amount <= 0) return;
            RerollsLeft += amount;
        }

        /// <summary>Add to a limited slot's supply. An unlimited one is already
        /// as deep as it gets, and a sold-out one can be refilled.</summary>
        public void AddStock(int amount)
        {
            if (IsUnlimited || amount <= 0) return;
            Remaining += amount;
        }
    }
}
