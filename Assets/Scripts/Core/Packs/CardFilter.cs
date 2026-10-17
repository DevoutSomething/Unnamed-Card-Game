using System.Collections.Generic;
using Game.Cards;
using Game.Core.Server;
using Game.Core.State;

namespace Game.Core.Packs
{
    /// <summary>
    /// Everything a pack slot can see when it decides what qualifies: who is
    /// opening the pack, and the match they're in. Passed to
    /// <see cref="CardFilter.Matches"/> so filters can read the player's deck
    /// and energy without a filter ever touching global state.
    /// </summary>
    public class PackContext
    {
        public GameState State;
        public Player Player;

        public PackContext(GameState state, Player player)
        {
            State = state;
            Player = player;
        }
    }

    /// <summary>
    /// Which cards a pack slot is allowed to roll.
    ///
    /// Every field is opt-in and they all AND together: a filter that sets
    /// nothing matches the whole catalog, and each field you do set narrows it
    /// further. The zero value of every field means "don't filter on this", so
    /// a new axis can be added here without touching a single existing pack.
    ///
    /// Authored in Python (tools/packs/catalog.py) and emitted into
    /// PackCatalog.Generated.cs — see docs/MAKING_PACKS.md. Keep this class
    /// pure data plus the one Matches method: anything a filter can express has
    /// to be a FIELD, because the pack GUI has to be able to edit it.
    /// </summary>
    public class CardFilter
    {
        // --- rarity. These RESTRICT what qualifies; the weights that bias the
        // roll among qualifying cards live on the slot, not here. ---
        public Rarity? RarityExact;
        public Rarity? RarityAtLeast;
        public Rarity? RarityAtMost;

        // --- class ---
        /// <summary>Card has at least one of these.</summary>
        public List<Archetype> ArchetypesAny = new List<Archetype>();
        /// <summary>Card has all of these.</summary>
        public List<Archetype> ArchetypesAll = new List<Archetype>();
        /// <summary>Card has none of these.</summary>
        public List<Archetype> ArchetypesNone = new List<Archetype>();

        /// <summary>Only cards this hero could be offered anyway — the same
        /// rule the shop and draft use (CardPoolRoller.ClassifyForPlayer).
        /// This is the normal case for a pack that should feel "yours".</summary>
        public bool HeroPool;

        /// <summary>Only classless cards — Colorless-only or no archetype at
        /// all, the ones every hero can be offered.</summary>
        public bool NeutralOnly;

        /// <summary>
        /// Card is ONE OF these sharing shapes. The one field here that is a
        /// union rather than another AND: every card is exactly one shape, so
        /// "cross-class, universal or signed" is a list, which is the only way
        /// to say it — every other field narrows, and narrowing can never add
        /// the universal cards back in.
        ///
        /// Empty = no restriction, the usual.
        /// </summary>
        public List<CardSharing> SharingAny = new List<CardSharing>();

        // --- hero signing ---
        /// <summary>Signed to this specific hero id.</summary>
        public string HeroId;
        /// <summary>Signed to the hero of whoever is opening the pack.</summary>
        public bool SignedToMe;
        /// <summary>Not signed to anybody.</summary>
        public bool UnsignedOnly;

        // --- tribe / tags ---
        public List<string> TribesAny = new List<string>();
        public List<string> TribesAll = new List<string>();
        public List<string> TribesNone = new List<string>();
        public List<string> TagsAny = new List<string>();
        public List<string> TagsAll = new List<string>();
        public List<string> TagsNone = new List<string>();

        // --- named cards ---
        /// <summary>Only these card ids. Empty = no restriction.</summary>
        public List<string> CardIds = new List<string>();
        public List<string> ExcludeCardIds = new List<string>();

        // --- energy ---
        public int? EnergyExact;
        public int? EnergyMin;
        public int? EnergyMax;
        /// <summary>Only cards the opener could actually play right now.</summary>
        public bool EnergyAtMostMyMax;

