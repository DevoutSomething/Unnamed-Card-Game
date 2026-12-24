using System;
using System.Collections.Generic;
using Game.Cards;
using Game.Core.Augments;
using Game.Core.Abilities;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Heroes;
using Game.Core.Lanes;
using Game.Core.MatchEvents;
using Game.Core.Packs;
using Game.Core.State;

namespace Game.Core.Server
{
    public static partial class CommandResolver
    {
        private const int StartingHandSize = 4;
        private const int StartingEnergyCap = 1;
        private const int EnergyCapGrowthPerBlock = 1;
        private const int CardsDrawnPerTurn = 1;   // per player, in the draw step at the top of each stretch (see DrawStep)
        private const int DeckSize = 10;
        private const int MaxStarterSpells = 3;   // cap on spells in a random starter deck
        /// <summary>Cards a hand can hold; draws and conjures past it are lost.
        /// Public so the hand's fan layout (BoardView) is built around it.</summary>
        public const int MaxHandSize = 9;
        /// <summary>The purse each player is dealt at match start. Lives here
        /// with the other match knobs rather than in the Player ctor, so a Player
        /// built for a test starts broke. Easily changeable.</summary>
        private const int StartingGold = 100;

        /// <summary>Gold both players collect every energy block — i.e. after each
        /// combat, TWICE a rotation, on the same beat the energy cap grows. Before
        /// this existed every coin after the opening purse came from kill bounties,
        /// so a player losing on board earned nothing and could never buy back in.
        /// Ramps with the rotation so early shops stay tight while late ones can
        /// reach a pack. Both easily changeable.</summary>
        private const int GoldIncomeBase = 50;
        private const int GoldIncomeRampPerRotation = 20;

        /// <summary>What each player collects at every energy block of the given
        /// rotation — paid twice a rotation, so a rotation is worth double this.
        /// Public so tests (and any UI showing the next payout) read the schedule
        /// instead of copying the formula.</summary>
        public static int RoundIncomeFor(int rotationIndex) =>
            GoldIncomeBase + GoldIncomeRampPerRotation * rotationIndex;

        /// <summary>What removing a card in the shop costs: 25, then 30, 35... for
        /// each further one the same visit; the next visit starts at 25 again. Both
        /// easily changeable.</summary>
        private const int ShopRemoveBaseCost = 25;
        private const int ShopRemoveCostIncrement = 5;
        /// <summary>How long a shop visit lasts, from when the screen actually
        /// opens (after the reveal pause). Public so tests and UI read the real
        /// number rather than copying it. Easily changeable.</summary>
        public const int ShopTimeLimitSeconds = 60;

        /// <summary>How long both players have to go through an event's free pack
        /// (Bountiful), counted the same way. Easily changeable.</summary>
        public const int EventPackTimeLimitSeconds = 60;

        /// <summary>The pause after the rotation's last combat before a shop or
        /// augment screen opens, so its results can be seen. Easily changeable.</summary>
        private const double InterludeRevealDelaySeconds = 3;

        /// <summary>The beat between a combat and the turn it hands on to, so a
        /// new turn reads as one. Easily changeable.</summary>
        private const double NewTurnDelaySeconds = 2;

        // Keep-4-cut-4 opening ceremony. Offer count = keeps + cuts, so a full
        // run spends both budgets exactly. All easily changeable.
        private const int DraftOfferCount = 8;
        private const int DraftKeepCount = 4;
        private const int DraftCutCount = 4;
        private const int DraftTimeLimitSeconds = 60; // per player (hot-seat), shared (online)

        // Draft offer rarities — relative weights, Rare at minimum: a 0 is NEVER
        // offered (see CardPoolRoller.RollOne). A rarity the hero has no cards of
        // is dropped and the rest renormalized. Easily changeable.
        private const int DraftCommonWeight = 0;
        private const int DraftRareWeight = 75;
        private const int DraftEpicWeight = 15;
        private const int DraftMythicWeight = 10;
        private const int DraftLegendaryWeight = 0;
        private static readonly int[] DraftRarityWeights =
            { DraftCommonWeight, DraftRareWeight, DraftEpicWeight, DraftMythicWeight, DraftLegendaryWeight };

        /// <summary>How many lanes start the match with a lane effect. The rest
        /// stay plain. Bump this to see more lane types per game.</summary>
        private const int SpecialLanesAtStart = 2;


        public static List<GameEvent> Resolve(GameState state, Command cmd)
        {
            var events = new List<GameEvent>();

            if (state.IsGameOver)
            {
                events.Add(new CommandRejectedEvent(cmd, "game is over"));
                return events;
            }

            switch (cmd)
            {
                case StartGameCommand s: HandleStartGame(state, s, events); break;
                case PlayCardCommand p:  HandlePlayCard(state, p, events);  break;
                case EndPhaseCommand e:  HandleEndPhase(state, e, events);  break;
                case RerollShopSlotCommand rr:      HandleRerollShopSlot(state, rr, events);      break;
                case RemoveCardFromDeckCommand rem: HandleRemoveCardFromDeck(state, rem, events);  break;
                case EndShopCommand es:             HandleEndShop(state, es, events);              break;
                case ForceEndShopCommand fe:        HandleForceEndShop(state, fe, events);         break;
                case BuyPackCommand bp:             HandleBuyPack(state, bp, events);              break;
                case ResolvePackCommand rp:         HandleResolvePack(state, rp, events);          break;
                case SelectPackCardsCommand sp:     HandleSelectPackCards(state, sp, events);      break;
                case DevCommand dev:                HandleDev(state, dev, events);                 break;
                case ChooseHandCardCommand ch:      HandleChooseHandCard(state, ch, events);       break;
                case ChooseTutorCardCommand ct:     HandleChooseTutorCard(state, ct, events);      break;
                case ChooseEnemySlotCommand ce:     HandleChooseEnemySlot(state, ce, events);      break;
                case ForceEndHandChoicesCommand:    HandleForceEndHandChoices(state, events);      break;
                case SelectAugmentCommand sa:       HandleSelectAugment(state, sa, events);        break;
                case ForceEndAugmentCommand fa:     HandleForceEndAugment(state, fa, events);      break;
                case KeepDraftCardCommand kd:       HandleKeepDraftCard(state, kd, events);        break;
                case CutDraftCardCommand cd:        HandleCutDraftCard(state, cd, events);         break;
                case ForceEndDraftCommand fd:       HandleForceEndDraft(state, fd, events);        break;
                default:
                    events.Add(new CommandRejectedEvent(cmd, "unknown command type"));
                    break;
            }

            ApplyContinuousEffects(state, events);
            // The last post-combat choice just got made (or trimmed away): on to the next turn.
            if (state.AwaitingChoicesAfterCombat && !AnyHandChoiceOwed(state) && !state.IsGameOver)
            {
                FinishCombatStep(state, events);
                ApplyContinuousEffects(state, events);
            }
            // Life paid outside a fight (Blood Price, an after-combat payment) can
            // end the match too, and nothing on that path announces it.
            if (state.IsGameOver && !events.Exists(e => e is GameEndedEvent))
                CombatResolver.CheckGameEnd(state, events);
            return events;
        }

        /// <summary>How long a player has to make owed hand choices before they're
        /// made at random (ForceEndHandChoicesCommand). Easily changeable.</summary>
        public const int HandChoiceTimeLimitSeconds = 15;

        private static bool AnyHandChoiceOwed(GameState state)
        {
            foreach (var p in state.Players)
                if (p.HasPendingHandChoice) return true;
            return false;
        }

        /// <summary>The end of a combat step, once every combat ability and the
        /// choices it caused have resolved: the new energy block (refill, cap
        /// growth, income, every "after each combat" effect), then on to the next
        /// slot — whose stretch opens with a draw — and if that's a turn, hold it
        /// back for the short "next turn" beat.</summary>
        private static void FinishCombatStep(GameState state, List<GameEvent> events)
        {
            state.AwaitingChoicesAfterCombat = false;
            StartNewEnergyBlock(state, events); // combat ends a block: refill + grow cap
            if (state.IsGameOver) return;       // an after-combat payment (bleed, darkpact) was lethal
            AdvanceSlot(state, events);
            // Landed straight on a turn (not a shop/augment, which have their own
            // pause): hold it back for a beat.
            if (state.CurrentSlotType == SlotType.Action)
                state.NewTurnStartsUtc = DateTime.UtcNow.AddSeconds(NewTurnDelaySeconds);
        }

        /// <summary>Owed hand choices whose time is up are made at random — so a
        /// player who walks away can't stall the match.</summary>
        private static void HandleForceEndHandChoices(GameState state, List<GameEvent> events)
        {
            foreach (var p in state.Players)
            {
                if (!p.HasPendingHandChoice || !p.HandChoiceDeadlineUtc.HasValue) continue;
                if (DateTime.UtcNow < p.HandChoiceDeadlineUtc.Value) continue;

                for (int guard = 0; p.HasPendingHandChoice && p.cardsInHand.Count > 0 && guard < 50; guard++)
                    ResolveOneHandChoice(p, state.Rng.Pick(p.cardsInHand), events);
                MutationHelper.TrimHandChoices(p);
                events.Add(new HandChoiceTimedOutEvent(p.Id));
            }
        }

        // ---------------------------------------------------------------
        // Continuous effects + hand choices
        // ---------------------------------------------------------------

        /// <summary>
        /// Runs after every command, so "always true" rules stay true whatever
        /// </summary>
        private static void ApplyContinuousEffects(GameState state, List<GameEvent> events)
        {
            // Board auras and "minus your health" stats (also kept live between
            // the lanes of a combat, see CombatResolver.Resolve).
            ContinuousStats.Sync(state, events);
            foreach (var player in state.Players)
            {
                var enemy = state.Players[1 - player.Id];
                int enemyDeck = enemy.Deck.Count;
                int enemyHand = enemy.cardsInHand.Count;
                foreach (var lane in state.Lanes)
                    foreach (var card in lane.SublaneOf(player.Id).Cards)
                        if (card.CurrentHealth > 0)
                        {
                            SyncDeckSizeBonus(card, enemyDeck, events);
                            SyncHandSizeBonus(card, enemyHand, events);
                        }
                int spellAura = SpellCostAura(state, player.Id);
                foreach (var card in player.cardsInHand)
                {
                    SyncDeckSizeBonus(card, enemyDeck, events);
                    SyncHandSizeBonus(card, enemyHand, events);
                    SyncSpellAura(card, FindDefinition(card.DefinitionId) is SpellCardDefinition ? spellAura : 0, events);
                }
                // Cost changes live in the hand only: a card that went back to the
                // deck (Trash, Entomb...) hands its aura and its discount back.
                foreach (var card in player.Deck)
                {
                    SyncSpellAura(card, 0, events);
                    if (card.HandDiscount > 0) ChangeCost(card, card.HandDiscount, events);
                    card.HandDiscount = 0;
                }

                MutationHelper.TrimHandChoices(player);
                // Nothing to search, or nowhere to put it: the tutor fizzles.
                if (player.Deck.Count == 0 || player.cardsInHand.Count >= MaxHandSize) player.PendingTutors = 0;
                // The enemy's side is full: nowhere left to drop the rubble.
                if (player.PendingEnemyPlacements.Count > 0 && !HasEmptySlot(state, enemy.Id))
                    player.PendingEnemyPlacements.Clear();
            }
        }

        /// <summary>Spite: +X attack per card in the enemy's hand. Attack only —
        /// the health line never moves, so a shrinking hand can't kill it.</summary>
        private static void SyncHandSizeBonus(CardInstance card, int enemyHand, List<GameEvent> events)
        {
            int per = AbilityRuntime.Sum(card, AbilityTrigger.Passive, AbilityEffect.AttackPerEnemyHandCard, AbilityTarget.Self);
            int want = per * enemyHand;
            int delta = want - card.HandSizeBonus;
            if (delta > 0) MutationHelper.ApplyStatModifier(card, delta, 0, events);
            else if (delta < 0) MutationHelper.RemoveStatModifier(card, -delta, 0, events);
            card.HandSizeBonus = want;
        }

        /// <summary>The board's net effect on this player's spells right now: the
        /// ENEMY's living guys' IncreaseEnemySpellCost (spelltax, Silence Imp) minus
        /// this player's own living guys' ReduceFriendlySpellCost (spellfocus,
        /// Arcane Familiar). Every copy counts, so both stack, and each ends the
        /// moment its guy dies. An Imp and a Familiar cancel out.</summary>
        private static int SpellCostAura(GameState state, int playerId)
        {
            int net = 0;
            foreach (var lane in state.Lanes)
            {
                foreach (var guy in lane.SublaneOf(1 - playerId).Cards)
                    if (guy.CurrentHealth > 0)
                        net += AbilityRuntime.Sum(guy, AbilityTrigger.Passive, AbilityEffect.IncreaseEnemySpellCost,
                                                  AbilityTarget.EnemyPlayer);
                foreach (var guy in lane.SublaneOf(playerId).Cards)
                    if (guy.CurrentHealth > 0)
                        net -= AbilityRuntime.Sum(guy, AbilityTrigger.Passive, AbilityEffect.ReduceFriendlySpellCost,
                                                  AbilityTarget.Owner);
            }
            return net;
        }

        /// <summary>
        /// Puts one card's cost at (its cost without any aura) + <paramref name="net"/>,
        /// never below 0. Recomputed from scratch each time — NOT by adding deltas —
        /// because the 0 floor makes deltas lossy: a 1-cost spell under -2 sits at
        /// 0, and when that aura leaves it must go back to exactly 1. SpellAuraApplied
        /// records what is actually baked in (may be negative), so the aura-free cost
        /// is always CurrentCost - SpellAuraApplied.
        /// </summary>
        private static void SyncSpellAura(CardInstance card, int net, List<GameEvent> events)
        {
            int withoutAura = card.CurrentCost - card.SpellAuraApplied;
            int want = Math.Max(0, withoutAura + net);
            int moved = want - card.CurrentCost;
            if (moved != 0)
            {
                card.CurrentCost = want;
                events.Add(new CardCostChangedEvent(card.InstanceId, card.OwnerId, card.CurrentCost, moved));
            }
            card.SpellAuraApplied = want - withoutAura;
        }

        /// <summary>Moves a card's cost by <paramref name="delta"/> (never below 0)
        /// and reports it. Returns how much it actually moved.</summary>
        private static int ChangeCost(CardInstance card, int delta, List<GameEvent> events)
        {
            int before = card.CurrentCost;
            card.CurrentCost = Math.Max(0, before + delta);
            int moved = card.CurrentCost - before;
            if (moved != 0)
                events.Add(new CardCostChangedEvent(card.InstanceId, card.OwnerId, card.CurrentCost, moved));
            return moved;
        }

