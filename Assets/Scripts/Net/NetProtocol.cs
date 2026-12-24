using System.Collections.Generic;
using System.Linq;
using System.Text;
using Game.Cards;
using Game.Core.Abilities;
using Game.Core.Heroes;
using Game.Core.Packs;
using Game.Core.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace Game.Net
{
    /// <summary>
    /// "Are we running the same game?" — checked once, in the join handshake.
    ///
    /// The host runs every rule with ITS card/ability/hero data, but the guest
    /// draws cards, descriptions and tooltips from ITS OWN local assets. Two
    /// different builds (new code, or one player hasn't run Cards ▸ Pipeline ▸
    /// Import All) would play silently wrong: unknown card ids, wrong stats on
    /// screen, missing cards. So the guest sends a fingerprint of its build and
    /// the host turns away a mismatch with a clear message instead.
    ///
    /// The fingerprint hashes <see cref="Version"/> plus every card's id, type,
    /// cost, gold cost, stats, rarity, archetypes, tags and abilities, every
    /// ability's rules, every hero's archetypes every augment's rarity and
    /// abilities, and every pack and shop slot — anything that, if it differed, would make the two screens disagree.
    /// </summary>
    public static class NetProtocol
    {
        /// <summary>Bump whenever the wire format or a rule changes in a way an
        /// older build couldn't follow (new command/event/state the guest must
        /// understand). Content changes are caught by the hash on their own.</summary>
        public const int Version = 22;   // 22: the board has 4 lanes, and spells can move their target (SpellCardDefinition.MoveTarget: PlayCardCommand's lane/slot is where it goes), the event phase can wait on free packs (Bountiful: ResolvePackCommand / SelectPackCardsCommand and ShopDeadlineUtc work there too), BoostPackOdds bends pack odds (Lucky); 21: rules only: the AfterCombat trigger replaces StartOfTurn, armour reduces all damage, lifesteal heals the hero, card removal starts at 25 gold (the guest's shop shows that price itself); 20: equipped arts and hero skins (PlayerLook on Player, RoomSeat, JoinRequestMessage, RoomHeroMessage and StartGameCommand.Looks); 19: Assassin set (restless/spoils/recoil/inspire/darkpact/lifebound/enrage/bleed/frenzy: new CardInstance bonus fields, Player.HealthLosses, CardMovedEvent now emitted), sacrifice spells (PlayCardCommand.SacrificeCardInstanceId), summon-in-each-lane spells; 18: gzipped messages, command Seq/AckSeq, EndPhaseCommand names its slot, no seed on the wire, packs in the fingerprint; 17: cost-changing abilities (spellcheapen/spelltax/spellfocus: CardInstance.HandDiscount + SpellAuraApplied, CardCostChangedEvent, OnSpellCastInHand / ReduceCost / IncreaseEnemySpellCost / ReduceFriendlySpellCost); 16: simultaneous online draft (StartGameCommand.SimultaneousDraft, GameState.SimultaneousDraft), overkill chains front → back → hero (OverkillSpilledEvent), a shared draw step at the top of each stretch, Rare+ draft offers; 15: rerolls are per shop slot (PackStockEntry.RerollsLeft, ShopSlot.Rerolls, Player.ShopRerollBonus replacing Player.ShopRerolls); 14: shop v2 (packs-only shop rolled from authored ShopSlots; BuyPackCommand.SlotIndex, RerollShopSlotCommand, ShopSlotRerolledEvent; BuyCardCommand/CardBoughtEvent and Player.ShopOffers gone); 13: packs v2 (PackContentWarningEvent, Player.PackBuyLimitBonus); 12: dodge (CardDodgedEvent); 11: renaming in the room (RoomNameMessage);3: hand choices + bulk; 4: put-on-bottom; 5: pack selection survives the shop timer; 6: tutor + life cost, neutral cards; 7: post-combat choice wait + 15 s choice timer; 8: CardAttackedEvent + spell id on SpellCastEvent (animations), choices before the block's draws; 9: spells shuffle cards into the enemy deck (Overfill); 10: the room (seats/ready/chat/rematch), heartbeats, rejoin tokens, host clock stamps, Bye; draws + start-of-turn on each player's first slot

        // Authored fields only: the computed ones (PackDefinition.GoldCost) walk the
        // whole card catalog, and follow from what is hashed already.
        private static readonly JsonSerializerSettings PackSettings = new JsonSerializerSettings
        {
            ContractResolver = new FieldsOnlyResolver(),
            Culture = System.Globalization.CultureInfo.InvariantCulture,
        };

        private class FieldsOnlyResolver : DefaultContractResolver
        {
            protected override IList<JsonProperty> CreateProperties(System.Type type, MemberSerialization mode) =>
                base.CreateProperties(type, mode).Where(p => p.Writable)
                    .OrderBy(p => p.PropertyName, System.StringComparer.Ordinal).ToList();
        }

        public static string Fingerprint(IEnumerable<CardDefinition> cards)
        {
            var sb = new StringBuilder();
            sb.Append("v").Append(Version).Append('|');

            foreach (var c in (cards ?? Enumerable.Empty<CardDefinition>())
                         .Where(c => c != null).OrderBy(c => c.CardId, System.StringComparer.Ordinal))
            {
                sb.Append(c.CardId).Append(':').Append(c is SpellCardDefinition ? "S" : "G")
                  .Append(c.EnergyCost).Append(',').Append(c.GoldCost).Append(',').Append((int)c.Rarity);
                if (c is GuyCardDefinition g)
                {
                    sb.Append(',').Append(g.BaseAttack).Append('/').Append(g.BaseHealth).Append(',').Append(g.KillRewardGold);
                    if (g.Abilities != null)
                        foreach (var a in g.Abilities) if (a != null) sb.Append(',').Append(a.Id).Append('x').Append(a.X);
                }
                if (c is SpellCardDefinition s)
                    sb.Append(",S").Append((int)s.Target).Append(',').Append(s.DamageAmount).Append(',').Append(s.HealAmount)
                      .Append(',').Append(s.BuffAttack).Append('/').Append(s.BuffHealth).Append(',').Append(s.DrawCount)
                      .Append(',').Append(s.TutorCount).Append(',').Append(s.LifeCost).Append(',').Append(s.GrantAbilityId)
                      .Append(',').Append(s.EnemyDeckCardId).Append('x').Append(s.EnemyDeckCardCount)
                      .Append(",D").Append(s.Destroy ? 1 : 0).Append('<').Append(s.DestroyStatLimit)
                      .Append(",K").Append(s.SacrificeGuy ? 1 : 0).Append(",L").Append(s.SummonEachLaneCardId)
                      .Append(",M").Append(s.MoveTarget ? 1 : 0);
                if (c.Archetypes != null) sb.Append(',').Append(string.Join("+", c.Archetypes));
                // The match mode changes which heroes an archetype list reaches, so two
                // builds that disagree about it disagree about the card pools.
                sb.Append('/').Append((int)c.ArchetypeMatch);
                if (c.Tags != null) sb.Append(',').Append(string.Join("+", c.Tags));
                sb.Append(';');
            }

            foreach (var a in AbilityRuntime.Database.All.OrderBy(a => a.AbilityId, System.StringComparer.Ordinal))
                sb.Append(a.AbilityId).Append(':').Append(a.Trigger).Append(a.Effect).Append(a.Target)
                  .Append(a.StatusId).Append(a.CardId).Append(';');

            foreach (var h in HeroRuntime.Database.All.OrderBy(h => h.HeroId, System.StringComparer.Ordinal))
                sb.Append(h.HeroId).Append(':').Append(string.Join("+", h.Archetypes)).Append(';');

            // Augments: the host applies its own, the guest names and describes them from its own file.
            foreach (var a in AugmentCatalogRuntime.Pool.OrderBy(a => a.AugmentId, System.StringComparer.Ordinal))
            {
                sb.Append(a.AugmentId).Append(':').Append((int)a.Rarity);
                if (a.Abilities != null)
                    foreach (var r in a.Abilities) if (r != null) sb.Append(',').Append(r.Id).Append('x').Append(r.X);
                sb.Append(';');
            }

            // Packs and the shop lineup: the guest names, describes and prices them itself.
            sb.Append(JsonConvert.SerializeObject(new object[] { PackCatalog.All, PackCatalog.ShopSlots }, PackSettings));

            // FNV-1a 64 — stable across machines and runtimes (string.GetHashCode is not).
            ulong hash = 14695981039346656037UL;
            foreach (byte b in Encoding.UTF8.GetBytes(sb.ToString()))
            {
                hash ^= b;
                hash *= 1099511628211UL;
            }
            return $"v{Version}-{hash:x16}";
        }
    }
}
