using System.Collections.Generic;

namespace Game.Core.State {
    /// <summary>
    /// How one player's side LOOKS in a match: their hero's skin and the card arts
    /// they equipped in the Collection. Cosmetic only — no rule may ever read it.
    ///
    /// It holds the finished answer for the hero being played (the client has
    /// already merged "for all heroes" and "for this hero" picks, see
    /// CosmeticLoadout.LookFor), and lives on the Player rather than being stamped
    /// on each card, so a card conjured or bought mid-match follows it too.
    /// Travels with the state, which is how your opponent sees your arts.
    /// </summary>
    public class PlayerLook {
        // Easily changeable. Far above anything the game sends: they only stop a
        // tampered guest from bloating every message the host sends back.
        public const int MaxCardArts = 500;
        public const int MaxIdLength = 64;

        /// <summary>The hero's skin id. Null = the hero's normal look.</summary>
        public string HeroSkinId;

        /// <summary>cardId -> artId, only where it isn't what the card would show anyway.</summary>
        public Dictionary<string, string> CardArts = new();

        /// <summary>The equipped art for a card, or null for the usual one.</summary>
        public string ArtFor(string cardId) =>
            cardId != null && CardArts != null && CardArts.TryGetValue(cardId, out string artId) ? artId : null;

        /// <summary>A copy that is safe to keep, whoever sent it: nothing blank,
        /// nothing over-long, not too many. An id nobody knows is harmless, the
        /// card just shows its normal art.</summary>
        public static PlayerLook Clean(PlayerLook look) {
            var clean = new PlayerLook();
            if (look == null) return clean;
            if (IsUsable(look.HeroSkinId)) clean.HeroSkinId = look.HeroSkinId;
            if (look.CardArts != null)
                foreach (var pick in look.CardArts) {
                    if (clean.CardArts.Count >= MaxCardArts) break;
                    if (IsUsable(pick.Key) && IsUsable(pick.Value)) clean.CardArts[pick.Key] = pick.Value;
                }
            return clean;
        }

        static bool IsUsable(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= MaxIdLength;
    }
}
