using Game.Core.Commands;

namespace Game.Core.Events
{
    public abstract record GameEvent;

    public record GameStartedEvent(int Seed) : GameEvent;
    public record GameEndedEvent(int WinnerId) : GameEvent;
    public record RotationStartedEvent(int RotationIndex) : GameEvent;
    public record SlotChangedEvent(int SlotIndex, string SlotType, int ActivePlayerId) : GameEvent;

    public record CardDrawnEvent(int PlayerId, int CardInstanceId) : GameEvent;
    public record SpellCastEvent(int PlayerId, int CardInstanceId, int TargetCardInstanceId, int TargetPlayerId) : GameEvent;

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
    public record CardHealedEvent(int CardInstanceId, int Amount, int DamageHealed) : GameEvent;
    public record CardBuffedEvent(int CardInstanceId, int AttackChange, int HealthChange) : GameEvent;
    public record CardGainedAbilityEvent(int CardInstanceId, string AbilityId, int X) : GameEvent;
    public record GoldGainedEvent(int PlayerId, int GoldGained) : GameEvent;
    public record GoldLostEvent(int PlayerId, int GoldLost) : GameEvent;

    public record CombatResolvedEvent(int LaneIndex) : GameEvent;
    public record EventTriggeredEvent(string EventId) : GameEvent;

    public record LaneAssignedEvent(int LaneIndex, string LaneTypeId) : GameEvent;
    public record LaneEffectTriggeredEvent(int LaneIndex, string LaneTypeId) : GameEvent;

    public record ShopRefreshedEvent(int PlayerId) : GameEvent;
    public record CardGrantedEvent(int PlayerId, int CardInstanceId, string DefinitionId, string Zone) : GameEvent;
    public record CardBoughtEvent(int PlayerId, int CardInstanceId, int Cost) : GameEvent;
    public record CardRemovedFromDeckEvent(int PlayerId, int CardInstanceId, int Cost) : GameEvent;
    /// <summary>A dev-tools action went through (see DevCommand); Text says what it did.</summary>
    public record DevActionEvent(string Text) : GameEvent;
    public record PackOpenedEvent(int PlayerId, string PackId, int Cost, int[] CardInstanceIds) : GameEvent;
    public record PackResolvedEvent(int PlayerId, string PackId, int KeptCount) : GameEvent;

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