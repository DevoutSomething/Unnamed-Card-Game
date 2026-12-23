using System.Collections.Generic;
using Game.Cards;

namespace Game.Core.Heroes
{
    /// <summary>
    /// One playable hero. For now a hero is purely a way to organize a set of
    /// cards: the identity a player picks before a match, which decides the fixed
    /// cards they always start with and (via the cards themselves) the pool they
    /// draw from. Authored in Assets/GameData/heroes.json — a plain class (no
    /// UnityEngine) so a headless server can load the same JSON without Unity,
    /// exactly like <see cref="Game.Core.Abilities.AbilityDefinition"/>.
    ///
    /// A card belongs to a hero when the card's own Heroes list contains this
    /// HeroId; the hero does NOT enumerate its pool. That one direction
    /// (card -> hero) is the whole mapping, so adding a card to a hero is a
    /// one-line edit on the card. The pool is resolved fast at runtime from a
    /// reverse index built once when the card catalog is configured.
    ///
    /// Art lives elsewhere on purpose: like CardDefinition has no art (CardArt +
    /// CardSkinLibrary own that), a hero's portraits are pictures found by name
    /// (HeroPortraits); this only lists which skins exist and what they're called.
    /// </summary>
    public class HeroDefinition
    {
        public string HeroId;
        public string DisplayName;

        /// <summary>A sentence or two on how this hero plays, for the Heroes screen.</summary>
        public string Summary = "";

        /// <summary>Free-form playstyle words ("aggressive", "lifesteal") shown next
        /// to the classes. Display only; no rule reads them.</summary>
        public List<string> Tags = new();

        /// <summary>Extra looks besides the normal one, which every hero has and
        /// which is never listed here.</summary>
        public List<HeroSkin> Skins = new();

        /// <summary>This hero's class identity: the archetypes its shop draws from.
        /// A card is offered when it shares any of these (Colorless aside — that
        /// means "no class"). Every hero has exactly <see cref="ArchetypeCount"/>;
        /// HeroLoader errors on any that doesn't.</summary>
        public List<Archetype> Archetypes = new();

        public const int ArchetypeCount = 2;

        /// <summary>The fixed cards this hero always opens with, as
        /// (card id, quantity) pairs — e.g. ("brawler_01", 2) means two copies.
        /// Empty for a hero whose base deck hasn't been authored yet.</summary>
        public List<(string CardId, int Quantity)> BaseDeck = new();
    }

    /// <summary>One alternate look of a hero. Its picture is
    /// Resources/UI/heroes/{heroId}__{skinId}.png.</summary>
    public class HeroSkin
    {
        /// <summary>The SkinId of a hero's normal look.</summary>
        public const string BaseId = "base";

        public string SkinId;
        public string Name;
    }
}
