using Game.Core.State;

namespace Game.Core.Commands
{

public abstract record Command(int PlayerId);

/// <summary>Draft defaults false: the direct-resolver path (tests, headless
/// tools) starts straight into turn 1, as it always has. Real matches pass
/// Draft=true (see LocalGameServer.StartNewGame) to run the keep-4-cut-4
/// opening ceremony before the first turn. TestMode (local hot-seat only, see
/// GameController.StartLocalMatch) unlocks testing aids like the Test Pack.</summary>
/// <summary>SimultaneousDraft: both players make their keep/cut picks at once on
/// one shared timer (online, two screens); false = one after the other (hot-seat).
/// Looks: each player's equipped arts and hero skin, by player id (cosmetic).</summary>
public record StartGameCommand(int Seed, string[] HeroIds = null, bool Draft = false, bool TestMode = false,
                               bool SimultaneousDraft = false, PlayerLook[] Looks = null) : Command(-1);

/// <summary>
/// Plays a card from hand. Guys use LaneIndex/SlotIndex to pick where they
/// stand. Spells use the Target fields instead: exactly one of
/// TargetCardInstanceId / TargetPlayerId is set (or neither, for a spell that
/// needs no target). -1 means "not targeting that kind of thing".
/// Spells ignore LaneIndex/SlotIndex, except one that moves its target (Shadow
/// Step), where they name the exact slot it goes to.
/// SacrificeCardInstanceId: the caster's own guy that dies to pay for a spell
/// with SacrificeGuy (Ritual Dagger); ignored by every other card.
/// </summary>
public record PlayCardCommand(
    int PlayerId,
    int CardInstanceId,
    int LaneIndex,
    int SlotIndex = -1,
    int TargetCardInstanceId = -1,
    int TargetPlayerId = -1,
    int SacrificeCardInstanceId = -1
) : Command(PlayerId);

/// <summary>Ends the player's current action slot. SlotIndex / RotationIndex say
/// WHICH one was on screen when they clicked: a player can have two slots in a
/// row, so online a double click would otherwise end both and skip their spells.
/// -1 = "whatever slot it is now" (tests, headless tools).</summary>
public record EndPhaseCommand(int PlayerId, int SlotIndex = -1, int RotationIndex = -1) : Command(PlayerId);

public record RemoveCardFromDeckCommand(int PlayerId, int DeckCardInstanceId) : Command(PlayerId);
public record EndShopCommand(int PlayerId) : Command(PlayerId);

/// <summary>Buys and opens a card pack (see Game.Core.Packs.PackCatalog). Its
/// cards wait in Player.OpenPack until a ResolvePackCommand; only one pack can
/// be open at a time.
///
/// SlotIndex names which SHOP SLOT was clicked, and is what the shop sends: the
/// same pack can sit in a free slot and a paid one, so a pack id alone does not
/// say what to charge or whose stock to spend. -1 means "any slot holding this
/// pack that still has stock", which is what dev tools and tests want.</summary>
public record BuyPackCommand(int PlayerId, string PackId, int SlotIndex = -1) : Command(PlayerId);

/// <summary>Spends one of THAT SLOT's reroll charges
/// (PackStockEntry.RerollsLeft) to roll a different pack into it. Refused —
/// without spending the charge or touching the RNG — if the slot has none left
/// or has no other pack it could hold.</summary>
public record RerollShopSlotCommand(int PlayerId, int SlotIndex) : Command(PlayerId);

/// <summary>Finishes the open pack: the listed cards (any of them, or none —
/// an empty list skips the pack) go into the deck, the rest are discarded.</summary>
public record ResolvePackCommand(int PlayerId, int[] KeepCardInstanceIds) : Command(PlayerId);

/// <summary>The open pack's current selection (the whole set, sent on every
/// click). Changes nothing yet — but if the shop timer runs out with the pack
/// still open, exactly these cards are added (see CommandResolver.LeaveShop).</summary>
public record SelectPackCardsCommand(int PlayerId, int[] CardInstanceIds) : Command(PlayerId);

/// <summary>Picks one of the three augments offered this phase. AugmentId must
/// be one of the player's own current offers.</summary>
public record SelectAugmentCommand(int PlayerId, string AugmentId) : Command(PlayerId);

/// <summary>Polled by every client's GameController.Update() while the augment
/// timer runs; a no-op unless the resolver's own clock confirms the window has
/// closed, so it's safe to submit speculatively and repeatedly. On expiry it
/// picks FOR anyone who hasn't chosen — nobody stalls the rotation by walking
/// away from the screen. No PlayerId: it resolves the phase for both players.</summary>
public record ForceEndAugmentCommand() : Command(-1);

/// <summary>Polled by every client's GameController.Update() while the shop's
/// timer is running (see CommandResolver.ShopTimeLimitSeconds); a no-op unless
/// the resolver's own clock confirms the deadline has actually passed, so it's
/// safe to submit speculatively and repeatedly. No PlayerId — it advances the
/// rotation for both players at once, like Combat/Event settling on their own.</summary>
public record ForceEndShopCommand() : Command(-1);

/// <summary>Keeps the card currently on offer in the keep-4-cut-4 ceremony,
/// adding it to your deck. CardInstanceId must match the card actually on
/// offer right now (a stale click from a redraw race is rejected, not
/// misapplied). Only the current drafter (GameState.DraftingPlayerId) may act.</summary>
public record KeepDraftCardCommand(int PlayerId, int CardInstanceId) : Command(PlayerId);

/// <summary>Cuts the card currently on offer in the keep-4-cut-4 ceremony — it
/// is discarded and never enters play. Same guards as KeepDraftCardCommand.</summary>
public record CutDraftCardCommand(int PlayerId, int CardInstanceId) : Command(PlayerId);

/// <summary>Makes one owed hand choice (see Player.PendingDiscards / PendingTopDecks):
/// the card is discarded if a discard is owed, otherwise put on top of the deck.
/// Allowed at any time, not just on your turn.</summary>
public record ChooseHandCardCommand(int PlayerId, int CardInstanceId) : Command(PlayerId);

/// <summary>Takes one owed tutor pick (Player.PendingTutors): the chosen card moves
/// from the player's deck to their hand, then the deck is shuffled.</summary>
public record ChooseTutorCardCommand(int PlayerId, int CardInstanceId) : Command(PlayerId);

/// <summary>Makes one owed enemy-board placement (Player.PendingEnemyPlacements, e.g.
/// Rubble Master's Clutter): the card goes into that empty slot on the ENEMY's side.</summary>
public record ChooseEnemySlotCommand(int PlayerId, int LaneIndex, int SlotIndex) : Command(PlayerId);

/// <summary>Polled by every client while someone owes hand choices; a no-op until
/// that player's HandChoiceDeadlineUtc has passed by the resolver's own clock, then
/// it makes their remaining choices at random. No PlayerId (system command).</summary>
public record ForceEndHandChoicesCommand() : Command(-1);

/// <summary>
/// Dev tools (the F1 panel). Refused unless GameState.TestMode — local test
/// matches only, never online. PlayerId -1 = both players. Actions:
///   "gold"/"addgold" (Value), "energy" (Value = cap, refilled), "health" (Value),
///   "draw" (Value cards), "give" (Arg = card id, into hand),
///   "skipdraft", "goto" (Arg = Shop | Augment | Event | Combat | Turn),
///   "addpack" (Arg = pack id: a free one on the shop shelf, opening the shop
///   if needed), "simpack" (Arg = pack id, Value = runs), and the shop-slot effects
///   "rerolls" (Value = charges on every slot, plus the standing bonus),
///   "rerolls2" (the same on 2 random slots), "packstock" (Value added to every
///   unlocked slot), "rerollshop", "bumpshop" (Value = tiers).
/// </summary>
public record DevCommand(int PlayerId, string Action, int Value = 0, string Arg = null) : Command(PlayerId);

/// <summary>Polled by every client's GameController.Update() while the draft
/// timer runs; a no-op unless the resolver's own clock confirms the current
/// drafter's window has closed, so it's safe to submit speculatively and
/// repeatedly. On expiry it auto-keeps the next (remaining-keeps) cards for the
/// current drafter and cuts the rest, then moves on — nobody stalls the match
/// by walking away. No PlayerId: the resolver applies it to whoever's drafting.</summary>
public record ForceEndDraftCommand() : Command(-1);
}