        // --- shape ---
        public PackCardKind Kind = PackCardKind.Any;
        /// <summary>Guy carrying this ability keyword, e.g. "lifesteal".</summary>
        public string HasAbilityId;
        public int? AttackMin;
        public int? HealthMin;
        /// <summary>Attack + health, for "a big body" without caring which.</summary>
        public int? TotalStatMin;

        // --- what the opener already owns ---
        /// <summary>False = never roll a card already in their deck.</summary>
        public bool AllowInDeck = true;
        /// <summary>True = ONLY roll cards already in their deck.</summary>
        public bool OnlyInDeck;

        /// <summary>Tokens (Clutter, the test cards) are excluded from
        /// everything by default. The Test Pack is the one thing that wants
        /// them, so it says so.</summary>
        public bool AllowTokens;

        // --- price ---
        public int? GoldMin;
        public int? GoldMax;

        /// <summary>
        /// Whether a catalog entry is a legal thing for this slot to roll.
        /// Reads as a list of narrowing conditions: unset filters pass
        /// everything, so the first one that fails ends it.
        /// </summary>
        public bool Matches(CardDefinition def, PackContext ctx)
        {
            if (def == null) return false;
            if (def.IsToken && !AllowTokens) return false;

            // Rarity is an ordered enum (Common < Rare < Epic < Mythic <
            // Legendary), so AtLeast/AtMost are plain comparisons.
            if (RarityExact.HasValue && def.Rarity != RarityExact.Value) return false;
            if (RarityAtLeast.HasValue && def.Rarity < RarityAtLeast.Value) return false;
            if (RarityAtMost.HasValue && def.Rarity > RarityAtMost.Value) return false;

            if (!MatchesKind(def)) return false;
            if (!MatchesClass(def, ctx)) return false;
            if (!MatchesSigning(def, ctx)) return false;
            if (!MatchesTribesAndTags(def)) return false;
            if (!MatchesNamed(def)) return false;
            if (!MatchesEnergy(def, ctx)) return false;
            if (!MatchesStats(def)) return false;
            if (!MatchesOwnership(def, ctx)) return false;

            if (GoldMin.HasValue && def.GoldCost < GoldMin.Value) return false;
            if (GoldMax.HasValue && def.GoldCost > GoldMax.Value) return false;

            return true;
        }

        bool MatchesKind(CardDefinition def)
        {
            bool isSpell = def is SpellCardDefinition;
            if (Kind == PackCardKind.Guy && isSpell) return false;
            if (Kind == PackCardKind.Spell && !isSpell) return false;
            return true;
        }

        bool MatchesClass(CardDefinition def, PackContext ctx)
        {
            // HeroPool defers to the one rule the shop and draft already use,
            // so "a card from my classes" can never drift between systems.
            //
            // With no player to ask, the question is unanswerable rather than
            // false, so it is not filtered on at all — the same way an unset
            // filter passes everything. Without this, pricing a pack globally
            // (PackDefinition.GoldCost, which has no player) would match zero
            // cards and quietly report every in-class pack as worth nothing.
            if (HeroPool && ctx?.Player != null &&
                CardPoolRoller.ClassifyForPlayer(def, ctx.Player) == null)
                return false;

            if (NeutralOnly && HasRealClass(def)) return false;
            if (SharingAny.Count > 0 && !SharingAny.Contains(def.Sharing)) return false;

            if (ArchetypesAny.Count > 0)
            {
                bool any = false;
                foreach (var archetype in ArchetypesAny)
                    if (Has(def.Archetypes, archetype)) { any = true; break; }
                if (!any) return false;
            }
            foreach (var archetype in ArchetypesAll)
                if (!Has(def.Archetypes, archetype)) return false;
            foreach (var archetype in ArchetypesNone)
                if (Has(def.Archetypes, archetype)) return false;

            return true;
        }