        /// <summary>Spellbound Colossus: the caster just cast a spell, so every card
        /// in their hand with OnSpellCastInHand/ReduceCost gets X cheaper, floor 0.
        /// The amount actually taken off is remembered (HandDiscount) so a trip
        /// back to the deck can hand it back exactly.</summary>
        private static void ApplySpellCastDiscounts(Player caster, List<GameEvent> events)
        {
            foreach (var card in caster.cardsInHand)
            {
                int x = AbilityRuntime.Sum(card, AbilityTrigger.OnSpellCastInHand, AbilityEffect.ReduceCost,
                                           AbilityTarget.Self);
                if (x > 0) card.HandDiscount -= ChangeCost(card, -x, events);
            }
        }

        private static bool HasEmptySlot(GameState state, int playerId)
        {
            foreach (var lane in state.Lanes)
                if (lane.SublaneOf(playerId).HasEmptySlot) return true;
            return false;
        }

        private static void SyncDeckSizeBonus(CardInstance card, int enemyDeck, List<GameEvent> events)
        {
            int per = AbilityRuntime.Sum(card, AbilityTrigger.Passive, AbilityEffect.StatsPerEnemyDeckCard, AbilityTarget.Self);
            int want = per * enemyDeck;
            int delta = want - card.DeckSizeBonus;
            if (delta > 0) MutationHelper.ApplyStatModifier(card, delta, delta, events);
            else if (delta < 0) MutationHelper.RemoveStatModifier(card, -delta, -delta, events);
            card.DeckSizeBonus = want;
        }

        /// <summary>One owed hand choice, in order: discard if a discard is owed,
        /// else onto the top of the deck, else onto the bottom. Any time, any
        /// phase — it's the victim's call.</summary>
        private static void HandleChooseHandCard(GameState state, ChooseHandCardCommand cmd, List<GameEvent> events)
        {
            if (cmd.PlayerId < 0 || cmd.PlayerId >= state.Players.Length)
            {
                events.Add(new CommandRejectedEvent(cmd, "no such player"));
                return;
            }
            var player = state.Players[cmd.PlayerId];
            if (!player.HasPendingHandChoice)
            {
                events.Add(new CommandRejectedEvent(cmd, "you don't have a card to choose right now"));
                return;
            }
            var card = player.cardsInHand.Find(c => c.InstanceId == cmd.CardInstanceId);
            if (card == null)
            {
                events.Add(new CommandRejectedEvent(cmd, "that card isn't in your hand"));
                return;
            }

            ResolveOneHandChoice(player, card, events);
        }

        /// <summary>Applies the player's next owed choice to <paramref name="card"/>
        /// (from their hand) — shared by a real pick and the timeout's random one.</summary>
        private static void ResolveOneHandChoice(Player player, CardInstance card, List<GameEvent> events)
        {
            player.cardsInHand.Remove(card);
            switch (player.NextHandChoice)
            {
                case "discard":
                    player.PendingDiscards--;
                    events.Add(new CardDiscardedEvent(player.Id, card.InstanceId));
                    break;
                case "top":
                    player.PendingTopDecks--;
                    player.Deck.Insert(0, card);   // the top: the very next draw
                    events.Add(new CardPutOnTopOfDeckEvent(player.Id, card.InstanceId));
                    break;
                default:
                    player.PendingBottomDecks--;
                    player.Deck.Add(card);         // the bottom: drawn last
                    events.Add(new CardPutOnBottomOfDeckEvent(player.Id, card.InstanceId));
                    break;
            }
            if (!player.HasPendingHandChoice) player.HandChoiceDeadlineUtc = null;
        }

        /// <summary>One owed tutor pick: the card goes from the deck into the hand,
        /// then the deck is shuffled (so the search reveals nothing lasting).</summary>
        private static void HandleChooseTutorCard(GameState state, ChooseTutorCardCommand cmd, List<GameEvent> events)
        {
            if (cmd.PlayerId < 0 || cmd.PlayerId >= state.Players.Length)
            {
                events.Add(new CommandRejectedEvent(cmd, "no such player"));
                return;
            }
            var player = state.Players[cmd.PlayerId];
            if (player.PendingTutors <= 0)
            {
                events.Add(new CommandRejectedEvent(cmd, "you're not searching your deck right now"));
                return;
            }
            var card = player.Deck.Find(c => c.InstanceId == cmd.CardInstanceId);
            if (card == null)
            {
                events.Add(new CommandRejectedEvent(cmd, "that card isn't in your deck"));
                return;
            }

            player.Deck.Remove(card);
            player.cardsInHand.Add(card);
            player.PendingTutors--;
            state.Rng.Shuffle(player.Deck);
            events.Add(new CardTutoredEvent(player.Id, card.InstanceId));
        }

        /// <summary>One owed enemy-board placement (Rubble Master): a fresh copy of
        /// the owed card goes into the chosen EMPTY slot on the enemy's side. It
        /// belongs to the enemy from then on — it fights (or just sits) for them.
        /// It isn't "played", so no OnPlay abilities, lane effects or augment buffs.</summary>
        private static void HandleChooseEnemySlot(GameState state, ChooseEnemySlotCommand cmd, List<GameEvent> events)
        {
            if (cmd.PlayerId < 0 || cmd.PlayerId >= state.Players.Length)
            {
                events.Add(new CommandRejectedEvent(cmd, "no such player"));
                return;
            }
            var player = state.Players[cmd.PlayerId];
            if (player.PendingEnemyPlacements.Count == 0)
            {
                events.Add(new CommandRejectedEvent(cmd, "you have nothing to place on the enemy's board"));
                return;
            }
            if (cmd.LaneIndex < 0 || cmd.LaneIndex >= state.Lanes.Length)
            {
                events.Add(new CommandRejectedEvent(cmd, $"lane {cmd.LaneIndex} is out of range"));
                return;
            }
            var enemy = state.Players[1 - player.Id];
            var side = state.Lanes[cmd.LaneIndex].SublaneOf(enemy.Id);
            if (cmd.SlotIndex < 0 || side.ResolveSlot(cmd.SlotIndex) != cmd.SlotIndex)
            {
                events.Add(new CommandRejectedEvent(cmd, "pick an empty slot on the enemy's side"));
                return;
            }

            string cardId = player.PendingEnemyPlacements[0];
            player.PendingEnemyPlacements.RemoveAt(0);
            var def = FindDefinition(cardId);
            if (def == null || !CardFactory.TryCreate(state, def, enemy.Id, out var placed, out _)) return;

            side.Place(placed, cmd.SlotIndex);
            events.Add(new CardPlacedOnBoardEvent(enemy.Id, placed.InstanceId, cmd.LaneIndex, cmd.SlotIndex, player.Id));
        }

        /// <summary>OnPlay PlaceCardOnEnemyBoard abilities (Rubble Master): the
        /// player now owes X placements of the ability's CardId, made one at a time
        /// with ChooseEnemySlotCommand. Nothing is owed if the enemy's side is full.</summary>
        private static void QueueEnemyPlacements(
            GameState state, Player player, CardInstance source, List<GameEvent> events)
        {
            if (source?.Abilities == null || !HasEmptySlot(state, 1 - player.Id)) return;

            int before = player.PendingEnemyPlacements.Count;
            foreach (var ability in source.Abilities)
            {
                if (ability == null || !AbilityRuntime.Database.TryGet(ability.Id, out var abilityDef)) continue;
                if (abilityDef.Trigger != AbilityTrigger.OnPlay ||
                    abilityDef.Effect != AbilityEffect.PlaceCardOnEnemyBoard ||
                    FindDefinition(abilityDef.CardId) == null) continue;

                for (int i = 0; i < ability.X; i++)
                    player.PendingEnemyPlacements.Add(abilityDef.CardId);
            }
            if (player.PendingEnemyPlacements.Count > before)
                events.Add(new EnemyPlacementRequiredEvent(player.Id, player.PendingEnemyPlacements.Count));
        }

        /// <summary>Rejects a turn action while the player still owes a choice.</summary>
        private static bool RejectIfChoiceOwed(Player player, Command cmd, List<GameEvent> events)
        {
            if (!player.HasPendingChoice) return false;
            events.Add(new CommandRejectedEvent(cmd, player.NextHandChoice switch
            {
                "discard" => "choose a card from your hand to discard first",
                "top" => "choose a card from your hand to put on top of your deck first",
                "bottom" => "choose a card from your hand to put on the bottom of your deck first",
                _ when player.PendingTutors > 0 => "choose a card from your deck first",
                _ => "choose an empty slot on the enemy's side first",
            }));
            return true;
        }

        private static void HandleStartGame(GameState state, StartGameCommand cmd, List<GameEvent> events)
        {
            events.Add(new GameStartedEvent(state.Seed));
            state.TestMode = cmd.TestMode;
            state.SimultaneousDraft = cmd.SimultaneousDraft;

            if (!cmd.Draft)
            {
                // No opening ceremony: build, deal and begin turn 1 in one pass —
                // the original path, kept intact so its seeded rng order (and every
                // test that asserts against it) stays byte-for-byte unchanged.
                foreach (var player in state.Players)
                {
                    AssignHero(state, player, cmd);
                    BuildStarterDeck(state, player);
                    state.Rng.Shuffle(player.Deck);

                    player.EnergyPerTurn = StartingEnergyCap;
                    player.CurrentEnergy = player.EnergyPerTurn;
                    events.Add(new EnergyChangedEvent(player.Id, player.CurrentEnergy, player.EnergyPerTurn));

                    // Through GiveGold, not a bare assignment, so the opening purse
                    // emits a GoldGainedEvent like every other gold change.
                    MutationHelper.GiveGold(player, StartingGold, events);

                    for (int i = 0; i < StartingHandSize; i++)
                        DrawCard(state, player, events);
                }

                AssignRandomLaneTypes(state, events);
                state.SlotIndex = 0;
                state.RotationIndex = 0;
                EmitSlotChanged(state, events);   // P0's first turn begins here
                return;
            }

            // Keep-4-cut-4: build each base deck, then park in the draft. Shuffling,
            // the opening hand and turn 1 are deferred to FinishMatchStart, which
            // runs the instant the ceremony ends — so a card kept in the draft is in
            // the deck BEFORE it's shuffled and dealt, and can land in the first hand.
            foreach (var player in state.Players)
            {
                AssignHero(state, player, cmd);
                BuildStarterDeck(state, player);

                player.EnergyPerTurn = StartingEnergyCap;
                player.CurrentEnergy = player.EnergyPerTurn;
                events.Add(new EnergyChangedEvent(player.Id, player.CurrentEnergy, player.EnergyPerTurn));

                MutationHelper.GiveGold(player, StartingGold, events);   // emits, see above
            }

            state.SlotIndex = 0;
            state.RotationIndex = 0;
            EnterDraftPhase(state, events);
        }

        /// <summary>Sets the player's hero from the command and snapshots the hero's
        /// archetypes onto the player (so the shop, roller and draft read a local
        /// field, not the hero registry). No rng — safe in either start path without
        /// disturbing seeded outcomes.</summary>
        private static void AssignHero(GameState state, Player player, StartGameCommand cmd)
        {
            if (cmd.HeroIds != null && player.Id >= 0 && player.Id < cmd.HeroIds.Length)
                player.HeroId = cmd.HeroIds[player.Id];
            player.Look = PlayerLook.Clean(cmd.Looks != null && player.Id >= 0 && player.Id < cmd.Looks.Length
                ? cmd.Looks[player.Id] : null);

            player.Archetypes.Clear();
            if (!string.IsNullOrEmpty(player.HeroId) &&
                HeroRuntime.Database.TryGet(player.HeroId, out var heroClass) &&
                heroClass.Archetypes != null)
                player.Archetypes.AddRange(heroClass.Archetypes);
        }

        /// <summary>Deals both decks (any kept draft cards already folded in), draws
        /// the opening hands, seeds the board and starts turn 1. The shared tail of
        /// match setup: run inline when there's no draft, or once the ceremony ends.</summary>
        private static void FinishMatchStart(GameState state, List<GameEvent> events)
        {
            foreach (var player in state.Players)
            {
                state.Rng.Shuffle(player.Deck);
                for (int i = 0; i < StartingHandSize; i++)
                    DrawCard(state, player, events);
            }

            AssignRandomLaneTypes(state, events);
            // SlotIndex/RotationIndex were set to 0 before the draft; InDraft is now
            // false, so CurrentSlotType reads the opening Action slot again.
            EmitSlotChanged(state, events);   // P0's first turn begins here
        }

        /// <summary>
        /// Deals lane effects onto random lanes at match start — distinct types,
        /// drawn from state.Rng so one seed reproduces the whole board.
        ///
        /// Runs AFTER decks are built and dealt deliberately: consuming rng
        /// earlier would shift every existing seed's shuffle.
        /// </summary>
        private static void AssignRandomLaneTypes(GameState state, List<GameEvent> events)
        {
            if (state.Lanes.Length == 0) return;

            var laneIndices = new List<int>();
            for (int i = 0; i < state.Lanes.Length; i++) laneIndices.Add(i);

            var chosenLanes = state.Rng.PickN(laneIndices, SpecialLanesAtStart);
            var definitions = LaneCatalog.PickDistinct(state.Rng, chosenLanes.Count);

            for (int i = 0; i < chosenLanes.Count && i < definitions.Count; i++)
            {
                ApplyLaneTypeTo(state.Lanes[chosenLanes[i]], definitions[i], events);
            }
        }

        /// <summary>
        /// Gives a lane its effect, and applies any stat modifier to the guys
        /// already standing there. That last part is a no-op on the empty
        /// opening board, but it's what makes this correct for the eventual
        /// event-card path — public precisely because that's the entry point an
        /// event card (or a guy that terraforms a lane) will call.
        /// </summary>
        public static void ApplyLaneTypeTo(Lane lane, LaneDefinition def, List<GameEvent> events)
        {
            if (lane == null || def == null) return;

            lane.LaneTypeId = def.Id;
            events.Add(new LaneAssignedEvent(lane.Position, def.Id));

            if (!def.HasStatModifier) return;

            foreach (var sublane in new[] { lane.P1, lane.P2 })
                foreach (var card in sublane.Slots)
                    if (card != null && card.CurrentHealth > 0)
                        MutationHelper.ApplyStatModifier(card, def.AttackModifier, def.HealthModifier, events);

            CombatResolver.ClearDeadInLane(lane, events);
        }

