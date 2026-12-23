using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Core.Abilities;
using Game.Core.State;

namespace Game.Client.View
{
    /// <summary>
    /// The words in a card's text box. Abilities write THEMSELVES, from the same
    /// data the rules run on, so a card can never be silent about one or quote a
    /// number that has since been rebalanced. A BASIC ability (<see cref="Keywords"/>)
    /// is one highlighted word, and what it means is one click away
    /// (CardPreviewLayer); every other ability is its full sentence, so nobody has
    /// to look up a made-up word. A card's description only holds what its abilities
    /// can't say (what a spell does, a conjure), and flavor text comes last, in italics.
    /// </summary>
    public static class CardText
    {
        public const string KeywordHex = "F2C14E";
        const string FlavorHex = "B4BCCB";

        /// <summary>The abilities basic enough to print as one word, by abilityId:
        /// simple combat rules a player learns once. Everything not listed prints as
        /// its sentence from abilities.json. Easily changeable.</summary>
        static readonly HashSet<string> Keywords = new HashSet<string>
        {
            "defend", "thorns", "dodge", "overkill", "pierce", "precision",
            "doubletap", "lifesteal", "instakill",
        };

        public static bool IsKeyword(string abilityId) => Keywords.Contains(abilityId);

        /// <summary>One ability as the card prints it: the keyword if it is a basic
        /// one, else its whole sentence. An id the database doesn't know can't be
        /// put into words, so it shows as itself.</summary>
        public static string AbilityLine(string abilityId, int x) =>
            !IsKeyword(abilityId) && AbilityRuntime.Database.TryGet(abilityId, out var ability)
                ? ability.Describe(x)
                : Keyword(abilityId, x);

        /// <summary>An ability in as few words as it can be told apart: "Pierce",
        /// "Defend 2". The number is left out when it means nothing to the ability,
        /// and Dodge, which counts in tens of percent, says "Dodge 50%".</summary>
        public static string Keyword(string abilityId, int x)
        {
            if (!AbilityRuntime.Database.TryGet(abilityId, out var ability)) return Highlight($"{abilityId} {x}");
            string rules = ability.DescriptionTemplate ?? "";
            string number = rules.Contains("{X}0%") ? $" {x}0%" : rules.Contains("{X}") ? $" {x}" : "";
            return Highlight(ability.DisplayName + number);
        }

        /// <summary>The look every keyword has, on the card and in the panel.</summary>
        public static string Highlight(string words) => $"<b><color=#{KeywordHex}>{words}</color></b>";

        /// <summary>Everything the text box says, or null for nothing. A copy in a
        /// match prints the abilities it has right now, including granted ones.</summary>
        public static string Face(CardDefinition def, CardInstance inst, CardSkin skin)
        {
            var parts = new List<string>();
            var abilities = inst?.Abilities ?? (def as GuyCardDefinition)?.Abilities;
            if (abilities != null)
                parts.AddRange(abilities.Where(a => a != null).Select(a => AbilityLine(a.Id, a.X)));

            string rules = skin.RulesFor(def);
            if (!string.IsNullOrWhiteSpace(rules)) parts.Add(rules);

            string text = string.Join("\n", parts);
            if (!string.IsNullOrWhiteSpace(skin.Flavor))
                text += (text.Length > 0 ? "\n\n" : "") + $"<i><color=#{FlavorHex}>{skin.Flavor}</color></i>";
            return text.Length > 0 ? text : null;
        }
    }
}