        bool MatchesSigning(CardDefinition def, PackContext ctx)
        {
            bool signed = def.Heroes != null && def.Heroes.Count > 0;
            if (UnsignedOnly && signed) return false;
            if (!string.IsNullOrEmpty(HeroId) && !def.HasHero(HeroId)) return false;
            if (SignedToMe)
            {
                string mine = ctx?.Player?.HeroId;
                if (string.IsNullOrEmpty(mine) || !def.HasHero(mine)) return false;
            }
            return true;
        }

        bool MatchesTribesAndTags(CardDefinition def)
        {
            if (TribesAny.Count > 0)
            {
                bool any = false;
                foreach (var tribe in TribesAny)
                    if (def.HasTribe(tribe)) { any = true; break; }
                if (!any) return false;
            }
            foreach (var tribe in TribesAll)
                if (!def.HasTribe(tribe)) return false;
            foreach (var tribe in TribesNone)
                if (def.HasTribe(tribe)) return false;

            if (TagsAny.Count > 0)
            {
                bool any = false;
                foreach (var tag in TagsAny)
                    if (def.HasTag(tag)) { any = true; break; }
                if (!any) return false;
            }
            foreach (var tag in TagsAll)
                if (!def.HasTag(tag)) return false;
            foreach (var tag in TagsNone)
                if (def.HasTag(tag)) return false;

            return true;
        }

        bool MatchesNamed(CardDefinition def)
        {
            if (CardIds.Count > 0 && !CardIds.Contains(def.CardId)) return false;
            if (ExcludeCardIds.Contains(def.CardId)) return false;
            return true;
        }

        bool MatchesEnergy(CardDefinition def, PackContext ctx)
        {
            if (EnergyExact.HasValue && def.EnergyCost != EnergyExact.Value) return false;
            if (EnergyMin.HasValue && def.EnergyCost < EnergyMin.Value) return false;
            if (EnergyMax.HasValue && def.EnergyCost > EnergyMax.Value) return false;
            if (EnergyAtMostMyMax && ctx?.Player != null &&
                def.EnergyCost > ctx.Player.EnergyPerTurn) return false;
            return true;
        }

        bool MatchesStats(CardDefinition def)
        {
            bool wantsStats = AttackMin.HasValue || HealthMin.HasValue ||
                              TotalStatMin.HasValue || !string.IsNullOrEmpty(HasAbilityId);
            if (!wantsStats) return true;

            // Only guys have stats or abilities, so any stat requirement rules
            // spells out rather than silently passing them.
            if (!(def is GuyCardDefinition guy)) return false;

            if (AttackMin.HasValue && guy.BaseAttack < AttackMin.Value) return false;
            if (HealthMin.HasValue && guy.BaseHealth < HealthMin.Value) return false;
            if (TotalStatMin.HasValue &&
                guy.BaseAttack + guy.BaseHealth < TotalStatMin.Value) return false;

            if (!string.IsNullOrEmpty(HasAbilityId))
            {
                bool found = false;
                if (guy.Abilities != null)
                    foreach (var ability in guy.Abilities)
                        if (ability != null && ability.Id == HasAbilityId) { found = true; break; }
                if (!found) return false;
            }
            return true;
        }

        bool MatchesOwnership(CardDefinition def, PackContext ctx)
        {
            if (AllowInDeck && !OnlyInDeck) return true;          // the common case
            bool inDeck = InDeck(def, ctx?.Player);
            if (!AllowInDeck && inDeck) return false;
            if (OnlyInDeck && !inDeck) return false;
            return true;
        }

        static bool InDeck(CardDefinition def, Player player)
        {
            if (player?.Deck == null) return false;
            foreach (var card in player.Deck)
                if (card != null && card.DefinitionId == def.CardId) return true;
            return false;
        }

        /// <summary>Colorless means "no class", so a card whose only archetype
        /// is Colorless (or that has none) counts as neutral.</summary>
        static bool HasRealClass(CardDefinition def)
        {
            if (def.Archetypes == null) return false;
            foreach (var archetype in def.Archetypes)
                if (archetype != Archetype.Colorless) return true;
            return false;
        }

        static bool Has(List<Archetype> list, Archetype archetype)
            => list != null && list.Contains(archetype);
    }
}
