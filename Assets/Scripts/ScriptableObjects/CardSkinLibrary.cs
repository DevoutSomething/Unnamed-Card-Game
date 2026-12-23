using System.Collections.Generic;
using Game.Core.State;
using UnityEngine;

namespace Game.Cards {

    /// <summary>
    /// Runtime registry of every cosmetic part. Resolves how a given copy of a
    /// card looks (Resolve) and assembles arbitrary combos with validation, so
    /// combos never have to be hand-authored one by one.
    ///
    /// Like CardDatabase, parts are NOT hand-registered: every CardArt / CardBorder
    /// / CardLayout / CardBack asset under a Resources/<see cref="ResourcesPath"/>
    /// folder is discovered automatically, so the assets themselves are the single
    /// source of truth.
    /// </summary>
    public class CardSkinLibrary {

        /// <summary>
        /// Subfolder (under any "Resources" folder) scanned for cosmetic assets.
        /// Only parts here are live.
        /// </summary>
        public const string ResourcesPath = "Skins";

        /// <summary>
        /// LayoutId of the layout used as the fallback when no rarity/card-specific
        /// layout applies. Author one CardLayout asset with this id.
        /// </summary>
        public const string DefaultLayoutId = "default";

        readonly List<CardArt> _arts = new();
        readonly List<CardBorder> _borders = new();
        readonly List<CardLayout> _layouts = new();
        readonly List<CardBack> _backs = new();
        readonly Dictionary<string, List<CardArt>> _artsByCard = new();
        readonly HashSet<string> _warned = new();   // one line per bad art, not one per redraw
        bool _loaded;

        /// <summary>Which hero a player is, by player id (null = none / not in a
        /// match). Set once by GameController; it's what turns a card into its
        /// owner's version of it.</summary>
        public System.Func<int, string> HeroOfPlayer;

        /// <summary>The art a player equipped for a card: (player id, card id) ->
        /// art id, null = nothing in particular. Set once by GameController from
        /// the match's PlayerLook, so both players see each other's picks.</summary>
        public System.Func<int, string, string> ArtOfPlayer;

        /// <summary>Fallback layout (the CardLayout whose id is <see cref="DefaultLayoutId"/>).</summary>
        public CardLayout DefaultLayout {
            get {
                EnsureLoaded();
                return FindById(_layouts, l => l.LayoutId, DefaultLayoutId);
            }
        }

        /// <summary>
        /// Discover every cosmetic asset under Resources/<see cref="ResourcesPath"/>
        /// and (re)build the part lists. Called automatically on first use; call it
        /// explicitly from a bootstrap to control when the load hitch happens.
        /// </summary>
        public void Load() {
            Use(Resources.LoadAll<CardArt>(ResourcesPath),
                Resources.LoadAll<CardBorder>(ResourcesPath),
                Resources.LoadAll<CardLayout>(ResourcesPath),
                Resources.LoadAll<CardBack>(ResourcesPath));
        }

        /// <summary>Uses exactly these parts instead of what's on disk (Load does
        /// this with everything it finds; tests do it with parts they made up).</summary>
        public void Use(IEnumerable<CardArt> arts, IEnumerable<CardBorder> borders,
                        IEnumerable<CardLayout> layouts, IEnumerable<CardBack> backs = null) {
            _arts.Clear();
            _borders.Clear();
            _layouts.Clear();
            _backs.Clear();
            _artsByCard.Clear();
            _warned.Clear();
            _arts.AddRange(arts);
            _borders.AddRange(borders);
            _layouts.AddRange(layouts);
            if (backs != null) _backs.AddRange(backs);
            foreach (var art in _arts) {
                if (art == null || string.IsNullOrEmpty(art.CardId)) continue;
                if (!_artsByCard.TryGetValue(art.CardId, out var list))
                    _artsByCard[art.CardId] = list = new List<CardArt>();
                list.Add(art);
            }
            _loaded = true;
        }

        static readonly List<CardArt> NoArts = new();

        /// <summary>All arts authored for a given card.</summary>
        public IReadOnlyList<CardArt> ArtsFor(string cardId) {
            EnsureLoaded();
            return cardId != null && _artsByCard.TryGetValue(cardId, out var list) ? list : NoArts;
        }

        /// <summary>
        /// How this copy of the card looks: its art (see <see cref="PickArt"/>), the
        /// layout that art asks for, and the frame of the card's rarity. Never
        /// null, and best-effort when parts are missing. inst may be null (a card
        /// outside a match), which simply means the normal art.
        /// </summary>
        public CardSkin Resolve(CardDefinition card, CardInstance inst = null) {
            if (card == null) return new CardSkin();
            EnsureLoaded();

            var arts = ArtsFor(card.CardId);
            string hero = inst != null ? HeroOfPlayer?.Invoke(inst.OwnerId) : null;
            string wanted = inst?.ArtId;
            string equipped = inst != null ? ArtOfPlayer?.Invoke(inst.OwnerId, card.CardId) : null;
            var art = PickArt(arts, hero, wanted, equipped);
            if (!string.IsNullOrEmpty(wanted) && !HasArt(arts, wanted))
                WarnOnce($"card '{card.CardId}' has no art '{wanted}', using the normal one.");

            var skin = Compose(card, art, arts);
            if (skin.IsValidFor(card, out string error)) return skin;

            WarnOnce($"art '{art?.ArtId}' on '{card.CardId}' is invalid ({error}), using the normal one.");
            return Compose(card, PickArt(arts, null, null), arts);
        }

