using Game.Core.Commands;

namespace Game.Core.Events
{
    public abstract record GameEvent;

    public record GameStartedEvent(int Seed) : GameEvent;
    public record GameEndedEvent(int WinnerId) : GameEvent;
    public record RotationStartedEvent(int RotationIndex) : GameEvent;
    public record SlotChangedEvent(int SlotIndex, string SlotType, int ActivePlayerId) : GameEvent;

    public record CardDrawnEvent(int PlayerId, int CardInstanceId) : GameEvent;
    /// <summary>DefinitionId rides along so the client can show the opponent what
    /// was cast — the card itself has already left every zone.</summary>
    public record SpellCastEvent(int PlayerId, int CardInstanceId, int TargetCardInstanceId, int TargetPlayerId,
                                 string DefinitionId = null) : GameEvent;

    /// <summary>A card spawned directly into hand from the catalog — distinct
    /// from CardDrawnEvent, which takes one off the top of the owner's deck.</summary>
    public record CardConjuredEvent(int PlayerId, int CardInstanceId, string DefinitionId, int Cost) : GameEvent;
    /// <summary>A fresh card shuffled into a player's deck from the catalog
    /// (e.g. Clutter planted by an enemy ability).</summary>
    public record CardAddedToDeckEvent(int PlayerId, int CardInstanceId, string DefinitionId) : GameEvent;
    public record CardPlayedEvent(int PlayerId, int CardInstanceId, int LaneIndex, int SlotIndex) : GameEvent;
    public record CardDiedEvent(int CardInstanceId, int LaneIndex, int SlotIndex, int KillerId) : GameEvent;
    public record CardMovedEvent(int CardInstanceId, int FromLane, int FromSlot, int ToLane, int ToSlot) : GameEvent;

    public record PlayerDamagedEvent(int PlayerId, int Amount, int DamageTaken) : GameEvent;
    /// <summary>A direct, non-combat loss of player health (e.g. Blood Price).
    /// Distinct from PlayerDamagedEvent on purpose: it is a life PAYMENT, not damage
    /// So no future "when the player takes damage" reactions).</summary>
    public record PlayerLostHealthEvent(int PlayerId, int Amount, int RemainingHealth) : GameEvent;
    public record PlayerHealedEvent(int PlayerId, int Amount, int DamageHealed) : GameEvent;
    public record CardDamagedEvent(int CardInstanceId, int Amount, int DamageTaken) : GameEvent;
    /// <summary>A combat hit that was avoided entirely by the dodge keyword. Emitted
    /// INSTEAD of CardDamagedEvent, so a dodge is visibly different from a hit that
    /// armour happened to absorb (which stays silent, as it always has).</summary>
    public record CardDodgedEvent(int CardInstanceId, int AttackerCardId, int DamageAvoided) : GameEvent;
    public record CardHealedEvent(int CardInstanceId, int Amount, int DamageHealed) : GameEvent;
    public record CardBuffedEvent(int CardInstanceId, int AttackChange, int HealthChange) : GameEvent;
    /// <summary>A card's energy cost moved (spellcheapen's discount, spelltax, or
    /// either being undone). Change = new cost minus old.</summary>
    public record CardCostChangedEvent(int CardInstanceId, int OwnerId, int NewCost, int Change) : GameEvent;
    public record CardGainedAbilityEvent(int CardInstanceId, string AbilityId, int X) : GameEvent;
    /// <summary>SourceCardId: the guy whose ability made the gold (goldgen, goldsteal), or -1.</summary>
    public record GoldGainedEvent(int PlayerId, int GoldGained, int SourceCardId = -1) : GameEvent;
    public record GoldLostEvent(int PlayerId, int GoldLost) : GameEvent;

    public record CombatResolvedEvent(int LaneIndex) : GameEvent;
    /// <summary>One combat swing, emitted just before its damage events (so the
    /// client can play the lunge, then the hit). Target: a guy (TargetCardId), the
    /// enemy hero (TargetPlayerId), or both -1 for a lane-wide pierce swing.
    /// Wave: 0 = front phase, 1 = back phase — swings in the same lane + wave (one
    /// per side per round) land simultaneously, and the client lunges them together.</summary>
    public record CardAttackedEvent(int AttackerId, int LaneIndex, int TargetCardId, int TargetPlayerId,
                                    int Wave = 0) : GameEvent;
    /// <summary>Overkill carrying a swing's excess onward: from the guy it went
    /// through (FromCardId) into the next guy behind it (ToCardId), or — once no
    /// living guy is left behind — into the enemy hero (ToPlayerId, ToCardId -1).
    /// Emitted just BEFORE the damage it causes, so the client can fly the excess
    /// from one to the other and land the hit on arrival.</summary>
    public record OverkillSpilledEvent(int AttackerId, int FromCardId, int ToCardId, int ToPlayerId,
                                       int Amount) : GameEvent;
    public record EventTriggeredEvent(string EventId) : GameEvent;