        /// <summary>
        /// Strips a lane back to plain — the undo of ApplyLaneTypeTo, used when
        /// lanes are re-dealt mid-match. Its stat modifier comes back off the guys
        /// standing there (each of them picked it up exactly once: on entry, or
        /// when the lane gained its type). See MutationHelper.RemoveStatModifier
        /// for why losing a health bonus can never kill a hurt guy.
        /// </summary>
        public static void ClearLaneType(Lane lane, List<GameEvent> events)
        {
            if (lane == null || string.IsNullOrEmpty(lane.LaneTypeId)) return;

            var def = LaneCatalog.Get(lane.LaneTypeId);
            lane.LaneTypeId = null;
            events.Add(new LaneAssignedEvent(lane.Position, null));   // null = plain lane

            if (def == null || !def.HasStatModifier) return;

            foreach (var sublane in new[] { lane.P1, lane.P2 })
                foreach (var card in sublane.Slots)
                    if (card != null && card.CurrentHealth > 0)
                        MutationHelper.RemoveStatModifier(card, def.AttackModifier, def.HealthModifier, events);
        }

        /// <summary>
        /// DeckSize random guys from the configured card pool (seeded via
        /// state.Rng, so the same seed always deals the same decks). Without a
        /// configured catalog — logic tests, headless tools — falls back to the
        /// stat-line-only vanilla deck below.
        /// </summary>
        private static void BuildStarterDeck(GameState state, Player player)
        {
            // A picked hero with an authored base deck deals exactly that deck
            // (see HeroDefinition.BaseDeck). Falls through to the old behavior
            // for players who picked no hero or a hero whose deck is unauthored.
            if (!string.IsNullOrEmpty(player.HeroId) &&
                HeroRuntime.Database.TryGet(player.HeroId, out var hero) &&
                hero.BaseDeck != null && hero.BaseDeck.Count > 0)
            {
                BuildHeroBaseDeck(state, player, hero);
                return;
            }

            // No configured catalog (logic tests, headless tools): the vanilla
            // stat-line deck, as this method's summary has always claimed.
            // Without this the pool is empty and every player starts with no
            // deck and no hand at all.
            if (!CardCatalogRuntime.IsConfigured)
            {
                BuildTestDeck(state, player);
                return;
            }

            // Starter decks deal "basic commons" only (game_plan) — rarer cards
            // will come from the shop/rewards once those exist. Restricted to
            // the hero's own pool: a random deck used to be dealt from the whole
            // catalog, which is how a Blood Mage could open the match holding Tank
            // cards it could never be offered anywhere else.
            var guys = new List<CardDefinition>();
            var spells = new List<CardDefinition>();
            foreach (var def in CardCatalogRuntime.Pool)
            {
                if (def.IsToken) continue;
                if (CardPoolRoller.HasPool(player) && !CardPoolRoller.IsInPool(def, player)) continue;
                (def is SpellCardDefinition ? spells : guys).Add(def);
            }

            // Last resort, the same shape as RollFallbackDraftOffers: a hero whose
            // pool is empty still needs a deck, and an empty one reads as the match
            // failing to start rather than as a content gap. Every authored hero has
            // a double-figure pool, so this is for an unfinished catalog only.
            if (guys.Count == 0 && spells.Count == 0)
                foreach (var def in CardCatalogRuntime.Pool)
                {
                    if (def.IsToken) continue;
                    (def is SpellCardDefinition ? spells : guys).Add(def);
                }

            // Up to MaxStarterSpells different random spells, so spell turns
            // usually have something to cast without crowding out the guys;
            // the rest of the deck is guys.
            foreach (var def in state.Rng.PickN(spells, MaxStarterSpells))
            {
                if (CardFactory.TryCreate(state, def, player.Id, out var spell, out _))
                    player.Deck.Add(spell);
            }

            int remaining = Math.Max(0, DeckSize - player.Deck.Count);
            foreach (var def in state.Rng.PickN(guys, remaining))
            {
                if (CardFactory.TryCreate(state, def, player.Id, out var card, out _))
                    player.Deck.Add(card);
            }
        }

        /// <summary>
        /// Builds a deck from a hero's authored base deck: each (cardId, quantity)
        /// entry becomes that many fresh instances. Card ids missing from the
        /// catalog are skipped rather than crashing the match.
        /// </summary>
        private static void BuildHeroBaseDeck(GameState state, Player player, HeroDefinition hero)
        {
            foreach (var (cardId, quantity) in hero.BaseDeck)
            {
                var def = FindDefinition(cardId);
                if (def == null) continue;
                for (int i = 0; i < quantity; i++)
                    if (CardFactory.TryCreate(state, def, player.Id, out var card, out _))
                        player.Deck.Add(card);
            }
        }

        private static void BuildTestDeck(GameState state, Player player)
        {
            for (int i = 0; i < DeckSize; i++)
            {
                int cost = (i % 3) + 1;
                player.Deck.Add(new CardInstance
                {
                    InstanceId = state.NextCardInstanceId++,
                    DefinitionId = $"vanilla_{cost}",
                    OwnerId = player.Id,
                    CurrentAttack = cost + 1,
                    CurrentHealth = cost + 1,
                    MaxHealth = cost + 1,
                    CurrentCost = cost,
                    KillRewardGold = 1,
                });
            }
        }

        private static void HandlePlayCard(GameState state, PlayCardCommand cmd, List<GameEvent> events)
        {
            if (state.CurrentSlotType != SlotType.Action || state.ActivePlayerId != cmd.PlayerId)
            {
                events.Add(new CommandRejectedEvent(cmd, "not your action slot"));
                return;
            }

            var player = state.Players[cmd.PlayerId];
            if (RejectIfChoiceOwed(player, cmd, events)) return;
            var card = player.cardsInHand.Find(c => c.InstanceId == cmd.CardInstanceId);
            if (card == null)
            {
                events.Add(new CommandRejectedEvent(cmd, "card not in your hand"));
                return;
            }

            // Each action slot takes exactly one kind of card: your main slot is
            // for guys, your bonus ("spell") slot is for spells. Never both.
            bool isGuy = IsGuyCard(card);
            if (isGuy && !state.IsMainActionSlot)
            {
                events.Add(new CommandRejectedEvent(cmd, "guys can only be played on your first action slot each cycle — this is a spell turn"));
                return;
            }
            if (!isGuy && state.IsMainActionSlot)
            {
                events.Add(new CommandRejectedEvent(cmd, "spells can only be cast on your spell turn — this is your main slot, for guys"));
                return;
            }

            if (card.CurrentCost > player.CurrentEnergy)
            {
                events.Add(new CommandRejectedEvent(cmd, $"not enough energy (have {player.CurrentEnergy}, need {card.CurrentCost})"));
                return;
            }

            if (!isGuy)
            {
                CastSpell(state, cmd, player, card, events);
                return;
            }

            // CardZones owns placement (lane bounds, slot resolution, the
            // CardPlayedEvent). Buffer its events so the energy payment is
            // still emitted before CardPlayed.
            var placement = new List<GameEvent>();
            if (!CardZones.TryPlaceInLane(state, card, cmd.LaneIndex, cmd.SlotIndex, placement, out string error))
            {
                events.Add(new CommandRejectedEvent(cmd, error));
                return;
            }

            player.CurrentEnergy -= card.CurrentCost;
            events.Add(new EnergyChangedEvent(player.Id, player.CurrentEnergy, player.EnergyPerTurn));

            player.cardsInHand.Remove(card);
            events.AddRange(placement);

            // "Your guys get +X/+X" has to reach guys played AFTER the augment
            // was taken, not just the ones standing when it was picked.
            if (isGuy)
            {
                int augmentBuff = AugmentRuntime.Sum(
                    player, AbilityTrigger.Passive, AbilityEffect.BuffStats, AbilityTarget.OwnedGuys);
                if (augmentBuff > 0)
                {
                    MutationHelper.ApplyStatModifier(card, augmentBuff, augmentBuff, events);
                }
            }

            // Lane effects hit the guy that just arrived. Guys only: a spell has
            // no stat line to modify, and "play a guy here" means a guy.
            var laneDef = LaneCatalog.Get(state.Lanes[cmd.LaneIndex].LaneTypeId);
            if (laneDef != null && isGuy && laneDef.HasStatModifier)
            {
                MutationHelper.ApplyStatModifier(
                    card, laneDef.AttackModifier, laneDef.HealthModifier, events);
                // A 1-health guy walking into a -1/-1 lane dies on arrival
                // rather than loitering at 0 health until the next combat.
                CombatResolver.ClearDeadInLane(state.Lanes[cmd.LaneIndex], events);
            }

            // OnPlay abilities. Only card draw exists so far (Initiate).
            int draws = AbilityRuntime.Sum(
                card, AbilityTrigger.OnPlay, AbilityEffect.DrawCard, AbilityTarget.Owner);
            for (int i = 0; i < draws; i++)
            {
                DrawCard(state, player, events);
            }

            // Symmetric draw (shareddraw): both players draw X — the player who
            // played it first, then the enemy. Each draw respects its own hand cap.
            int sharedDraws = AbilityRuntime.Sum(
                card, AbilityTrigger.OnPlay, AbilityEffect.DrawCard, AbilityTarget.BothPlayers);
            if (sharedDraws > 0)
            {
                var enemy = state.Players[1 - player.Id];
                for (int i = 0; i < sharedDraws; i++) DrawCard(state, player, events);
                for (int i = 0; i < sharedDraws; i++) DrawCard(state, enemy, events);
            }

            // Blood Price: an additional cost paid on play — the owner loses X
            // health DIRECTLY (not as damage), so it never trips a "when the
            // player takes damage" reaction. See MutationHelper.LosePlayerHealth.
            int bloodPrice = AbilityRuntime.Sum(
                card, AbilityTrigger.OnPlay, AbilityEffect.LoseHealth, AbilityTarget.Owner);
            if (bloodPrice > 0)
            {
                MutationHelper.LosePlayerHealth(player, bloodPrice, events);
            }

            AddCardsToEnemyDeck(state, player, card, events);

            // "When played, put a Clutter on the enemy's side" — the player picks the slot next.
            QueueEnemyPlacements(state, player, card, events);

            // "When played, the enemy discards / puts back X cards of their choice."
            MutationHelper.QueueHandChoices(state, card, AbilityTrigger.OnPlay, events);

            if (laneDef != null && isGuy && laneDef.DrawOnGuyPlayed > 0)
            {
                events.Add(new LaneEffectTriggeredEvent(cmd.LaneIndex, laneDef.Id));
                for (int i = 0; i < laneDef.DrawOnGuyPlayed; i++)
                {
                    DrawCard(state, player, events);
                }
            }

            ApplyConjure(state, player, FindDefinition(card.DefinitionId), events);

            // "Whenever an opponent plays a guy" — last, once this guy has fully arrived.
            MoveRestlessGuys(state, 1 - player.Id, events);
        }

        // ---------------------------------------------------------------
        // Spells
        // ---------------------------------------------------------------

        /// <summary>
        /// Resolves a spell and consumes it: unlike a guy it never takes a lane
        /// slot, so there's no placement step and nothing is left on the board.
        /// The target is validated BEFORE any energy is spent, so a mis-aimed
        /// spell costs nothing and stays in hand.
        /// </summary>
        private static void CastSpell(
            GameState state, PlayCardCommand cmd, Player player, CardInstance card, List<GameEvent> events)
        {
            if (!(FindDefinition(card.DefinitionId) is SpellCardDefinition def))
            {
                events.Add(new CommandRejectedEvent(cmd, "that card has no spell definition"));
                return;
            }

            if (!TryResolveSpellTarget(state, cmd, player, def,
                                       out var targetCard, out var targetPlayer, out string targetError))
            {
                events.Add(new CommandRejectedEvent(cmd, targetError));
                return;
            }

            // Chosen up front, like the target, so a cast with nobody to
            // sacrifice costs nothing and stays in hand.
            CardInstance sacrifice = null;
            if (def.SacrificeGuy && !TryResolveSacrifice(state, cmd, player, targetCard,
                                                         out sacrifice, out string sacrificeError))
            {
                events.Add(new CommandRejectedEvent(cmd, sacrificeError));
                return;
            }

            // Likewise where a moved guy goes (Shadow Step).
            if (def.MovesTarget && !TryResolveMoveSlot(state, cmd, player, out string moveError))
            {
                events.Add(new CommandRejectedEvent(cmd, moveError));
                return;
            }

            player.CurrentEnergy -= card.CurrentCost;
            events.Add(new EnergyChangedEvent(player.Id, player.CurrentEnergy, player.EnergyPerTurn));

            player.cardsInHand.Remove(card);
            // Report the target the spell actually RESOLVED to, never the raw
            // command's: a spell is cast at whatever it was dropped on, so an
            // untargeted one (the tutor) still arrives with the card under the
            // pointer — and the client would draw a targeting line to it.
            events.Add(new SpellCastEvent(
                player.Id, card.InstanceId, targetCard?.InstanceId ?? -1, targetPlayer?.Id ?? -1, card.DefinitionId));

            // Spellbound Colossus: cards already in hand get cheaper. Before the
            // spell's own effects, so one it draws/tutors/conjures doesn't count it.
            ApplySpellCastDiscounts(player, events);

            // The sacrifice is a cost: the guy is gone before the spell does anything.
            // No fight killed it, so it pays the enemy no kill gold.
            if (sacrifice != null)
            {
                MutationHelper.DestroyCard(sacrifice, card.InstanceId);
                foreach (var lane in state.Lanes)
                    CombatResolver.ClearDeadInLane(lane, events);
            }

            if (def.DamageAmount > 0)
            {
                if (targetCard != null)
                {
                    // Direct, not combat, damage: a spell kill pays no bounty
                    // (game_plan: gold is for a guy killing a guy) and provokes
                    // no thorns. The guy's armour still takes its share.
                    MutationHelper.DealDirectDamage(targetCard, def.DamageAmount, card.InstanceId, events);
                }
                else if (targetPlayer != null)
                {
                    MutationHelper.DealCombatDamageToPlayer(targetPlayer, def.DamageAmount, events);
                }
            }

            // Destroy: the guy is simply gone — no damage, so armour, dodge and
            // health don't matter. The stat limit was checked with the target, so
            // a guy too big for it never got this far. The sweep below removes it.
            if (def.Destroy && targetCard != null)
            {
                MutationHelper.DestroyCard(targetCard, card.InstanceId);
            }

            if (def.HealAmount > 0 && targetCard != null)
            {
                MutationHelper.HealCard(targetCard, def.HealAmount, events);
            }

            if ((def.BuffAttack != 0 || def.BuffHealth != 0) && targetCard != null)
            {
                MutationHelper.ApplyStatModifier(targetCard, def.BuffAttack, def.BuffHealth, events);
            }

            if (def.GrantsAbility && targetCard != null)
            {
                MutationHelper.GrantAbility(targetCard, def.GrantAbilityId, def.GrantAbilityX, events);
            }

            // Overfill: junk shuffled into the enemy's deck, like a Clutter guy.
            if (def.AddsToEnemyDeck)
            {
                ShuffleIntoDeck(state, state.Players[1 - player.Id], def.EnemyDeckCardId, def.EnemyDeckCardCount, events);
            }

            // Shadow Step: the guy moves before the draw. The lane it lands in can
            // kill it (Withering); the card is still drawn.
            if (def.MovesTarget && targetCard != null)
            {
                MoveToSlot(state, targetCard, state.Lanes[cmd.LaneIndex], cmd.SlotIndex, events);
            }

            for (int i = 0; i < def.DrawCount; i++)
            {
                DrawCard(state, player, events);
            }

            // Life as an extra cost (Devil Tutor): a payment, not damage — same as
            // Blood Price, so it never trips a "when you take damage" reaction.
            if (def.LifeCost > 0)
            {
                MutationHelper.LosePlayerHealth(player, def.LifeCost, events);
            }

            // Tutor: the caster now picks cards out of their own deck (see
            // HandleChooseTutorCard). Nothing to search = nothing owed.
            if (def.TutorCount > 0 && player.Deck.Count > 0 && player.cardsInHand.Count < MaxHandSize)
            {
                player.PendingTutors += def.TutorCount;
                events.Add(new TutorRequiredEvent(player.Id, player.PendingTutors));
            }

            // Night of Knives: one fresh guy in each of the caster's lanes with room.
            if (!string.IsNullOrWhiteSpace(def.SummonEachLaneCardId))
            {
                SummonInEachLane(state, player, def.SummonEachLaneCardId, events);
            }

            ApplyConjure(state, player, def, events);

            // A spell can kill a guy outright, so sweep before anyone reads the
            // board again. Awards no kill gold, by ClearDeadInLane's contract.
            foreach (var lane in state.Lanes)
            {
                CombatResolver.ClearDeadInLane(lane, events);
            }

            CombatResolver.CheckGameEnd(state, events);   // burn to the face can win
        }

