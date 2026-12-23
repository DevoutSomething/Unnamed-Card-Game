using System;
using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Core.Abilities;
using Game.Core.Heroes;
using Game.Core.Server;
using Game.Core.State;

namespace Game.Client.View
{
    /// <summary>Guys, spells, or both.</summary>
    public enum CardKind { Any, Guy, Spell }

    /// <summary>
    /// What the Collection is narrowed down to. Any match within one filter, all
    /// filters together; an empty filter lets everything through. There is no UI in
    /// here, so it can be tested without a screen.
    /// </summary>
    public class CollectionFilter
    {
        // ------------------------------------------------------ easily changeable
        /// <summary>The last cost bucket: this much or more ("7+").</summary>
        public const int TopCost = 7;
        const string TestTag = "test";

        /// <summary>Looked for in the card's name, its skins' names, its rules text
        /// and its abilities' names.</summary>
        public string Search = "";
        /// <summary>Only cards this hero can be offered. Null = every card.</summary>
        public string HeroId;
        public CardKind Kind = CardKind.Any;
        /// <summary>Colorless stands for "no class".</summary>
        public List<Archetype> Classes = new List<Archetype>();
        /// <summary>Energy costs; TopCost stands for that much or more.</summary>
        public List<int> Costs = new List<int>();
        public List<Rarity> Rarities = new List<Rarity>();
        public List<string> AbilityIds = new List<string>();
        /// <summary>Tags and tribes together: on screen they are the same kind of thing.</summary>
        public List<string> Tags = new List<string>();

        public bool IsEmpty =>
            string.IsNullOrWhiteSpace(Search) && string.IsNullOrEmpty(HeroId) && Kind == CardKind.Any
            && Classes.Count == 0 && Costs.Count == 0 && Rarities.Count == 0
            && AbilityIds.Count == 0 && Tags.Count == 0;

        public void Clear()
        {
            Search = "";
            HeroId = null;
            Kind = CardKind.Any;
            Classes.Clear();
            Costs.Clear();
            Rarities.Clear();
            AbilityIds.Clear();
            Tags.Clear();
        }

        /// <summary>Whether the Collection shows a card at all. Test cards never;
        /// tokens do, because players meet them in matches.</summary>
        public static bool IsListed(CardDefinition def) => def != null && !def.HasTag(TestTag);

        /// <param name="alsoKnownAs">Other names the search finds it by (its skins').</param>
        public bool Matches(CardDefinition def, IEnumerable<string> alsoKnownAs = null)
        {
            if (def == null) return false;
            if (Kind == CardKind.Guy && !(def is GuyCardDefinition)) return false;
            if (Kind == CardKind.Spell && !(def is SpellCardDefinition)) return false;
            if (Rarities.Count > 0 && !Rarities.Contains(def.Rarity)) return false;
            if (Costs.Count > 0 && !Costs.Any(c => CostBucket(c) == CostBucket(def.EnergyCost))) return false;
            if (Classes.Count > 0 && !ClassesOf(def).Any(Classes.Contains)) return false;
            if (AbilityIds.Count > 0 && !AbilitiesOf(def).Any(AbilityIds.Contains)) return false;
            if (Tags.Count > 0 && !TagsOf(def).Any(Tags.Contains)) return false;
            if (!string.IsNullOrEmpty(HeroId) && !CanBeOffered(def, HeroId)) return false;
            return MatchesSearch(def, alsoKnownAs);
        }

        bool MatchesSearch(CardDefinition def, IEnumerable<string> alsoKnownAs)
        {
            if (string.IsNullOrWhiteSpace(Search)) return true;
            string wanted = Search.Trim();
            bool Has(string text) => text != null && text.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0;

            return Has(def.DisplayName)
                   || Has((def.Description ?? "").Replace("{name}", def.DisplayName ?? ""))
                   || AbilitiesOf(def).Any(id => Has(AbilityName(id)))
                   || (alsoKnownAs != null && alsoKnownAs.Any(Has));
        }

        // ------------------------------------------------------------------
        // What a card has. The drop-downs are filled from these too, so they
        // can only offer values the filter would find.
        // ------------------------------------------------------------------

        public static int CostBucket(int energyCost) => Math.Min(energyCost, TopCost);

        /// <summary>A card's real classes, or just Colorless when it has none.</summary>
        public static List<Archetype> ClassesOf(CardDefinition def)
        {
            var classes = CardView.ClassesOf(def);
            if (classes.Count == 0) classes.Add(Archetype.Colorless);
            return classes;
        }

        public static IEnumerable<string> TagsOf(CardDefinition def) =>
            (def.Tags ?? new List<string>()).Concat(def.Tribes ?? new List<string>());

        /// <summary>A guy's abilities, or the one a spell grants.</summary>
        public static IEnumerable<string> AbilitiesOf(CardDefinition def)
        {
            if (def is GuyCardDefinition guy && guy.Abilities != null)
                return guy.Abilities.Where(a => a != null && !string.IsNullOrWhiteSpace(a.Id)).Select(a => a.Id);
            return def is SpellCardDefinition spell && spell.GrantsAbility
                ? new[] { spell.GrantAbilityId }
                : new string[0];
        }

        public static string AbilityName(string abilityId) =>
            AbilityRuntime.Database.TryGet(abilityId, out var ability) ? ability.DisplayName : abilityId;

        /// <summary>Whether a hero could be offered a card, by the same rule the
        /// shop and the draft use.</summary>
        public static bool CanBeOffered(CardDefinition def, string heroId)
        {
            var player = new Player(0) { HeroId = heroId };
            var hero = HeroRuntime.Database.Get(heroId);
            if (hero != null) player.Archetypes = new List<Archetype>(hero.Archetypes);
            return CardPoolRoller.IsInPool(def, player);
        }
    }
}