    public record LaneAssignedEvent(int LaneIndex, string LaneTypeId) : GameEvent;
    public record LaneEffectTriggeredEvent(int LaneIndex, string LaneTypeId) : GameEvent;

    public record ShopRefreshedEvent(int PlayerId) : GameEvent;
    public record CardGrantedEvent(int PlayerId, int CardInstanceId, string DefinitionId, string Zone) : GameEvent;
    public record CardRemovedFromDeckEvent(int PlayerId, int CardInstanceId, int Cost) : GameEvent;
    /// <summary>A player now owes hand choices (totals outstanding after this).</summary>
    public record HandChoiceRequiredEvent(int PlayerId, int Discards, int TopDecks, int BottomDecks) : GameEvent;
    public record CardDiscardedEvent(int PlayerId, int CardInstanceId) : GameEvent;
    public record CardPutOnTopOfDeckEvent(int PlayerId, int CardInstanceId) : GameEvent;
    public record CardPutOnBottomOfDeckEvent(int PlayerId, int CardInstanceId) : GameEvent;
    /// <summary>A player's hand choices ran out of time and were made at random.</summary>
    public record HandChoiceTimedOutEvent(int PlayerId) : GameEvent;
    /// <summary>A player now gets to search their deck (tutor picks outstanding).</summary>
    public record TutorRequiredEvent(int PlayerId, int Picks) : GameEvent;
    public record CardTutoredEvent(int PlayerId, int CardInstanceId) : GameEvent;
    /// <summary>A player now has to put cards onto the enemy's board (Rubble Master).</summary>
    public record EnemyPlacementRequiredEvent(int PlayerId, int Picks) : GameEvent;
    /// <summary>A fresh card put straight onto a player's board by their ENEMY
    /// (Rubble Master's Clutter). PlayerId = the board's owner (who now controls it);
    /// PlacedById = the player who put it there.</summary>
    public record CardPlacedOnBoardEvent(int PlayerId, int CardInstanceId, int LaneIndex, int SlotIndex, int PlacedById) : GameEvent;

    /// <summary>A dev-tools action went through (see DevCommand); Text says what it did.</summary>
    public record DevActionEvent(string Text) : GameEvent;
    public record PackOpenedEvent(int PlayerId, string PackId, int Cost, int[] CardInstanceIds) : GameEvent;
    public record PackResolvedEvent(int PlayerId, string PackId, int KeptCount) : GameEvent;

    /// <summary>A content gap a pack hit while rolling — a slot that matched no
    /// cards, or a rarity weight no card can satisfy. Not a player-facing
    /// problem and never a rejection: the pack still opens. It exists so the
    /// dev panel and the pack audit can show which filters have nothing behind
    /// them, since v2 has no fallbacks by design (docs/PACKS_DESIGN.md).
    ///
    /// PackId is empty when the gap is in the SHOP lineup rather than inside one
    /// pack — a slot whose pool matched nothing, or an unreachable tier weight.</summary>
    public record PackContentWarningEvent(int PlayerId, string PackId, string Detail) : GameEvent;

    /// <summary>A shop slot now holds a different pack (RerollShopSlotCommand,
    /// or an effect that rerolled or bumped it). Cost is the reroll charges
    /// spent — 0 when an effect paid for it.</summary>
    public record ShopSlotRerolledEvent(int PlayerId, int SlotIndex, string FromPackId,
                                        string ToPackId, int Cost) : GameEvent;

    public record AugmentOfferedEvent(int PlayerId, string[] OptionIds) : GameEvent;
    public record AugmentSelectedEvent(int PlayerId, string AugmentId) : GameEvent;

    /// <summary>A player's turn to draft has begun in the keep-4-cut-4 ceremony,
    /// with their fixed set of offer instance ids (shown one at a time).</summary>
    public record DraftStartedEvent(int PlayerId, int[] OfferInstanceIds) : GameEvent;
    public record DraftCardKeptEvent(int PlayerId, int CardInstanceId) : GameEvent;
    public record DraftCardCutEvent(int PlayerId, int CardInstanceId) : GameEvent;
    /// <summary>The whole ceremony is over; the match proper is about to begin.</summary>
    public record DraftCompletedEvent() : GameEvent;

    public record CommandRejectedEvent(Command Command, string Reason) : GameEvent;

    public record EnergyChangedEvent(int PlayerId, int NewEnergy, int NewCap) : GameEvent;

}