        /// <summary>
        /// Turns the command's raw target ids into the actual thing being hit,
        /// rejecting anything the spell isn't allowed to point at. Out params are
        /// mutually exclusive: at most one of them is non-null.
        /// </summary>
        private static bool TryResolveSpellTarget(
            GameState state, PlayCardCommand cmd, Player caster, SpellCardDefinition def,
            out CardInstance targetCard, out Player targetPlayer, out string error)
        {
            targetCard = null;
            targetPlayer = null;
            error = null;

            if (!def.NeedsTarget) return true;

            if (cmd.TargetPlayerId >= 0)
            {
                if (def.Target != SpellTarget.AnyCharacter)
                {
                    error = "this spell has to target a guy, not a hero";
                    return false;
                }
                if (cmd.TargetPlayerId >= state.Players.Length)
                {
                    error = $"no such player ({cmd.TargetPlayerId})";
                    return false;
                }
                targetPlayer = state.Players[cmd.TargetPlayerId];
                return true;
            }

            if (cmd.TargetCardInstanceId < 0)
            {
                error = "this spell needs a target";
                return false;
            }

            targetCard = state.FindCardInLanes(cmd.TargetCardInstanceId);
            if (targetCard == null || targetCard.CurrentHealth <= 0)
            {
                error = "target isn't a living guy on the board";
                return false;
            }

            if (!def.CanTargetGuyOf(targetCard.OwnerId, caster.Id))
            {
                error = "this spell can only target your own guys";
                targetCard = null;
                return false;
            }

            // A limited destroy can't be aimed at a guy too big for it — refused
            // here, before any energy is spent, so the card stays in hand.
            if (def.Destroy && !def.CanDestroy(targetCard))
            {
                error = $"too big — this can only destroy a guy with attack + health below {def.DestroyStatLimit}";
                targetCard = null;
                return false;
            }

            return true;
        }

        private static void HandleEndPhase(GameState state, EndPhaseCommand cmd, List<GameEvent> events)
        {
            if (state.CurrentSlotType != SlotType.Action || state.ActivePlayerId != cmd.PlayerId)
            {
                events.Add(new CommandRejectedEvent(cmd, "not your action slot"));
                return;
            }
            if ((cmd.SlotIndex >= 0 && cmd.SlotIndex != state.SlotIndex) ||
                (cmd.RotationIndex >= 0 && cmd.RotationIndex != state.RotationIndex))
            {
                events.Add(new CommandRejectedEvent(cmd, "that phase is already over"));
                return;
            }
            if (RejectIfChoiceOwed(state.Players[cmd.PlayerId], cmd, events)) return;

            AdvanceSlot(state, events);
        }

        // ---------------------------------------------------------------
        // Shop
        // ---------------------------------------------------------------

        /// <summary>
        /// Shared guard for every shop command: must be the Shop slot, and the
        /// player must not have already signaled EndShop this visit. Unlike
        /// HandlePlayCard/HandleEndPhase there's no single "active player" to
        /// check — Shop has no turn structure, both players act freely.
        /// </summary>
        private static bool TryShopGuard(GameState state, Command cmd, List<GameEvent> events, out Player player)
        {
            player = null;
            if (state.CurrentSlotType != SlotType.Shop)
            {
                events.Add(new CommandRejectedEvent(cmd, "not the shop phase"));
                return false;
            }

            player = state.Players[cmd.PlayerId];
            if (player.ShopReady)
            {
                events.Add(new CommandRejectedEvent(cmd, "already done shopping this visit"));
                return false;
            }

            return true;
        }

        /// <summary>Guard for the commands that act on an open pack: like the shop
        /// guard, but a pack an event handed out counts too.</summary>
        private static bool TryOpenPackGuard(GameState state, Command cmd, List<GameEvent> events, out Player player)
        {
            if (state.CurrentSlotType == SlotType.Event) player = state.Players[cmd.PlayerId];
            else if (!TryShopGuard(state, cmd, events, out player)) return false;

            if (player.OpenPack.Count > 0) return true;
            events.Add(new CommandRejectedEvent(cmd, "you don't have a pack open"));
            return false;
        }

        /// <summary>What this player's next card removal costs. Public so the shop's
        /// Remove buttons show the price that will really be charged.</summary>
        public static int NextRemoveCost(Player player) =>
            ShopRemoveBaseCost + ShopRemoveCostIncrement * player.ShopRemovalsThisVisit;

        /// <summary>
        /// Deletes a card from the player's DRAW PILE. Cards in hand and guys
        /// already deployed are out of reach — the shop edits the pile you draw
        /// from, nothing else. Membership is checked before any gold moves, so a
        /// bad id never charges.
        /// </summary>
        private static void HandleRemoveCardFromDeck(GameState state, RemoveCardFromDeckCommand cmd, List<GameEvent> events)
        {
            if (!TryShopGuard(state, cmd, events, out var player)) return;

            var card = player.Deck.Find(c => c.InstanceId == cmd.DeckCardInstanceId);
            if (card == null)
            {
                events.Add(new CommandRejectedEvent(cmd, "that card isn't in your draw pile"));
                return;
            }

            int cost = NextRemoveCost(player);
            if (!MutationHelper.TrySpendGold(player, cost, events))
            {
                events.Add(new CommandRejectedEvent(cmd, $"not enough gold (have {player.Gold}, need {cost})"));
                return;
            }

            player.Deck.Remove(card);
            player.ShopRemovalsThisVisit++;
            events.Add(new CardRemovedFromDeckEvent(player.Id, card.InstanceId, cost));
        }

        // ---------------------------------------------------------------
        // Augments
        // ---------------------------------------------------------------

        /// <summary>How many augments each player chooses between.</summary>
        private const int AugmentOfferCount = 3;

        /// <summary>How long the pick window stays open before one is chosen for
        /// you. Easily changeable.</summary>
        private const int AugmentTimeLimitSeconds = 30;

        /// <summary>
        /// A rotation ends in exactly ONE interlude — an augment pick, an event or
        /// a shop visit — cycling in the order Rotation.InterludeCycle gives
        /// (augment, shop, event, shop). All three slots sit in the rotation table;
        /// whichever isn't this rotation's turn passes straight through. The very
        /// first interlude of a match is an augment pick.
        /// </summary>
        private static bool IsInterludeRotation(GameState state, SlotType interlude) =>
            Rotation.InterludeFor(state.RotationIndex) == interlude;

        /// <summary>
        /// Starts a shop/augment phase's short pause: the phase is live from now,
        /// but clients hold its screen back until the returned time so the board —
        /// and what the combat that just ended did to it — stays readable for a
        /// moment. Callers count their timer from this time, not from now.
        /// </summary>
        private static DateTime BeginInterludePause(GameState state)
        {
            var opens = DateTime.UtcNow.AddSeconds(InterludeRevealDelaySeconds);
            state.InterludeOpensUtc = opens;
            return opens;
        }

        /// <summary>
        /// Rotation lands on Augment: deal each player their own set of choices
        /// from the augments they don't already own. A player with nothing left
        /// to be offered is auto-marked picked, so a fully-augmented match walks
        /// straight through the phase instead of deadlocking on it.
        /// </summary>
        private static void EnterAugmentPhase(GameState state, List<GameEvent> events)
        {
            if (!IsInterludeRotation(state, SlotType.Augment))
            {
                AdvanceSlot(state, events);   // this rotation's interlude is an event or the shop
                return;
            }

            state.AugmentDeadlineUtc = BeginInterludePause(state).AddSeconds(AugmentTimeLimitSeconds);

            foreach (var player in state.Players)
            {
                player.AugmentPicked = false;
                player.AugmentOffers.Clear();

                var candidates = new List<AugmentDefinition>();
                foreach (var def in AugmentCatalogRuntime.Pool)
                    if (!player.Augments.Contains(def.AugmentId)) candidates.Add(def);

                foreach (var def in state.Rng.PickN(candidates, AugmentOfferCount))
                    player.AugmentOffers.Add(def.AugmentId);

                if (player.AugmentOffers.Count == 0)
                {
                    player.AugmentPicked = true;   // nothing left to take
                    continue;
                }

                events.Add(new AugmentOfferedEvent(player.Id, player.AugmentOffers.ToArray()));
            }

            // Neither player had anything to choose: don't strand the rotation.
            if (state.Players[0].AugmentPicked && state.Players[1].AugmentPicked)
            {
                LeaveAugmentPhase(state);
                AdvanceSlot(state, events);
            }
        }

        private static void HandleSelectAugment(GameState state, SelectAugmentCommand cmd, List<GameEvent> events)
        {
            if (state.CurrentSlotType != SlotType.Augment)
            {
                events.Add(new CommandRejectedEvent(cmd, "not the augment phase"));
                return;
            }

            var player = state.Players[cmd.PlayerId];
            if (player.AugmentPicked)
            {
                events.Add(new CommandRejectedEvent(cmd, "you've already taken an augment this phase"));
                return;
            }

            if (!player.AugmentOffers.Contains(cmd.AugmentId))
            {
                events.Add(new CommandRejectedEvent(cmd, "that augment isn't one of your options"));
                return;
            }

            var def = AugmentCatalogRuntime.Get(cmd.AugmentId);
            if (def == null)
            {
                events.Add(new CommandRejectedEvent(cmd, $"unknown augment '{cmd.AugmentId}'"));
                return;
            }

            TakeAugment(state, player, def, events);

            if (state.Players[0].AugmentPicked && state.Players[1].AugmentPicked)
            {
                LeaveAugmentPhase(state);
                AdvanceSlot(state, events);
            }
        }

        /// <summary>
        /// Polled by clients while the augment timer runs; a no-op unless the
        /// window has actually closed by the resolver's OWN clock — safe to
        /// submit speculatively, repeatedly, from any client.
        ///
        /// On expiry it picks for whoever hasn't chosen, at random from their own
        /// offers, so an idle player still gets an augment rather than being
        /// skipped and falling behind.
        /// </summary>
        private static void HandleForceEndAugment(GameState state, ForceEndAugmentCommand cmd, List<GameEvent> events)
        {
            if (state.CurrentSlotType != SlotType.Augment) return;
            if (!state.AugmentDeadlineUtc.HasValue || DateTime.UtcNow < state.AugmentDeadlineUtc.Value) return;

            foreach (var player in state.Players)
            {
                if (player.AugmentPicked) continue;
                if (player.AugmentOffers.Count == 0) { player.AugmentPicked = true; continue; }

                var def = AugmentCatalogRuntime.Get(state.Rng.Pick(player.AugmentOffers));
                if (def == null) { player.AugmentPicked = true; continue; }

                TakeAugment(state, player, def, events);
            }

            LeaveAugmentPhase(state);
            AdvanceSlot(state, events);
        }

        /// <summary>Grants an augment and latches the player as done — shared by
        /// the deliberate pick and the timer's auto-pick so both take exactly the
        /// same path.</summary>
        private static void TakeAugment(
            GameState state, Player player, AugmentDefinition def, List<GameEvent> events)
        {
            player.Augments.Add(def.AugmentId);
            player.AugmentPicked = true;
            player.AugmentOffers.Clear();
            events.Add(new AugmentSelectedEvent(player.Id, def.AugmentId));

            ApplyAugmentOnTake(state, player, def, events);
        }

        private static void LeaveAugmentPhase(GameState state)
        {
            state.AugmentDeadlineUtc = null;
            state.InterludeOpensUtc = null;
            foreach (var player in state.Players) player.AugmentOffers.Clear();
        }

        /// <summary>
        /// The one-shot half of an augment, applied the moment it's taken. The
        /// ongoing half (extra draws and gold) is read live by the hooks in
        /// DrawStep and ApplyAfterCombatEffects, and the guy buff is re-applied to
        /// each guy played later — see AugmentRuntime's summary.
        /// </summary>
        private static void ApplyAugmentOnTake(
            GameState state, Player player, AugmentDefinition def, List<GameEvent> events)
        {
            // Extra energy is a permanent cap bump, so the player simply has a
            // bigger battery from now on — 4/4 where they had 3/3. Nothing in
            // the refill path has to know augments exist.
            int bonusEnergy = AugmentRuntime.SumOf(
                def, AbilityTrigger.Passive, AbilityEffect.GainEnergy, AbilityTarget.Owner);
            if (bonusEnergy > 0)
            {
                player.EnergyPerTurn += bonusEnergy;
                player.CurrentEnergy += bonusEnergy;   // usable immediately, not next refill
                events.Add(new EnergyChangedEvent(player.Id, player.CurrentEnergy, player.EnergyPerTurn));
            }

            // "Your guys get +X/+X" reaches the ones already deployed; guys
            // played later pick it up in HandlePlayCard.
            int guyBuff = AugmentRuntime.SumOf(
                def, AbilityTrigger.Passive, AbilityEffect.BuffStats, AbilityTarget.OwnedGuys);
            if (guyBuff > 0)
            {
                foreach (var lane in state.Lanes)
                    foreach (var card in lane.SublaneOf(player.Id).Cards)
                        if (card.CurrentHealth > 0)
                            MutationHelper.ApplyStatModifier(card, guyBuff, guyBuff, events);
            }
        }

