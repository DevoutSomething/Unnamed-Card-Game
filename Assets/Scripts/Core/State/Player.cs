using System.Collections.Generic;
using Game.Cards;
using Newtonsoft.Json;

namespace Game.Core.State {
    public class Player {
        public int Id { get; }
        public int Health;
        public int MaxHealth;
        public int Gold;
        public int CurrentEnergy;
        public int EnergyPerTurn;

        // The hero this player picked before the match; drives their starting
        // deck (see CommandResolver.BuildStarterDeck). Null = no pick (fallback).
        public string HeroId;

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

        // Cards currently offered to this player in the shop phase.
        public List<CardInstance> ShopOffers = new List<CardInstance>();

        // Shop-visit-scoped state, reset every time a Shop slot begins (see
        // CommandResolver.EnterShop). ShopReady latches once the player has
        // signaled they're done shopping; ShopRemovalsThisVisit drives the
        // removal cost's scaling (5, 10, 15, ...).
        public bool ShopReady;
        public int ShopRemovalsThisVisit;

        // Card packs (see Game.Core.Packs.PackCatalog), also shop-visit-scoped.
        // OpenPack holds the cards of the pack being opened right now — empty
        // when none is — until the player keeps some/none of them.
        // PacksBoughtThisVisit enforces once-per-visit packs (the free one).
        public List<CardInstance> OpenPack = new List<CardInstance>();
        public string OpenPackId;
        public List<string> PacksBoughtThisVisit = new List<string>();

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
            Gold = 50;
        }

        public List<Archetype> Archetypes = new List<Archetype>();
    }
}