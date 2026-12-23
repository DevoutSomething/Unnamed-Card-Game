using System.Collections.Generic;
using Game.Cards;
using Game.Core.State;
using Newtonsoft.Json;
using UnityEngine;

namespace Game.Client
{
    /// <summary>
    /// What this player has equipped: card arts (for every hero, or for one hero)
    /// and hero skins, plus the hero they play by default. Remembered between
    /// sessions in PlayerPrefs, like the player's name.
    ///
    /// The order a card's art is decided in, most specific first:
    ///   1. your pick for that hero;
    ///   2. the hero's own version of the card (Rend for the Berserker);
    ///   3. your pick for all heroes;
    ///   4. the card's normal art.
    /// So a hero's version is on until you pick something else for that hero.
    ///
    /// Everything counts as unlocked. A match never reads this: it gets the
    /// finished answer for the hero being played (see <see cref="LookFor"/>).
    /// </summary>
    public class CosmeticLoadout
    {
        const string PrefKey = "ucg.loadout";

        /// <summary>cardId -> artId, for every hero.</summary>
        public Dictionary<string, string> CardArts = new Dictionary<string, string>();
        /// <summary>heroId -> (cardId -> artId), for that hero only.</summary>
        public Dictionary<string, Dictionary<string, string>> HeroCardArts =
            new Dictionary<string, Dictionary<string, string>>();
        /// <summary>heroId -> skinId. Missing = the hero's normal look.</summary>
        public Dictionary<string, string> HeroSkins = new Dictionary<string, string>();
        /// <summary>The hero the lobbies start on. Null = never chosen.</summary>
        public string HeroId;

        // ------------------------------------------------------------------
        // Card arts. heroId null = "all heroes" throughout.
        // ------------------------------------------------------------------

        /// <summary>Exactly what was picked at this level, or null for nothing.</summary>
        public string PickedArt(string cardId, string heroId)
        {
            if (cardId == null) return null;
            if (string.IsNullOrEmpty(heroId)) return CardArts.TryGetValue(cardId, out string all) ? all : null;
            return HeroCardArts.TryGetValue(heroId, out var picks) && picks.TryGetValue(cardId, out string one) ? one : null;
        }

        /// <summary>Equips an art at one level; null takes the pick away again.</summary>
        public void PickArt(string cardId, string heroId, string artId)
        {
            if (string.IsNullOrEmpty(cardId)) return;
            var picks = CardArts;
            if (!string.IsNullOrEmpty(heroId) && !HeroCardArts.TryGetValue(heroId, out picks))
                HeroCardArts[heroId] = picks = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(artId)) picks.Remove(cardId);
            else picks[cardId] = artId;
        }

        /// <summary>The art this card really shows for a hero (null = no hero in
        /// particular), after the whole order above. Null if the card has no arts.
        /// A pick that no longer exists, or belongs to another hero, is skipped.</summary>
        public CardArt ArtFor(string cardId, string heroId, CardSkinLibrary skins)
        {
            var arts = skins.ArtsFor(cardId);
            if (!string.IsNullOrEmpty(heroId))
            {
                var mine = Wearable(arts, PickedArt(cardId, heroId), heroId);
                if (mine != null) return mine;
                foreach (var art in arts)
                    if (art != null && art.HeroId == heroId) return art;
            }
            var forAll = Wearable(arts, PickedArt(cardId, null), heroId);
            return forAll != null ? forAll : CardSkinLibrary.PickArt(arts, heroId, null);
        }

        static CardArt Wearable(IReadOnlyList<CardArt> arts, string artId, string heroId)
        {
            if (string.IsNullOrEmpty(artId)) return null;
            foreach (var art in arts)
                if (art != null && art.ArtId == artId && CardSkinLibrary.CanWear(art, heroId)) return art;
            return null;
        }

        // ------------------------------------------------------------------
        // Hero skins
        // ------------------------------------------------------------------

        /// <summary>The skin equipped on a hero, or null for its normal look.</summary>
        public string SkinOf(string heroId) =>
            heroId != null && HeroSkins.TryGetValue(heroId, out string skinId) ? skinId : null;

        public void PickSkin(string heroId, string skinId)
        {
            if (string.IsNullOrEmpty(heroId)) return;
            if (string.IsNullOrEmpty(skinId)) HeroSkins.Remove(heroId);
            else HeroSkins[heroId] = skinId;
        }

        // ------------------------------------------------------------------
        // Into a match
        // ------------------------------------------------------------------

        /// <summary>
        /// The finished look for a match played as this hero. Lists the cards whose
        /// art was picked, even where the pick is the usual art: a pick also has to
        /// beat an art set on a single copy, and it can only do that if it is listed.
        /// A pick that isn't being worn (its art is gone) is left out.
        /// </summary>
        public PlayerLook LookFor(string heroId, CardSkinLibrary skins)
        {
            var look = new PlayerLook { HeroSkinId = SkinOf(heroId) };
            var cards = new HashSet<string>(CardArts.Keys);
            if (heroId != null && HeroCardArts.TryGetValue(heroId, out var picks)) cards.UnionWith(picks.Keys);
            foreach (string cardId in cards)
            {
                var worn = ArtFor(cardId, heroId, skins);
                var usual = CardSkinLibrary.PickArt(skins.ArtsFor(cardId), heroId, null);
                if (worn == null) continue;
                bool picked = worn.ArtId == PickedArt(cardId, heroId) || worn.ArtId == PickedArt(cardId, null);
                if (picked || worn != usual) look.CardArts[cardId] = worn.ArtId;
            }
            return look;
        }

        // ------------------------------------------------------------------
        // Saving
        // ------------------------------------------------------------------

        public string ToJson() => JsonConvert.SerializeObject(this);

        /// <summary>Never null, whatever the text says: a damaged save just means
        /// starting again with nothing equipped.</summary>
        public static CosmeticLoadout FromJson(string json)
        {
            CosmeticLoadout loaded = null;
            if (!string.IsNullOrWhiteSpace(json))
            {
                try { loaded = JsonConvert.DeserializeObject<CosmeticLoadout>(json); }
                catch (JsonException e) { Debug.LogWarning($"CosmeticLoadout: saved picks were unreadable ({e.Message})."); }
            }
            loaded = loaded ?? new CosmeticLoadout();
            loaded.CardArts = loaded.CardArts ?? new Dictionary<string, string>();
            loaded.HeroCardArts = loaded.HeroCardArts ?? new Dictionary<string, Dictionary<string, string>>();
            loaded.HeroSkins = loaded.HeroSkins ?? new Dictionary<string, string>();
            foreach (string heroId in new List<string>(loaded.HeroCardArts.Keys))
                if (loaded.HeroCardArts[heroId] == null) loaded.HeroCardArts.Remove(heroId);
            return loaded;
        }

        public static CosmeticLoadout Load() => FromJson(PlayerPrefs.GetString(PrefKey, ""));

        public void Save()
        {
            PlayerPrefs.SetString(PrefKey, ToJson());
            PlayerPrefs.Save();
        }
    }
}
