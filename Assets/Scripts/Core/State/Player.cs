using System.Collections.Generic;
using Game.Cards;
using Newtonsoft.Json;

namespace Game.Core.State {
    public class Player {
        public int Id { get; }
        public int Health;
        public int MaxHealth;
        // How many separate times this player has lost health this match, damage and
        // payments alike (MutationHelper counts them). Frenzy reads the difference
        // since it last looked, so it can tell one hit of 5 from five hits.
        public int HealthLosses;
        public int Gold;
        public int CurrentEnergy;
        public int EnergyPerTurn;

        // The hero this player picked before the match; drives their starting
        // deck (see CommandResolver.BuildStarterDeck). Null = no pick (fallback).
        public string HeroId;

        /// <summary>The hero skin and card arts this player equipped. Cosmetic:
        /// no rule may read it. Never null in a match.</summary>
        public PlayerLook Look = new PlayerLook();

        public int TurnNumber;
        public int SlotIndex;

        public Slot CurrentSlot => Rotation.Slots[SlotIndex];
        public int ActivePlayerId => CurrentSlot.PlayerId;
        public SlotType CurrentSlotType => CurrentSlot.Type;


        //card back is stored in player object, as cardback will be the same across all cards in a deck
        //regardless of card rarity or art/border customizations so as not to give away info about the players hand
        // [JsonIgnore]: a ScriptableObject asset reference can't cross the wire —
        // see Game.Net.NetworkHostServer/NetworkClientServer.
        [JsonIgnore]
        public CardBack CardBack;
        public List<CardInstance> cardsInHand = new List<CardInstance>();
        public List<CardInstance> Deck = new List<CardInstance>();

        // Shop-visit-scoped state, reset every time a Shop slot begins (see
        // CommandResolver.EnterShop). ShopReady latches once the player has
        // signaled they're done shopping; ShopRemovalsThisVisit drives the
        // removal cost's scaling (25, 30, 35, ... see CommandResolver.NextRemoveCost).
        //
        // The shop sells PACKS only — there are no individual card offers any
        // more (docs/MAKING_PACKS.md). What is on sale lives in
        // PackStock below, one entry per shop slot.
        public bool ShopReady;
        public int ShopRemovalsThisVisit;

        // Card packs (see Game.Core.Packs.PackCatalog), also shop-visit-scoped.
        // OpenPack holds the cards of the pack being opened right now — empty
        // when none is — until the player keeps some/none of them.
        // PackStock is one entry per SHOP SLOT, holding how many purchases that
        // slot has left — so the same pack in two slots can be bought twice.
        // Re-stocked from scratch on every shop entry.
        public List<CardInstance> OpenPack = new List<CardInstance>();
        public string OpenPackId;
        public List<PackStockEntry> PackStock = new List<PackStockEntry>();

        /// <summary>Extra stock added to every limited slot when the shop is
        /// stocked, on top of what the pack itself brings. Raised by spells,
        /// guy abilities, augments and player tags; an unlimited slot ignores
        /// it. This is a lasting effect, so unlike the rest of the shop-visit
        /// state it is NOT cleared between shops.</summary>
        public int PackStockBonus;

        /// <summary>Extra reroll charges put on every rerollable slot when the
        /// shop is stocked, on top of what the slot itself brings — the reroll
        /// twin of PackStockBonus. Raised by spells, guy abilities, augments and
        /// tags. A lasting effect, so unlike the rest of the shop-visit state it
        /// is NOT cleared between shops.
        ///
        /// The charges themselves live on the SLOT (PackStockEntry.RerollsLeft),
        /// because an effect may want to hand one to two random slots or only to
        /// the slots holding a Premium pack. This is the "every slot, every
        /// shop" case, which is the one that has to survive leaving the shop.</summary>
        public int ShopRerollBonus;

        /// <summary>Charges left across the whole lineup — the header's
        /// at-a-glance number. Spending one is slot-specific.</summary>
        public int TotalShopRerolls
        {
            get
            {
                int total = 0;
                foreach (var entry in PackStock) total += entry.RerollsLeft;
                return total;
            }
        }

        /// <summary>Every pack this player has been SHOWN this match, in the
        /// order it appeared. Only a pack marked OncePerMatch reads it, but it
        /// is recorded for all of them so the rule can't be retro-fitted
        /// wrongly later. Never cleared — "this match" is the point.</summary>
        public List<string> PacksOfferedThisMatch = new List<string>();

        /// <summary>The shop slot at this position, whatever is in it.</summary>
        public PackStockEntry FindSlot(int slotIndex)
        {
            foreach (var entry in PackStock)
                if (entry.SlotIndex == slotIndex) return entry;
            return null;
        }

