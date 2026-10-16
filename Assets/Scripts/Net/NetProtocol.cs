using System.Collections.Generic;
using System.Linq;
using System.Text;
using Game.Cards;
using Game.Core.Abilities;
using Game.Core.Heroes;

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
    /// ability's rules, and every hero's archetypes — anything that, if it
    /// differed, would make the two screens disagree.
    /// </summary>
    public static class NetProtocol
    {
        /// <summary>Bump whenever the wire format or a rule changes in a way an
        /// older build couldn't follow (new command/event/state the guest must
        /// understand). Content changes are caught by the hash on their own.</summary>
        public const int Version = 9;   // 3: hand choices + bulk; 4: put-on-bottom; 5: pack selection survives the shop timer; 6: tutor + life cost, neutral cards; 7: post-combat choice wait + 15 s choice timer; 8: CardAttackedEvent + spell id on SpellCastEvent (animations), choices before the block's draws; 9: spells shuffle cards into the enemy deck (Overfill)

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
                      .Append(',').Append(s.EnemyDeckCardId).Append('x').Append(s.EnemyDeckCardCount);
                if (c.Archetypes != null) sb.Append(',').Append(string.Join("+", c.Archetypes));
                if (c.Tags != null) sb.Append(',').Append(string.Join("+", c.Tags));
                sb.Append(';');
            }

            foreach (var a in AbilityRuntime.Database.All.OrderBy(a => a.AbilityId, System.StringComparer.Ordinal))
                sb.Append(a.AbilityId).Append(':').Append(a.Trigger).Append(a.Effect).Append(a.Target)
                  .Append(a.StatusId).Append(a.CardId).Append(';');

            foreach (var h in HeroRuntime.Database.All.OrderBy(h => h.HeroId, System.StringComparer.Ordinal))
                sb.Append(h.HeroId).Append(':').Append(string.Join("+", h.Archetypes)).Append(';');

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