        // ---------------------------------------------------------------
        // Match events
        // ---------------------------------------------------------------

        /// <summary>
        /// Rotation lands on Event: on an event rotation, roll one event from
        /// MatchEventCatalog and resolve it for both players on the spot, then
        /// carry straight on. Most events "just happen"; one that gave out a pack
        /// (Bountiful) parks here until both players are done with theirs, on the
        /// same timer and through the same pack commands as the shop.
        /// </summary>
        private static void EnterEventPhase(GameState state, List<GameEvent> events)
        {
            if (IsInterludeRotation(state, SlotType.Event))
            {
                var def = MatchEventCatalog.Pick(state.Rng);
                if (def != null) ResolveMatchEvent(state, def, events);
                if (AnyPackOpen(state))
                {
                    state.ShopDeadlineUtc = BeginInterludePause(state).AddSeconds(EventPackTimeLimitSeconds);
                    return;
                }
            }

            AdvanceSlot(state, events);
        }

        private static bool AnyPackOpen(GameState state) =>
            state.Players[0].OpenPack.Count > 0 || state.Players[1].OpenPack.Count > 0;

        /// <summary>
        /// Applies one match event to both players. Public for the same reason
        /// ApplyLaneTypeTo is: a future card that triggers an event calls this
        /// directly. Players are always handled P1 then P2, so a seed replays the
        /// same draws and lane deal.
        /// </summary>
        public static void ResolveMatchEvent(GameState state, MatchEventDefinition def, List<GameEvent> events)
        {
            if (def == null) return;

            events.Add(new EventTriggeredEvent(def.Id));

            // A bigger battery for the rest of the match, usable straight away —
            // the same bump the energy augment gives. Events resolve right after
            // a combat's refill, so this lands as a full 4/4 where it was 3/3.
            if (def.MaxEnergyGainedByEach > 0)
            {
                foreach (var player in state.Players)
                {
                    player.EnergyPerTurn += def.MaxEnergyGainedByEach;
                    player.CurrentEnergy += def.MaxEnergyGainedByEach;
                    events.Add(new EnergyChangedEvent(player.Id, player.CurrentEnergy, player.EnergyPerTurn));
                }
            }

            if (def.CardsDrawnByEach > 0)
            {
                foreach (var player in state.Players)
                    for (int i = 0; i < def.CardsDrawnByEach; i++)
                        DrawCard(state, player, events);
            }

            // Wipe the old effects first so a re-deal replaces them rather than
            // stacking on top, then deal exactly as match start does.
            if (def.RerollLanes)
            {
                foreach (var lane in state.Lanes)
                    ClearLaneType(lane, events);
                AssignRandomLaneTypes(state, events);
            }

            // Only in the event phase itself: that is the one place an event can
            // wait for the packs to be picked through (EnterEventPhase).
            if (!string.IsNullOrEmpty(def.FreePackForEach) && state.CurrentSlotType == SlotType.Event)
                foreach (var player in state.Players)
                    OpenFreePack(state, player, def.FreePackForEach, events);
        }

        /// <summary>Opens a pack for a player at no cost. A hero it has no cards
        /// for gets a warning instead, and simply has nothing to open.</summary>
        private static void OpenFreePack(GameState state, Player player, string packId, List<GameEvent> events)
        {
            var pack = PackCatalog.Get(packId);
            if (pack == null)
            {
                events.Add(new PackContentWarningEvent(player.Id, packId, $"unknown pack '{packId}'"));
                return;
            }
            DealOpenPack(state, player, PackRoller.Roll(state, player, pack), pack, 0, events);
        }

        private static void HandleEndShop(GameState state, EndShopCommand cmd, List<GameEvent> events)
        {
            if (!TryShopGuard(state, cmd, events, out var player)) return;

            if (player.OpenPack.Count > 0)
            {
                events.Add(new CommandRejectedEvent(cmd, "add or skip the cards in your open pack first"));
                return;
            }

            player.ShopReady = true;

            if (state.Players[0].ShopReady && state.Players[1].ShopReady)
            {
                LeaveShop(state, events);
                AdvanceSlot(state, events);
            }
        }

        /// <summary>
        /// Polled by clients every frame while the shop's timer is running
        /// (see GameController.Update); a no-op unless the deadline has
        /// actually passed by the resolver's OWN clock — safe to submit
        /// speculatively, repeatedly, from any/every client. Also ends an event
        /// whose packs weren't finished in time.
        /// </summary>
        private static void HandleForceEndShop(GameState state, ForceEndShopCommand cmd, List<GameEvent> events)
        {
            if (state.CurrentSlotType != SlotType.Shop && state.CurrentSlotType != SlotType.Event) return;
            if (!state.ShopDeadlineUtc.HasValue || DateTime.UtcNow < state.ShopDeadlineUtc.Value) return;

            foreach (var p in state.Players) p.ShopReady = true;
            LeaveShop(state, events);
            AdvanceSlot(state, events);
        }

        private static void LeaveShop(GameState state, List<GameEvent> events)
        {
            state.ShopDeadlineUtc = null;
            state.InterludeOpensUtc = null;
            foreach (var p in state.Players)
            {
                // The lineup belongs to the visit: it is rolled fresh on every
                // shop entry, so leaving it behind would only let a stale tile
                // be rendered by anything that looked at PackStock off-phase.
                p.PackStock.Clear();
                // A pack still open when the timer runs out is submitted as it
                // stands: the cards selected so far go into the deck (none
                // selected = none added), the rest are discarded.
                if (p.OpenPack.Count > 0)
                {
                    int kept = 0;
                    foreach (var card in p.OpenPack)
                        if (p.OpenPackSelected.Contains(card.InstanceId) &&
                            CardZones.TryAdd(state, card, CardZone.Deck, events, out _))
                            kept++;
                    events.Add(new PackResolvedEvent(p.Id, p.OpenPackId, kept));
                }
                p.OpenPack.Clear();
                p.OpenPackSelected.Clear();
                p.OpenPackId = null;
            }
        }

        /// <summary>The open pack's current selection, sent on every click, so a
        /// shop that times out mid-pick still adds what was picked (LeaveShop).
        /// Ids not in the open pack are dropped.</summary>
        private static void HandleSelectPackCards(GameState state, SelectPackCardsCommand cmd, List<GameEvent> events)
        {
            if (!TryOpenPackGuard(state, cmd, events, out var player)) return;
            player.OpenPackSelected.Clear();
            foreach (int id in cmd.CardInstanceIds ?? new int[0])
                if (player.OpenPack.Exists(c => c.InstanceId == id) && !player.OpenPackSelected.Contains(id))
                    player.OpenPackSelected.Add(id);
        }

        // ---------------------------------------------------------------
        // Card packs
        // ---------------------------------------------------------------

        /// <summary>
        /// Buys a pack and rolls its cards into Player.OpenPack. Everything is
        /// checked before any gold moves, so a rejected buy never charges.
        /// </summary>
        private static void HandleBuyPack(GameState state, BuyPackCommand cmd, List<GameEvent> events)
        {
            if (!TryShopGuard(state, cmd, events, out var player)) return;

            var pack = PackCatalog.Get(cmd.PackId);
            if (pack == null)
            {
                events.Add(new CommandRejectedEvent(cmd, $"unknown pack '{cmd.PackId}'"));
                return;
            }
            if (player.OpenPack.Count > 0)
            {
                events.Add(new CommandRejectedEvent(cmd, "finish the pack you're opening first"));
                return;
            }
            if (pack.TestOnly && !state.TestMode)
            {
                events.Add(new CommandRejectedEvent(cmd, $"the {pack.DisplayName} only exists in local test matches"));
                return;
            }

            // Stock is per shop SLOT, so the buy has to name one. A click does
            // (the same pack can sit in a free slot and a paid one); a dev
            // command or a test passes -1 and takes any slot with stock left.
            PackStockEntry stock;
            if (cmd.SlotIndex >= 0)
            {
                stock = player.FindSlot(cmd.SlotIndex);
                if (stock == null)
                {
                    events.Add(new CommandRejectedEvent(cmd, $"there is no shop slot {cmd.SlotIndex}"));
                    return;
                }
                // A stale click — the slot was rerolled between the redraw and
                // the click. Refuse rather than quietly buy the other pack.
                if (stock.PackId != pack.Id)
                {
                    events.Add(new CommandRejectedEvent(cmd,
                        $"that slot is holding the {PackCatalog.Get(stock.PackId)?.DisplayName ?? stock.PackId} now"));
                    return;
                }
                if (!stock.CanBuy)
                {
                    events.Add(new CommandRejectedEvent(cmd, $"the {pack.DisplayName} is sold out"));
                    return;
                }
            }
            else
            {
                stock = player.FindBuyableStock(pack.Id);
                if (stock == null)
                {
                    events.Add(new CommandRejectedEvent(cmd, $"the {pack.DisplayName} is sold out"));
                    return;
                }
            }

            // Affordability is checked BEFORE rolling: rolling advances
            // state.Rng, so a buy rejected for being too expensive would
            // otherwise quietly shift every later roll in the match.
            // Priced for THIS player: an in-class slot is worth what their hero
            // can actually pull. Computed once so the check, the charge and the
            // event can never disagree. A free SLOT costs nothing whatever the
            // model says the pack in it is worth.
            int price = stock.Free ? 0 : pack.PriceFor(state, player);
            if (player.Gold < price)
            {
                events.Add(new CommandRejectedEvent(cmd, $"not enough gold (have {player.Gold}, need {price})"));
                return;
            }

            // Roll before charging, so a pack that can't produce anything for
            // this hero never takes their gold.
            var rolled = PackRoller.Roll(state, player, pack);
            var defs = rolled.AllCards();
            if (defs.Count == 0)
            {
                events.Add(new CommandRejectedEvent(cmd, "there are no cards in your classes to open"));
                return;
            }

            if (!MutationHelper.TrySpendGold(player, price, events))
            {
                events.Add(new CommandRejectedEvent(cmd, $"not enough gold (have {player.Gold}, need {price})"));
                return;
            }

            // The once-per-shop claim is on what they actually clicked, even if a
            // transmute turned it into another pack.
            stock.TakeOne();
            DealOpenPack(state, player, rolled, pack, price, events);
        }