        /// <summary>The stock entry a buy should consume when only a pack id
        /// was named: the first slot holding it that still has something left.
        /// Null if the pack isn't offered, or every slot of it is sold out.
        ///
        /// A click in the shop names the SLOT instead — with the same pack
        /// possibly sitting in a free slot and a paid one, "buy the Rare Pack"
        /// is genuinely ambiguous. This is for dev commands and tests, which
        /// only care that they get one.</summary>
        public PackStockEntry FindBuyableStock(string packId)
        {
            foreach (var entry in PackStock)
                if (entry.PackId == packId && entry.CanBuy) return entry;
            return null;
        }

        /// <summary>Purchases left across every slot holding this pack, or
        /// <see cref="PackStockEntry.Unlimited"/> if any of them is unlimited.
        /// -2 means the pack isn't in the shop at all.</summary>
        public int RemainingStockOf(string packId)
        {
            int total = -2;
            foreach (var entry in PackStock)
            {
                if (entry.PackId != packId) continue;
                if (entry.IsUnlimited) return PackStockEntry.Unlimited;
                total = total == -2 ? entry.Remaining : total + entry.Remaining;
            }
            return total;
        }
        // Which of OpenPack's cards are selected right now (SelectPackCardsCommand,
        // sent on every click) — what the shop timer submits if it runs out.
        public List<int> OpenPackSelected = new List<int>();

        // Choices this player owes from their hand (ForceDiscard / ForceTopDeck /
        // ForceBottomDeck, e.g. the Trasher hitting them). Until they're made
        // (ChooseHandCardCommand — discards first, then top, then bottom) the
        // player can't play cards or end their phase. Trimmed to the hand's size,
        // so an empty hand never leaves them stuck.
        public int PendingDiscards;
        public int PendingTopDecks;
        public int PendingBottomDecks;
        // When the owed hand choices run out of time (CommandResolver.HandChoiceTimeLimitSeconds,
        // host's clock): ForceEndHandChoicesCommand then picks random cards. Null when none owed.
        public System.DateTime? HandChoiceDeadlineUtc;
        public bool HasPendingHandChoice => PendingDiscards + PendingTopDecks + PendingBottomDecks > 0;

        // Cards this player gets to search out of their own deck into their hand
        // (a tutor spell like Devil Tutor), picked with ChooseTutorCardCommand.
        // Blocks playing / ending the phase like a hand choice does; dropped if
        // the deck is empty or the hand is full.
        public int PendingTutors;

        // Cards this player has to put onto the ENEMY's side of the board, one card
        // id per owed pick (Rubble Master's Clutter), each into an empty enemy slot
        // they choose with ChooseEnemySlotCommand. Blocks acting like a tutor does;
        // dropped if the enemy side has no empty slot left.
        public List<string> PendingEnemyPlacements = new List<string>();

        /// <summary>Anything owed before this player may act again.</summary>
        public bool HasPendingChoice => HasPendingHandChoice || PendingTutors > 0 || PendingEnemyPlacements.Count > 0;

        /// <summary>The choice the next ChooseHandCardCommand makes: "discard",
        /// "top", "bottom", or null when nothing is owed.</summary>
        public string NextHandChoice =>
            PendingDiscards > 0 ? "discard" : PendingTopDecks > 0 ? "top" : PendingBottomDecks > 0 ? "bottom" : null;

        /// <summary>Owed choices of that next kind (the prompt's "N left").</summary>
        public int NextHandChoiceCount =>
            PendingDiscards > 0 ? PendingDiscards : PendingTopDecks > 0 ? PendingTopDecks : PendingBottomDecks;

        // Augments this player has taken, by AugmentId. Permanent for the rest
        // of the match — nothing ever removes one. AugmentRuntime reads this to
        // resolve their keywords.
        public List<string> Augments = new List<string>();

        // Augment-phase-scoped state, reset every time an Augment slot begins
        // (see CommandResolver.EnterAugmentPhase): the ids currently on offer,
        // and whether this player has already picked one this phase.
        public List<string> AugmentOffers = new List<string>();
        public bool AugmentPicked;

        // Keep-4-cut-4 opening-ceremony state (see CommandResolver's draft phase).
        // DraftOffers is the fixed set of cards shown one at a time; DraftIndex
        // points at the one on offer right now. Keeps/CutsRemaining count down
        // from their starting budgets. DraftCut holds the cards cut so far — a
        // display list only, those cards never enter play. DraftReady latches when
        // this player has decided on all their offers. All cleared when the
        // ceremony ends (CommandResolver.CompleteDraft).
        public List<CardInstance> DraftOffers = new List<CardInstance>();
        public List<CardInstance> DraftCut = new List<CardInstance>();
        public int DraftIndex;
        public int DraftKeepsRemaining;
        public int DraftCutsRemaining;
        public bool DraftReady;

        public Player(int id) {
            Id = id;
            MaxHealth = 30;
            Health = MaxHealth;
            // No starting gold here: a purse is a match-setup concern, not a
            // property of the type. CommandResolver.StartingGold is dealt out in
            // HandleStartGame, so a Player built outside a match starts broke.
        }

        public List<Archetype> Archetypes = new List<Archetype>();
    }
}