        /// <summary>
        /// Which of a card's arts to show, most specific first:
        ///   1. what the owner equipped (their Collection picks, already settled
        ///      for the hero they're playing: see CosmeticLoadout);
        ///   2. the owner's hero has their own version;
        ///   3. the art this copy asked for (CardInstance.ArtId);
        ///   4. "base", the card's normal art.
        /// An equipped art this build doesn't have, or that belongs to another
        /// hero, is passed over without a word: online, the other player may
        /// simply have a newer picture.
        /// With none of those (a card whose only art is an alternate one) it takes
        /// any art that isn't another hero's.
        /// </summary>
        public static CardArt PickArt(IReadOnlyList<CardArt> arts, string heroId, string artId,
                                      string equippedId = null) {
            if (!string.IsNullOrEmpty(equippedId))
                foreach (var art in arts)
                    if (art != null && art.ArtId == equippedId && CanWear(art, heroId)) return art;

            CardArt asked = null, normal = null, any = null;
            foreach (var art in arts) {
                if (art == null) continue;
                bool isHeroes = !string.IsNullOrEmpty(art.HeroId);
                if (isHeroes && art.HeroId == heroId) return art;
                if (!string.IsNullOrEmpty(artId) && art.ArtId == artId) asked = art;
                if (art.ArtId == CardArt.BaseId) normal = art;
                if (!isHeroes && any == null) any = art;
            }
            return asked != null ? asked : normal != null ? normal : any;
        }

        /// <summary>Whether a card may show this art when played by this hero: a
        /// hero's own version is theirs alone. heroId null = no hero in particular.</summary>
        public static bool CanWear(CardArt art, string heroId) =>
            art != null && (string.IsNullOrEmpty(art.HeroId) || art.HeroId == heroId);

        CardSkin Compose(CardDefinition card, CardArt art, IReadOnlyList<CardArt> arts) {
            // No picture yet: borrow the normal one, drawn the normal way. The
            // name and flavor text still apply, so a skin can be written first
            // and painted later.
            CardArt standIn = null;
            if (art != null && art.Image == null) {
                var normal = PickArt(arts, null, null);
                if (normal != null && normal != art && normal.Image != null) standIn = normal;
            }

            var drawn = standIn != null ? standIn : art;
            CardLayout layout = null;
            if (drawn != null && !string.IsNullOrEmpty(drawn.LayoutId)) {
                layout = FindById(_layouts, l => l.LayoutId, drawn.LayoutId);
                if (layout == null)
                    WarnOnce($"art '{drawn.ArtId}' on '{card.CardId}' wants layout '{drawn.LayoutId}', " +
                             "which doesn't exist; using the default.");
            }

            return new CardSkin {
                Art = art,
                StandIn = standIn,
                Border = DefaultBorderFor(card),
                Layout = layout != null ? layout : DefaultLayout,
            };
        }

        static bool HasArt(IReadOnlyList<CardArt> arts, string artId) {
            foreach (var art in arts)
                if (art != null && art.ArtId == artId) return true;
            return false;
        }

        void WarnOnce(string message) {
            if (_warned.Add(message)) Debug.LogWarning("CardSkinLibrary: " + message);
        }

        /// <summary>
        /// Like TryCompose, but also enforces the card-level rules: the art must
        /// belong to the card and border/layout must accept its meta tags.
        /// Use this when composing a skin for a known card (the usual case).
        /// </summary>
        public bool TryComposeFor(CardDefinition card, string artId, string borderId, string layoutId,
                                  out CardSkin skin, out string error) {
            EnsureLoaded();
            skin = new CardSkin {
                Art = FindById(_arts, a => a.ArtId, artId),
                Border = FindById(_borders, b => b.BorderId, borderId),
                Layout = FindById(_layouts, l => l.LayoutId, layoutId),
            };
            return skin.IsValidFor(card, out error);
        }

        /// <summary>
        /// Build a specific combo and report whether it is valid. Picks an art/
        /// border/layout by id (null id = leave that slot empty).
        /// </summary>
        public bool TryCompose(string artId, string borderId, string layoutId,
                               out CardSkin skin, out string error) {
            EnsureLoaded();
            skin = new CardSkin {
                Art = FindById(_arts, a => a.ArtId, artId),
                Border = FindById(_borders, b => b.BorderId, borderId),
                Layout = FindById(_layouts, l => l.LayoutId, layoutId),
            };
            return skin.IsValid(out error);
        }

        /// <summary>Every border that can legally pair with the given art.</summary>
        public List<CardBorder> CompatibleBorders(CardArt art) {
            EnsureLoaded();
            var result = new List<CardBorder>();
            foreach (var b in _borders)
                if (b != null && b.IsCompatibleWith(art))
                    result.Add(b);
            return result;
        }

        void EnsureLoaded() {
            if (!_loaded) Load();
        }

        CardBorder DefaultBorderFor(CardDefinition card) {
            // The frame says the card's rarity, never its class.
            // Most-specific wins: a border that *requires* card tags beats the
            // generic one for cards that carry them, so a one-off frame is possible.
            CardBorder best = null;
            int bestSpecificity = -1;
            foreach (var b in _borders) {
                if (b == null || b.Unlock != UnlockSource.Rarity || b.RarityForDefault != card.Rarity) continue;
                if (!b.IsCompatibleWith(card)) continue;
                int specificity = b.RequiredCardTags?.Count ?? 0;
                if (specificity > bestSpecificity) {
                    best = b;
                    bestSpecificity = specificity;
                }
            }
            return best;
        }

        static T FindById<T>(List<T> list, System.Func<T, string> idOf, string id) where T : Object {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var item in list)
                if (item != null && idOf(item) == id)
                    return item;
            return null;
        }
    }
}