        /// <summary>Puts a rolled pack's cards in front of the player
        /// (Player.OpenPack), to be kept or skipped. Shared by a shop buy and an
        /// event's free pack, so both open exactly the same way.</summary>
        private static void DealOpenPack(GameState state, Player player, RolledPack rolled,
            PackDefinition pack, int price, List<GameEvent> events)
        {
            var opened = rolled.Pack ?? pack;   // what a transmute may have made of it
            player.OpenPackId = opened.Id;
            player.OpenPack.Clear();
            player.OpenPackSelected.Clear();

            foreach (var def in rolled.AllCards())
                if (CardFactory.TryCreate(state, def, player.Id, out var card, out _))
                    player.OpenPack.Add(card);

            // Content gaps (a slot that matched nothing, an unreachable rarity
            // weight) are reported, never silently patched over — see PackRoller.
            foreach (string problem in rolled.Problems)
                events.Add(new PackContentWarningEvent(player.Id, opened.Id, problem));
            if (player.OpenPack.Count == 0) { player.OpenPackId = null; return; }   // nothing for this hero

            var ids = new int[player.OpenPack.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = player.OpenPack[i].InstanceId;
            events.Add(new PackOpenedEvent(player.Id, opened.Id, price, ids));
        }

        /// <summary>Keeps any of the open pack's cards (none = skip it) and
        /// discards the rest. Unknown ids are rejected before anything moves.</summary>
        private static void HandleResolvePack(GameState state, ResolvePackCommand cmd, List<GameEvent> events)
        {
            if (!TryOpenPackGuard(state, cmd, events, out var player)) return;

            var keep = new HashSet<int>(cmd.KeepCardInstanceIds ?? new int[0]);
            foreach (int id in keep)
            {
                if (player.OpenPack.Find(c => c.InstanceId == id) == null)
                {
                    events.Add(new CommandRejectedEvent(cmd, "that card isn't in your open pack"));
                    return;
                }
            }

            int kept = 0;
            foreach (var card in player.OpenPack)
            {
                if (!keep.Contains(card.InstanceId)) continue;
                if (CardZones.TryAdd(state, card, CardZone.Deck, events, out _)) kept++;
            }

            string packId = player.OpenPackId;
            player.OpenPack.Clear();
            player.OpenPackSelected.Clear();
            player.OpenPackId = null;
            events.Add(new PackResolvedEvent(player.Id, packId, kept));

            // An event only waits for its packs: once the last one is dealt with, on we go.
            if (state.CurrentSlotType == SlotType.Event && !AnyPackOpen(state))
            {
                LeaveShop(state, events);
                AdvanceSlot(state, events);
            }
        }

        // ---------------------------------------------------------------
        // Dev tools (local test matches only)
        // ---------------------------------------------------------------

        /// <summary>
        /// The F1 dev panel's actions. Refused outright unless the match is in
        /// TestMode (local only), so none of this can touch an online game.
        /// </summary>
        private static void HandleDev(GameState state, DevCommand cmd, List<GameEvent> events)
        {
            if (!state.TestMode)
            {
                events.Add(new CommandRejectedEvent(cmd, "dev tools only work in local test matches"));
                return;
            }

            var targets = new List<Player>();
            if (cmd.PlayerId < 0) targets.AddRange(state.Players);
            else if (cmd.PlayerId < state.Players.Length) targets.Add(state.Players[cmd.PlayerId]);
            string who = cmd.PlayerId < 0 ? "both players" : $"P{cmd.PlayerId + 1}";

            switch ((cmd.Action ?? "").ToLowerInvariant())
            {
                case "gold":
                    foreach (var p in targets) p.Gold = Math.Max(0, cmd.Value);
                    events.Add(new DevActionEvent($"Gold set to {cmd.Value} for {who}"));
                    break;

                case "addgold":
                    foreach (var p in targets) p.Gold = Math.Max(0, p.Gold + cmd.Value);
                    events.Add(new DevActionEvent($"+{cmd.Value} gold for {who}"));
                    break;

                case "energy":
                    foreach (var p in targets)
                    {
                        p.EnergyPerTurn = Math.Max(0, cmd.Value);
                        p.CurrentEnergy = p.EnergyPerTurn;
                        events.Add(new EnergyChangedEvent(p.Id, p.CurrentEnergy, p.EnergyPerTurn));
                    }
                    events.Add(new DevActionEvent($"Energy set to {cmd.Value}/{cmd.Value} for {who}"));
                    break;

                case "health":
                    foreach (var p in targets)
                    {
                        p.MaxHealth = Math.Max(p.MaxHealth, cmd.Value);
                        p.Health = Math.Max(1, cmd.Value);
                    }
                    events.Add(new DevActionEvent($"Health set to {cmd.Value} for {who}"));
                    break;

                case "draw":
                    foreach (var p in targets)
                        for (int i = 0; i < Math.Max(1, cmd.Value); i++)
                            DrawCard(state, p, events);
                    events.Add(new DevActionEvent($"{who} drew {Math.Max(1, cmd.Value)}"));
                    break;

                case "give":
                {
                    // "cardId", or "cardId:artId" for a copy in a particular art.
                    var parts = (cmd.Arg ?? "").Split(':');
                    var def = FindDefinition(parts[0]);
                    string artId = parts.Length > 1 ? parts[1] : null;
                    if (def == null)
                    {
                        events.Add(new CommandRejectedEvent(cmd, $"no card with id '{parts[0]}'"));
                        return;
                    }
                    foreach (var p in targets)
                    {
                        if (p.cardsInHand.Count >= MaxHandSize) continue;
                        if (CardFactory.TryCreate(state, def, p.Id, out var card, out _, artId))
                            CardZones.TryAdd(state, card, CardZone.Hand, events, out _);
                    }
                    events.Add(new DevActionEvent($"Gave {def.DisplayName} to {who}"));
                    break;
                }

                case "skipdraft":
                    DevSkipDraft(state, events);
                    events.Add(new DevActionEvent("Draft skipped"));
                    break;

                case "pool":
                {
                    // "Why am I being offered THAT?" — the question this answers.
                    // Prints who the game thinks each player is and exactly which
                    // cards their hero can be dealt, straight from the one rule
                    // (CardPoolRoller.ClassifyForPlayer) that every other system
                    // defers to. Cheaper than guessing from what shows up.
                    foreach (var p in targets)
                    {
                        var classes = p.Archetypes == null || p.Archetypes.Count == 0
                            ? "none"
                            : string.Join("+", p.Archetypes);
                        var mine = new List<string>();
                        foreach (var def in CardCatalogRuntime.Pool)
                            if (CardPoolRoller.ClassifyForPlayer(def, p) != null)
                                mine.Add(def.CardId);
                        mine.Sort(StringComparer.Ordinal);
                        events.Add(new DevActionEvent(
                            $"P{p.Id} hero '{(string.IsNullOrEmpty(p.HeroId) ? "(none)" : p.HeroId)}' " +
                            $"[{classes}] — {mine.Count} of {CardCatalogRuntime.Pool.Count} cards: " +
                            (mine.Count == 0 ? "(nothing)" : string.Join(", ", mine))));
                    }
                    break;
                }

                case "goto":
                    if (!Enum.TryParse(cmd.Arg, true, out SlotType target) &&
                        !string.Equals(cmd.Arg, "turn", StringComparison.OrdinalIgnoreCase))
                    {
                        events.Add(new CommandRejectedEvent(cmd, $"unknown phase '{cmd.Arg}'"));
                        return;
                    }
                    DevGoTo(state, string.Equals(cmd.Arg, "turn", StringComparison.OrdinalIgnoreCase)
                        ? SlotType.Action : target, events);
                    events.Add(new DevActionEvent($"Jumped to {cmd.Arg}"));
                    break;

                // The shop-slot effects, so they can be exercised from F1
                // long before a spell or an augment grants one. Each is the
                // same ShopSlotEffects call that plumbing will make.
                case "rerolls":
                {
                    // Both halves, so the button behaves like a real grant:
                    // the standing bonus (every slot, every future shop) and a
                    // top-up of the lineup that is open right now.
                    int amount = Math.Max(1, cmd.Value);
                    int touched = 0;
                    foreach (var p in targets)
                    {
                        p.ShopRerollBonus += amount;
                        touched += ShopSlotEffects.AddRerolls(state, p, Amount.All(), amount);
                    }
                    events.Add(new DevActionEvent(
                        $"+{amount} reroll(s) on {touched} slot(s), and on every slot from now on"));
                    break;
                }

                case "rerolls2":
                {
                    // The targeted form, so the per-slot-ness is visible: two
                    // random slots rather than the whole shelf.
                    int amount = Math.Max(1, cmd.Value);
                    int touched = 0;
                    foreach (var p in targets)
                        touched += ShopSlotEffects.AddRerolls(state, p, Amount.Random(2), amount);
                    events.Add(new DevActionEvent($"+{amount} reroll(s) on {touched} random slot(s)"));
                    break;
                }

                case "packstock":
                {
                    int amount = Math.Max(1, cmd.Value);
                    int touched = 0;
                    foreach (var p in targets)
                        touched += ShopSlotEffects.AddStock(state, p, Amount.All(), amount);
                    events.Add(new DevActionEvent($"+{amount} stock on {touched} slot(s)"));
                    break;
                }

                case "rerollshop":
                {
                    int rolled = 0;
                    var problems = new List<string>();
                    foreach (var p in targets)
                        rolled += ShopSlotEffects.Reroll(state, p, Amount.All(), problems);
                    events.Add(new DevActionEvent(rolled > 0
                        ? $"rerolled {rolled} slot(s)"
                        : "nothing to reroll: " + string.Join("; ", problems)));
                    break;
                }

                case "bumpshop":
                {
                    int steps = Math.Max(1, cmd.Value);
                    int bumped = 0;
                    var problems = new List<string>();
                    foreach (var p in targets)
                        bumped += ShopSlotEffects.BumpTier(state, p, Amount.All(), steps, problems);
                    events.Add(new DevActionEvent(bumped > 0
                        ? $"bumped {bumped} slot(s) up {steps} tier(s)"
                        : "nothing could step up: " + string.Join("; ", problems)));
                    break;
                }

                case "addpack":
                {
                    // Puts any pack on the shelf for free, beside the rolled
                    // lineup, so it can be opened without waiting for the shop
                    // to roll it. Opens the shop first if it isn't open.
                    var pack = PackCatalog.Get(cmd.Arg);
                    if (pack == null)
                    {
                        events.Add(new CommandRejectedEvent(cmd, $"unknown pack '{cmd.Arg}'"));
                        return;
                    }
                    // Checked before jumping: a refused add must not move the match.
                    var takers = targets.FindAll(p => PackRoller.CanOpen(pack, new PackContext(state, p)));
                    if (takers.Count == 0)
                    {
                        events.Add(new CommandRejectedEvent(cmd,
                            $"the {pack.DisplayName} has no cards for {who}'s hero"));
                        return;
                    }
                    if (state.CurrentSlotType != SlotType.Shop) DevGoTo(state, SlotType.Shop, events);
                    foreach (var p in takers)
                    {
                        ShopSlotEffects.AddPack(p, pack);
                        p.ShopReady = false;   // already done shopping? back in, to open it
                    }
                    string got = takers.Count == targets.Count ? who : $"P{takers[0].Id + 1} only";
                    events.Add(new DevActionEvent($"Added a free {pack.DisplayName} to the shop for {got}"));
                    break;
                }

                case "simpack":
                {
                    var pack = PackCatalog.Get(cmd.Arg);
                    if (pack == null)
                    {
                        events.Add(new CommandRejectedEvent(cmd, $"unknown pack '{cmd.Arg}'"));
                        return;
                    }
                    int runs = cmd.Value > 0 ? cmd.Value : PackSimulator.DefaultRuns;
                    foreach (var player in targets)
                        events.Add(new DevActionEvent(
                            PackSimulator.Report(state, player, pack, runs)));
                    break;
                }

                default:
                    events.Add(new CommandRejectedEvent(cmd, $"unknown dev action '{cmd.Action}'"));
                    break;
            }
        }

        /// <summary>Ends the keep-4-cut-4 draft now, auto-picking for everyone
        /// exactly as its timer running out would.</summary>
        private static void DevSkipDraft(GameState state, List<GameEvent> events)
        {
            for (int guard = 0; state.InDraft && guard < 8; guard++)
            {
                state.DraftDeadlineUtc = DateTime.UtcNow.AddSeconds(-1);
                HandleForceEndDraft(state, new ForceEndDraftCommand(), events);
            }
        }

        /// <summary>
        /// Jumps the match to a phase: Shop / Augment / Event open now (the
        /// rotation counter moves to the next rotation that ends in it), Combat
        /// resolves the next combat now, and Action ("Turn") starts P1's main
        /// turn of this rotation. Any open draft, shop or augment is closed first.
        /// </summary>
        private static void DevGoTo(GameState state, SlotType target, List<GameEvent> events)
        {
            if (state.InDraft) DevSkipDraft(state, events);
            if (state.AwaitingChoicesAfterCombat)
            {
                // Parked on a combat's choices: still give that combat its energy block.
                state.AwaitingChoicesAfterCombat = false;
                StartNewEnergyBlock(state, events);
                if (state.IsGameOver) return;   // that block's payments can be lethal
            }
            if (state.CurrentSlotType == SlotType.Shop || state.CurrentSlotType == SlotType.Event) LeaveShop(state, events);
            if (state.CurrentSlotType == SlotType.Augment) LeaveAugmentPhase(state);
            state.NewTurnStartsUtc = null;

            switch (target)
            {
                case SlotType.Shop:
                case SlotType.Augment:
                case SlotType.Event:
                {
                    // The next rotation (counting this one) whose interlude is the target.
                    int r = state.RotationIndex;
                    for (int i = 0; i < Rotation.InterludeCycle.Length && Rotation.InterludeFor(r) != target; i++) r++;
                    state.RotationIndex = r;
                    // Park one slot before it, then step in the normal way so it opens properly.
                    state.SlotIndex = Array.FindIndex(Rotation.Slots, s => s.Type == target) - 1;
                    AdvanceSlot(state, events);
                    break;
                }

                case SlotType.Combat:
                {
                    int combat = Array.FindIndex(Rotation.Slots, state.SlotIndex + 1, s => s.Type == SlotType.Combat);
                    if (combat < 0)
                    {
                        // Past this rotation's last combat: the next rotation's first.
                        state.RotationIndex++;
                        combat = Array.FindIndex(Rotation.Slots, s => s.Type == SlotType.Combat);
                    }
                    state.SlotIndex = combat - 1;
                    AdvanceSlot(state, events);
                    break;
                }

                default:   // Action: P1's main turn, start of this rotation (with its draw)
                    state.SlotIndex = 0;
                    EmitSlotChanged(state, events);
                    BeginActionSlot(state, events);
                    break;
            }
        }

        /// Advances the rotation pointer by one slot, auto-resolving any system slots
        /// (Combat, Event) it lands on, until it settles on a slot requiring player input.
        // ---------------------------------------------------------------
        // Keep-4-cut-4 opening ceremony
        // ---------------------------------------------------------------

        /// <summary>
        /// Enters the draft: rolls each player their own set of offers from the
        /// pools valid for their hero, then opens the picks. Simultaneous (online):
        /// both players pick at once on one shared timer. Sequential (hot-seat):
        /// P0 decides on all their cards, then P1 (see AdvanceDrafter). A player
        /// with nothing offerable is auto-ready and skipped; if neither has
        /// anything, the match just begins.
        /// </summary>
        private static void EnterDraftPhase(GameState state, List<GameEvent> events)
        {
            foreach (var player in state.Players)
            {
                player.DraftOffers.Clear();
                player.DraftCut.Clear();
                player.DraftIndex = 0;
                player.DraftKeepsRemaining = DraftKeepCount;
                player.DraftCutsRemaining = DraftCutCount;
                player.DraftReady = false;

                RollDistinctOffers(state, player, DraftOfferCount, player.DraftOffers);
                if (player.DraftOffers.Count == 0)
                    RollFallbackDraftOffers(state, player, DraftOfferCount, player.DraftOffers);
                if (player.DraftOffers.Count == 0)
                    player.DraftReady = true;   // nothing to be offered — nothing to draft
            }

            int first = FirstDrafter(state);
            if (first < 0)
            {
                // No one has anything to draft (e.g. an unconfigured catalog):
                // don't strand the match on an empty ceremony.
                FinishMatchStart(state, events);
                return;
            }

            state.InDraft = true;
            BeginDrafterTurn(state, first, events);
        }

        /// <summary>Rolls up to <paramref name="count"/> cards for the player, each
        /// a distinct card id where the pool allows, into <paramref name="into"/>.
        /// Uses the same weighted pool roll as the shop (CardPoolRoller) with the
        /// draft's own rarity table (DraftRarityWeights — Rare at minimum), just
        /// de-duplicated for variety; if the offerable pool has fewer than
        /// <paramref name="count"/> distinct cards it fills the rest allowing
        /// duplicates, so the keep/cut budget always has cards to act on.</summary>
        private static void RollDistinctOffers(GameState state, Player player, int count, List<CardInstance> into)
        {
            var seenDefs = new HashSet<string>();
            int guard = count * 8;   // bounded so a thin pool can't spin forever
            while (into.Count < count && guard-- > 0)
            {
                var def = CardPoolRoller.RollOne(state.Rng, player, CardCatalogRuntime.Pool, DraftRarityWeights);
                if (def == null) return;                     // nothing offerable to this player
                if (!seenDefs.Add(def.CardId)) continue;     // already offered a copy — reroll
                if (CardFactory.TryCreate(state, def, player.Id, out var card, out _))
                    into.Add(card);
            }

            // Thin pool fallback: top up to count with whatever rolls, dupes allowed.
            guard = count * 8;
            while (into.Count < count && guard-- > 0)
            {
                var def = CardPoolRoller.RollOne(state.Rng, player, CardCatalogRuntime.Pool, DraftRarityWeights);
                if (def == null) return;
                if (CardFactory.TryCreate(state, def, player.Id, out var card, out _))
                    into.Add(card);
            }
        }

        /// <summary>
        /// Safety net for when the hero-filtered roll finds nothing at all: no
        /// hero picked, or a hero with no cards of its own yet. Without it the
        /// ceremony silently vanished and the match started as if the draft were
        /// off. Offers from every card that isn't signed to some OTHER hero
        /// (signed cards stay exclusive), distinct where the pool allows, with
        /// repeats to fill. An empty catalog still yields nothing, so that case
        /// still skips the draft.
        /// </summary>
        private static void RollFallbackDraftOffers(GameState state, Player player, int count, List<CardInstance> into)
        {
            var candidates = new List<CardDefinition>();
            foreach (var def in CardCatalogRuntime.Pool)
            {
                if (def == null || def.IsToken) continue;
                bool signed = def.Heroes != null && def.Heroes.Count > 0;
                if (signed && (string.IsNullOrEmpty(player.HeroId) || !def.Heroes.Contains(player.HeroId)))
                    continue;
                candidates.Add(def);
            }
            if (candidates.Count == 0) return;

            // Still the draft's rarity floor where the catalog allows it; only a
            // catalog with nothing at those rarities falls back to any rarity.
            var atFloor = candidates.FindAll(d => (int)d.Rarity < DraftRarityWeights.Length &&
                                                  DraftRarityWeights[(int)d.Rarity] > 0);
            if (atFloor.Count > 0) candidates = atFloor;

            foreach (var def in state.Rng.PickN(candidates, count))
            {
                if (CardFactory.TryCreate(state, def, player.Id, out var card, out _))
                    into.Add(card);
            }

            int guard = count * 8;   // bounded, same as RollDistinctOffers
            while (into.Count < count && guard-- > 0)
            {
                if (CardFactory.TryCreate(state, state.Rng.Pick(candidates), player.Id, out var card, out _))
                    into.Add(card);
            }
        }

        /// <summary>The lowest-id player who still has picks to make, or -1.</summary>
        private static int FirstDrafter(GameState state)
        {
            for (int i = 0; i < state.Players.Length; i++)
                if (!state.Players[i].DraftReady) return i;
            return -1;
        }

        /// <summary>Hands the given player their turn to draft: a fresh timer and a
        /// DraftStartedEvent listing their offers. EmitSlotChanged re-announces the
        /// Draft phase (InDraft is set) so the client opens/refreshes the view.
        /// Simultaneous: called once, opening EVERY player still picking under the
        /// one shared timer.</summary>
        private static void BeginDrafterTurn(GameState state, int playerId, List<GameEvent> events)
        {
            state.DraftingPlayerId = playerId;
            state.DraftDeadlineUtc = DateTime.UtcNow.AddSeconds(DraftTimeLimitSeconds);
            EmitSlotChanged(state, events);

            foreach (var player in state.Players)
            {
                bool opens = state.SimultaneousDraft ? !player.DraftReady : player.Id == playerId;
                if (!opens) continue;
                var ids = new int[player.DraftOffers.Count];
                for (int i = 0; i < ids.Length; i++) ids[i] = player.DraftOffers[i].InstanceId;
                events.Add(new DraftStartedEvent(player.Id, ids));
            }
        }

        /// <summary>Shared guard for keep/cut: must be the draft, must be this
        /// player's turn (sequential) or a real player (simultaneous), and there
        /// must be a card still on offer. Hands back the player and the card
        /// currently on offer.</summary>
        private static bool TryDraftGuard(
            GameState state, Command cmd, List<GameEvent> events, out Player player, out CardInstance current)
        {
            player = null;
            current = null;

            if (!state.InDraft)
            {
                events.Add(new CommandRejectedEvent(cmd, "not the draft phase"));
                return false;
            }
            if (cmd.PlayerId < 0 || cmd.PlayerId >= state.Players.Length ||
                (!state.SimultaneousDraft && cmd.PlayerId != state.DraftingPlayerId))
            {
                events.Add(new CommandRejectedEvent(cmd, "it's not your turn to draft"));
                return false;
            }

            player = state.Players[cmd.PlayerId];
            if (player.DraftIndex < 0 || player.DraftIndex >= player.DraftOffers.Count)
            {
                events.Add(new CommandRejectedEvent(cmd, "no card left to decide on"));
                return false;
            }

            current = player.DraftOffers[player.DraftIndex];
            return true;
        }

        private static void HandleKeepDraftCard(GameState state, KeepDraftCardCommand cmd, List<GameEvent> events)
        {
            if (!TryDraftGuard(state, cmd, events, out var player, out var current)) return;

            if (cmd.CardInstanceId != current.InstanceId)
            {
                events.Add(new CommandRejectedEvent(cmd, "that isn't the card currently on offer"));
                return;
            }
            if (player.DraftKeepsRemaining <= 0)
            {
                events.Add(new CommandRejectedEvent(cmd, "no keeps left — you must cut"));
                return;
            }

            player.Deck.Add(current);
            player.DraftKeepsRemaining--;
            player.DraftIndex++;
            events.Add(new DraftCardKeptEvent(player.Id, current.InstanceId));

            AdvanceDraftIfDone(state, player, events);
        }

        private static void HandleCutDraftCard(GameState state, CutDraftCardCommand cmd, List<GameEvent> events)
        {
            if (!TryDraftGuard(state, cmd, events, out var player, out var current)) return;

            if (cmd.CardInstanceId != current.InstanceId)
            {
                events.Add(new CommandRejectedEvent(cmd, "that isn't the card currently on offer"));
                return;
            }
            if (player.DraftCutsRemaining <= 0)
            {
                events.Add(new CommandRejectedEvent(cmd, "no cuts left — you must keep"));
                return;
            }

            player.DraftCut.Add(current);
            player.DraftCutsRemaining--;
            player.DraftIndex++;
            events.Add(new DraftCardCutEvent(player.Id, current.InstanceId));

            AdvanceDraftIfDone(state, player, events);
        }

        /// <summary>The draft timer expired: auto-keep the next (remaining-keeps)
        /// cards and cut the rest — exactly the "next x cards go into your deck"
        /// fallback the design calls for — for the current drafter (sequential) or
        /// everyone still picking (simultaneous), then move on. A no-op until the
        /// resolver's own clock confirms the deadline passed.</summary>
        private static void HandleForceEndDraft(GameState state, ForceEndDraftCommand cmd, List<GameEvent> events)
        {
            if (!state.InDraft) return;
            if (!state.DraftDeadlineUtc.HasValue || DateTime.UtcNow < state.DraftDeadlineUtc.Value) return;

            foreach (var player in state.Players)
            {
                bool late = state.SimultaneousDraft ? !player.DraftReady : player.Id == state.DraftingPlayerId;
                if (late) AutoFinishDraft(player, events);
            }
            AdvanceDrafter(state, events);
        }

        /// <summary>Decides every card a player hasn't yet: keeps while keeps
        /// remain, cuts the rest. Latches them ready.</summary>
        private static void AutoFinishDraft(Player player, List<GameEvent> events)
        {
            while (player.DraftIndex < player.DraftOffers.Count)
            {
                var current = player.DraftOffers[player.DraftIndex];
                if (player.DraftKeepsRemaining > 0)
                {
                    player.Deck.Add(current);
                    player.DraftKeepsRemaining--;
                    events.Add(new DraftCardKeptEvent(player.Id, current.InstanceId));
                }
                else
                {
                    player.DraftCut.Add(current);
                    player.DraftCutsRemaining--;
                    events.Add(new DraftCardCutEvent(player.Id, current.InstanceId));
                }
                player.DraftIndex++;
            }

            player.DraftReady = true;
        }

        /// <summary>After a pick: if this player has more cards, stay on them;
        /// otherwise latch them done and hand off to the next drafter.</summary>
        private static void AdvanceDraftIfDone(GameState state, Player player, List<GameEvent> events)
        {
            if (player.DraftIndex < player.DraftOffers.Count) return;
            player.DraftReady = true;
            AdvanceDrafter(state, events);
        }

        /// <summary>Moves to the next player who still has picks, or ends the
        /// ceremony (and begins the match) when everyone is done. Simultaneous:
        /// the other player is already picking on the shared timer, so nothing
        /// restarts — whoever finished first just waits.</summary>
        private static void AdvanceDrafter(GameState state, List<GameEvent> events)
        {
            int next = FirstDrafter(state);
            if (next < 0)
            {
                CompleteDraft(state, events);
                return;
            }
            if (state.SimultaneousDraft)
            {
                state.DraftingPlayerId = next;
                return;
            }
            BeginDrafterTurn(state, next, events);
        }

        /// <summary>Tears down the ceremony and starts the match proper. Kept cards
        /// are already in each Deck; FinishMatchStart shuffles them in, deals the
        /// opening hands and runs turn 1.</summary>
        private static void CompleteDraft(GameState state, List<GameEvent> events)
        {
            state.InDraft = false;
            state.DraftDeadlineUtc = null;
            state.DraftingPlayerId = -1;
            foreach (var player in state.Players)
            {
                player.DraftOffers.Clear();
                player.DraftCut.Clear();
            }
            events.Add(new DraftCompletedEvent());

            FinishMatchStart(state, events);
        }

        private static void AdvanceSlot(GameState state, List<GameEvent> events)
        {
            state.NewTurnStartsUtc = null;
            state.SlotIndex++;
            if (state.SlotIndex >= Rotation.Length)
            {
                state.SlotIndex = 0;
                state.RotationIndex++;
            }

            EmitSlotChanged(state, events);

            switch (state.CurrentSlotType)
            {
                case SlotType.Combat:
                    CombatResolver.Resolve(state, events);
                    if (state.IsGameOver) return;       //stop end game
                    // Order: every combat ability resolves (inside CombatResolver),
                    // then the choices it caused (the Trasher's trash...) are made,
                    // and only then the after-combat effects and the next stretch's
                    // draws (FinishCombatStep) — so a card put back on top is drawn
                    // again right away. Park here until the choices are done.
                    ApplyContinuousEffects(state, events);   // trim anything the hand can't pay
                    if (AnyHandChoiceOwed(state))
                    {
                        state.AwaitingChoicesAfterCombat = true;
                        return;
                    }
                    FinishCombatStep(state, events);
                    break;

                case SlotType.Event:
                    EnterEventPhase(state, events);
                    break; // resolves on the spot and moves on, unless it gave out packs to open

                case SlotType.Shop:
                    EnterShop(state, events);
                    break; // awaits BuyCard/RemoveCardFromDeck/EndShop commands from both players
                case SlotType.Augment:
                    EnterAugmentPhase(state, events);
                    break; // awaits a SelectAugmentCommand from both players

                case SlotType.Action:
                    // A new slot begins: settle here; the first one of a stretch
                    // opens with the draw step.
                    BeginActionSlot(state, events);
                    break;
            }
        }

        /// <summary>
        /// Settles a new action slot. On the first slot of a stretch
        /// (Rotation.IsDrawStepSlot) that means the DRAW STEP: BOTH players draw
        /// CardsDrawnPerTurn plus any DrawStep augment (Study Habit), before anyone
        /// acts: like Magic's draw step, but shared, so P0 P1 P1 P0 | Combat |
        /// P1 P0 P0 P1 reads "draw, P0 P1 P1 P0, combat, draw, P1 P0 P0 P1". The
        /// player about to act draws first. Skipped in the match's opening stretch:
        /// the opening hand is that stretch's draw.
        ///
        /// Nothing else happens when a turn starts: energy, gold and every repeating
        /// card effect belong to the end of a combat (StartNewEnergyBlock).
        /// </summary>
        private static void BeginActionSlot(GameState state, List<GameEvent> events)
        {
            if (state.CurrentSlotType != SlotType.Action) return;

            if (state.IsDrawStepSlot && !IsOpeningStretch(state))
                DrawStep(state, events);
        }

        /// <summary>The shared draw step at the top of a stretch: each player draws
        /// CardsDrawnPerTurn plus their DrawStep augments (Study Habit), the
        /// player about to act first.</summary>
        private static void DrawStep(GameState state, List<GameEvent> events)
        {
            int first = state.ActivePlayerId;
            foreach (int id in new[] { first, 1 - first })
            {
                var player = state.Players[id];
                int draws = CardsDrawnPerTurn + AugmentRuntime.Sum(
                    player, AbilityTrigger.DrawStep, AbilityEffect.DrawCard, AbilityTarget.Owner);
                for (int i = 0; i < draws; i++)
                    DrawCard(state, player, events);
            }
        }

        /// <summary>True while the match is still in its very first stretch
        /// (rotation 1, before its first combat) — the turns played off the
        /// opening hand, which have no draw step.</summary>
        private static bool IsOpeningStretch(GameState state) =>
            state.RotationIndex == 0 &&
            state.SlotIndex < Array.FindIndex(Rotation.Slots, s => s.Type == SlotType.Combat);

        /// <summary>
        /// Combat ends a block, in this order: both players' energy caps grow and
        /// refill and both collect their round income, then every "after each
        /// combat" card effect fires (ApplyAfterCombatEffects), then the lanes'
        /// upkeep runs. Cards are NOT drawn here — both draw in the draw step that
        /// opens the next stretch (BeginActionSlot → DrawStep).
        ///
        /// Note this runs after EACH of the rotation's two Combat slots, so the
        /// energy cap really grows +2 per rotation and income pays out twice.
        /// An after-combat payment can kill a player: callers check IsGameOver.
        /// </summary>
        private static void StartNewEnergyBlock(GameState state, List<GameEvent> events)
        {
            int income = RoundIncomeFor(state.RotationIndex);

            foreach (var player in state.Players)
            {
                player.EnergyPerTurn += EnergyCapGrowthPerBlock;
                player.CurrentEnergy = player.EnergyPerTurn;
                events.Add(new EnergyChangedEvent(player.Id, player.CurrentEnergy, player.EnergyPerTurn));

                MutationHelper.GiveGold(player, income, events);
            }

            // Before the lanes, for the reason mining pays before a hazard burns: a
            // guy the Volcanic Vent is about to kill still earns for the fight it won.
            ApplyAfterCombatEffects(state, events);
            if (state.IsGameOver) return;

            ApplyLaneEnergyResetEffects(state, events);
        }

        /// <summary>
        /// Everything that says "after each combat", for BOTH players, once per
        /// combat: the gold augments (Dividends) and the board's growth (+X/+X),
        /// regen (guy heals itself), heroregen (heals its owner), goldgen (owner
        /// gains gold), goldsteal (taken from the opponent), darkpact (draw, pay
        /// life equal to the card's cost) and bleed (owner loses life).
        ///
        /// Life payments can be lethal. That stops the dead player's remaining
        /// effects but not the other player's, so if both would die here it's a
        /// draw rather than a win for whoever sits second.
        /// </summary>
        private static void ApplyAfterCombatEffects(GameState state, List<GameEvent> events)
        {
            foreach (var player in state.Players)
            {
                int augmentGold = AugmentRuntime.Sum(
                    player, AbilityTrigger.AfterCombat, AbilityEffect.GainGold, AbilityTarget.Owner);
                MutationHelper.GiveGold(player, augmentGold, events);

                foreach (var lane in state.Lanes)
                    foreach (var card in lane.SublaneOf(player.Id).Cards)
                        if (card.CurrentHealth > 0 && player.Health > 0)
                            ApplyAfterCombatAbilities(state, player, card, events);
            }
        }

        /// <summary>One guy's share of ApplyAfterCombatEffects. The gains come before
        /// the payments, so a hero heal can save its owner from the bleed beside it.</summary>
        private static void ApplyAfterCombatAbilities(
            GameState state, Player player, CardInstance card, List<GameEvent> events)
        {
            int growth = AbilityRuntime.Sum(
                card, AbilityTrigger.AfterCombat, AbilityEffect.BuffStats, AbilityTarget.Self);
            MutationHelper.BuffStats(card, growth, events);

            int selfHeal = AbilityRuntime.Sum(
                card, AbilityTrigger.AfterCombat, AbilityEffect.Heal, AbilityTarget.Self);
            MutationHelper.HealCard(card, selfHeal, events);

            int heroHeal = AbilityRuntime.Sum(
                card, AbilityTrigger.AfterCombat, AbilityEffect.Heal, AbilityTarget.Owner);
            MutationHelper.HealPlayer(player, heroHeal, events);

            int gold = AbilityRuntime.Sum(
                card, AbilityTrigger.AfterCombat, AbilityEffect.GainGold, AbilityTarget.Owner);
            MutationHelper.GiveGold(player, gold, events, card.InstanceId);

            int steal = AbilityRuntime.Sum(
                card, AbilityTrigger.AfterCombat, AbilityEffect.StealGold, AbilityTarget.Owner);
            MutationHelper.StealGold(player, state.Players[1 - player.Id], steal, events, card.InstanceId);

            int paidDraws = AbilityRuntime.Sum(
                card, AbilityTrigger.AfterCombat, AbilityEffect.DrawCardPayLife, AbilityTarget.Owner);
            DrawAndPayLife(state, player, paidDraws, events);
            if (player.Health <= 0) return;   // the payment was lethal

            // Reckless Duelist: a plain life drain on its owner.
            int bleed = AbilityRuntime.Sum(
                card, AbilityTrigger.AfterCombat, AbilityEffect.LoseHealth, AbilityTarget.Owner);
            MutationHelper.LosePlayerHealth(player, bleed, events);
        }

        /// <summary>
        /// Every lane effect that fires when an energy block begins (i.e. just
        /// after each combat) — twice per rotation, for both players at once,
        /// which is what makes these the lane's "upkeep" rather than a per-turn
        /// trigger:
        ///
        ///   - mining: each player is paid per living guy they hold in the lane
        ///   - hazards: damage to every guy in the lane, both sides
        ///
        /// Hazard damage is DIRECT damage, so it provokes no thorns and pays out
        /// no kill gold — the lane isn't a guy attacking. A guy's armour does
        /// reduce it.
        /// </summary>
        private static void ApplyLaneEnergyResetEffects(GameState state, List<GameEvent> events)
        {
            foreach (var lane in state.Lanes)
            {
                var def = LaneCatalog.Get(lane.LaneTypeId);
                if (def == null) continue;
                if (def.GoldGeneration <= 0 && def.DamageAllOnEnergyReset <= 0) continue;

                events.Add(new LaneEffectTriggeredEvent(lane.Position, def.Id));

                // Mining pays out first, so a guy standing in a lane that both
                // mines AND burns still earns for the turn it dies on.
                if (def.GoldGeneration > 0)
                {
                    foreach (var player in state.Players)
                    {
                        int miners = 0;
                        foreach (var card in lane.SublaneOf(player.Id).Cards)
                            if (card.CurrentHealth > 0) miners++;

                        if (miners > 0)
                            MutationHelper.GiveGold(player, def.GoldGeneration * miners, events);
                    }
                }

                if (def.DamageAllOnEnergyReset > 0)
                {
                    foreach (var sublane in new[] { lane.P1, lane.P2 })
                        foreach (var card in sublane.Slots)
                            if (card != null && card.CurrentHealth > 0)
                                MutationHelper.DealDirectDamage(
                                    card, def.DamageAllOnEnergyReset, sourceInstanceId: -1, events);

                    CombatResolver.ClearDeadInLane(lane, events);
                }
            }
        }

        /// <summary>
        /// Rotation lands on Shop: reset each player's per-visit shop state and
        /// deal them a fresh set of offers. Doesn't recurse into AdvanceSlot —
        /// Shop parks here awaiting both players' EndShopCommand.
        /// </summary>
        private static void EnterShop(GameState state, List<GameEvent> events)
        {
            if (!IsInterludeRotation(state, SlotType.Shop))
            {
                AdvanceSlot(state, events);   // this rotation's interlude was the augment pick or an event
                return;
            }

            state.ShopDeadlineUtc = BeginInterludePause(state).AddSeconds(ShopTimeLimitSeconds);

            foreach (var player in state.Players)
            {
                player.ShopReady = false;
                player.ShopRemovalsThisVisit = 0;
                player.OpenPack.Clear();
                player.OpenPackSelected.Clear();
                player.OpenPackId = null;
                StockShopPacks(state, player, events);   // a fresh lineup, fully stocked
                events.Add(new ShopRefreshedEvent(player.Id));
            }
        }

        /// <summary>
        /// Rolls this player's shop lineup — one pack per authored shop slot
        /// (tools/packs/catalog.py's set_shop), each carrying that slot's stock.
        /// The lineup is STATE: the view renders Player.PackStock and never
        /// decides for itself which packs exist, so the two can't drift.
        ///
        /// Content gaps (a slot whose pool matched nothing, an unreachable tier
        /// weight) are reported as warnings rather than patched over — the slot
        /// is simply left out, which is visible, instead of being filled with a
        /// pack nobody asked for. See docs/MAKING_PACKS.md.
        /// </summary>
        private static void StockShopPacks(GameState state, Player player, List<GameEvent> events)
        {
            var problems = new List<string>();
            player.PackStock = ShopRoller.Roll(state, player, player.PacksOfferedThisMatch, problems);

            // No pack id: the gap is in the lineup, not inside one pack.
            foreach (string problem in problems)
                events.Add(new PackContentWarningEvent(player.Id, "", problem));
        }

        /// <summary>
        /// Spends one of THAT SLOT's reroll charges to put a different pack in
        /// it. Charges are per slot, so having one elsewhere is no help here.
        ///
        /// Whether anything COULD change is decided before the charge is spent
        /// and before any randomness is used — rolling to find out would shift
        /// every later roll in the match, exactly like an unaffordable pack buy.
        /// </summary>
        private static void HandleRerollShopSlot(GameState state, RerollShopSlotCommand cmd,
            List<GameEvent> events)
        {
            if (!TryShopGuard(state, cmd, events, out var player)) return;

            if (player.OpenPack.Count > 0)
            {
                events.Add(new CommandRejectedEvent(cmd, "finish the pack you're opening first"));
                return;
            }
            var entry = player.FindSlot(cmd.SlotIndex);
            if (entry == null)
            {
                events.Add(new CommandRejectedEvent(cmd, $"no shop slot {cmd.SlotIndex}"));
                return;
            }
            if (!ShopSlotEffects.CanReroll(state, player, entry, out string why))
            {
                events.Add(new CommandRejectedEvent(cmd, why));
                return;
            }

            string before = entry.PackId;
            var problems = new List<string>();
            if (!ShopSlotEffects.TryReroll(state, player, entry, problems))
            {
                // CanReroll said yes, so this is a real inconsistency rather
                // than the ordinary "nothing else fits" — report, charge nothing.
                events.Add(new CommandRejectedEvent(cmd, "that slot could not be rerolled"));
                return;
            }

            // The charge belongs to THIS slot, and TryReroll deliberately
            // leaves it alone — a reroll must not refill what paid for it.
            entry.RerollsLeft--;
            foreach (string problem in problems)
                events.Add(new PackContentWarningEvent(player.Id, "", problem));
            events.Add(new ShopSlotRerolledEvent(player.Id, entry.SlotIndex, before, entry.PackId, 1));
        }

        /// <summary>
        /// Spawns this card's conjures into the player's hand. Conjured cards
        /// are built fresh from the catalog and never touch the deck — they
        /// aren't drawn, and playing or discarding one doesn't put it back.
        ///
        /// Drawn WITH replacement: "conjure 3 random spells" can legitimately
        /// roll the same spell twice.
        /// </summary>
        private static void ApplyConjure(
            GameState state, Player player, CardDefinition source, List<GameEvent> events)
        {
            if (source == null || !source.Conjures) return;
            ConjureFromSpec(state, player, source.Conjure, events);
        }

        /// <summary>
        /// The spec-driven half of conjuring, so anything that needs to spawn a
        /// filtered card can reuse it — a card's own Conjure block, or the
        /// empty-draw-pile rule.
        /// </summary>
        private static void ConjureFromSpec(
            GameState state, Player player, ConjureSpec spec, List<GameEvent> events)
        {
            if (spec == null || !spec.Conjures) return;

            // The hero pool is applied HERE rather than inside spec.Matches,
            // which has no idea who is conjuring. Default is on: "conjure a
            // random guy" means a random guy YOU could have been offered, not
            // another class's card. A spec that genuinely wants the whole
            // catalog says so with AnyHero.
            bool narrowToPool = !spec.AnyHero && CardPoolRoller.HasPool(player);
            var candidates = new List<CardDefinition>();
            foreach (var candidate in CardCatalogRuntime.Pool)
            {
                if (!spec.Matches(candidate)) continue;
                if (narrowToPool && !CardPoolRoller.IsInPool(candidate, player)) continue;
                candidates.Add(candidate);
            }

            // A filter nothing in the catalog satisfies conjures nothing, rather
            // than falling back to a random card the author didn't ask for.
            if (candidates.Count == 0) return;

            for (int i = 0; i < spec.Count; i++)
            {
                if (player.cardsInHand.Count >= MaxHandSize) return;

                var chosen = state.Rng.Pick(candidates);
                if (!CardFactory.TryCreate(state, chosen, player.Id, out var card, out _)) continue;

                if (spec.CostReduction > 0)
                {
                    card.CurrentCost = Math.Max(0, card.CurrentCost - spec.CostReduction);
                }

                if (spec.AttackBonus > 0)
                {
                    card.CurrentAttack = Math.Max(0, card.CurrentAttack + spec.AttackBonus);
                }

                if (spec.HealthBonus > 0)
                {
                    // Both, or the conjured guy arrives pre-damaged: MaxHealth
                    // alone would give a 1/1 a 1/3 stat line at 1 health.
                    card.MaxHealth += spec.HealthBonus;
                    card.CurrentHealth += spec.HealthBonus;
                }

                player.cardsInHand.Add(card);
                events.Add(new CardConjuredEvent(
                    player.Id, card.InstanceId, card.DefinitionId, card.CurrentCost));
            }
        }

        /// <summary>
        /// OnPlay AddCardToDeck abilities (Clutter): shuffle X fresh copies of
        /// the ability's CardId into the enemy player's deck, each at a random
        /// position. The copies belong to the enemy — they draw and play them.
        /// Unlike Sum(), this walks the abilities itself because each one names
        /// its own card. An unknown CardId adds nothing.
        /// </summary>
        private static void AddCardsToEnemyDeck(
            GameState state, Player player, CardInstance source, List<GameEvent> events)
        {
            if (source?.Abilities == null) return;
            var opponent = state.Players[1 - player.Id];

            foreach (var ability in source.Abilities)
            {
                if (ability == null || !AbilityRuntime.Database.TryGet(ability.Id, out var abilityDef)) continue;
                if (abilityDef.Trigger != AbilityTrigger.OnPlay ||
                    abilityDef.Effect != AbilityEffect.AddCardToDeck ||
                    abilityDef.Target != AbilityTarget.EnemyPlayer) continue;

                ShuffleIntoDeck(state, opponent, abilityDef.CardId, ability.X, events);
            }
        }

        /// <summary>
        /// Shuffles <paramref name="count"/> fresh copies of <paramref name="cardId"/>
        /// into <paramref name="owner"/>'s deck, each at a random position. The
        /// copies belong to that player — they draw and play them. Shared by the
        /// guys' Clutter ability and spells like Overfill. An unknown id adds nothing.
        /// </summary>
        private static void ShuffleIntoDeck(
            GameState state, Player owner, string cardId, int count, List<GameEvent> events)
        {
            var cardDef = FindDefinition(cardId);
            if (cardDef == null) return;

            for (int i = 0; i < count; i++)
            {
                if (!CardFactory.TryCreate(state, cardDef, owner.Id, out var added, out _)) continue;
                owner.Deck.Insert(state.Rng.Next(owner.Deck.Count + 1), added);
                events.Add(new CardAddedToDeckEvent(owner.Id, added.InstanceId, added.DefinitionId));
            }
        }

        private static CardDefinition FindDefinition(string cardId)
        {
            foreach (var def in CardCatalogRuntime.Pool)
                if (def.CardId == cardId)
                    return def;
            return null;
        }

        /// <summary>
        /// Guy cards are only playable on a player's main action slot each
        /// cycle (their other slots are spell-only) — see Rotation.IsMainActionSlot.
        /// Determined by the card's CardDefinition, looked up by DefinitionId;
        /// an unconfigured catalog (headless logic tests) treats every card as
        /// a guy, matching the vanilla test deck's guy-shaped stat lines.
        /// </summary>
        private static bool IsGuyCard(CardInstance card)
        {
            var def = FindDefinition(card.DefinitionId);
            return def == null || def is GuyCardDefinition;
        }

        /// <summary>
        /// What an empty draw pile produces instead of a card. There's no
        /// reshuffle and no fatigue in this game: run dry and you keep drawing
        /// forever, just off the bottom of the barrel.
        ///
        /// AnyHero is deliberately left off, so the barrel is the hero's OWN
        /// pool. Decks are ten cards, so this fires every turn from mid-match
        /// on — unfiltered it was the single biggest source of off-class cards
        /// in the game, and it looked exactly like the shop leaking.
        /// </summary>
        private static readonly ConjureSpec EmptyDeckDraw = new ConjureSpec
        {
            Count = 1,
            RarityFilter = ConjureRarityFilter.Exactly,
            Rarity = Rarity.Common,
        };

        /// <summary>
        /// Takes the top card of the draw pile, or — when the pile is empty —
        /// conjures a random common instead. A conjured card emits
        /// CardConjuredEvent rather than CardDrawnEvent, because it came from
        /// the catalog and not from anything the player built.
        /// </summary>
        private static void DrawCard(GameState state, Player player, List<GameEvent> events)
        {
            // Checked first: a full hand stops a draw whether or not the pile
            // has anything left, so an empty pile can't conjure past the cap.
            if (player.cardsInHand.Count >= MaxHandSize) return;

            if (player.Deck.Count == 0)
            {
                ConjureFromSpec(state, player, EmptyDeckDraw, events);
                return;
            }

            var card = player.Deck[0];
            player.Deck.RemoveAt(0);
            player.cardsInHand.Add(card);
            events.Add(new CardDrawnEvent(player.Id, card.InstanceId));
        }

        private static void EmitSlotChanged(GameState state, List<GameEvent> events)
        {
            events.Add(new SlotChangedEvent(
                state.SlotIndex,
                state.CurrentSlotType.ToString(),
                state.ActivePlayerId));
        }
    }
}
