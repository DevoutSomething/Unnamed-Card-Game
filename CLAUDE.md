# CLAUDE.md — Unnamed Card Game

A Unity (6000.4, URP) 2-player lane-battler card game, local hot-seat or online. Cards are guys
(4 lanes × front/back slots) or spells. Each hero has two archetypes that decide which cards it
can be offered. `CHANGELOG.md` is the history; this file is the working guide.

## Architecture (the one rule: Core decides, Client displays)

- **`Assets/Scripts/Core/`** — game rules, no scene dependencies.
  - `Server/CommandResolver.cs` (+ `CommandResolver.GuyTriggers.cs`) — **the referee**. Every
    change is a `Command` (`State/Commands.cs`) resolved into `GameEvent`s
    (`State/GameEvents.cs`). Rejections are `CommandRejectedEvent`, never exceptions. Also
    `CombatResolver`, `MutationHelper`, `ContinuousStats`.
  - `State/GameState.cs`, `State/Player.cs`, `CardInstance.cs` — the whole match state.
    `State/RotationDefinition.cs` — the turn table.
  - `Server/CardPoolRoller.cs` — what a hero can be offered. `Packs/`, `Server/PackRoller.cs`,
    `Server/ShopRoller.cs` — packs and shop.
  - `Abilities/` — definitions + `AbilityRuntime.Sum(...)` (in `AbilityDatabase.cs`).
  - `State/MatchEventCatalog.cs`, `State/LaneCatalog.cs` — hardcoded catalogs.
- **`Assets/Scripts/Client/`** — `GameController` (entry point; online flow in
  `GameController.Online.cs`, sacrifice picking in `GameController.Sacrifice.cs`) and `View/*`
  (all UI built from code). Views never contain rules. Screens: `LobbyView` (main menu, Play, Play
  Online), `LocalLobbyView`, `RoomView`, `CollectionView`, `HeroesView`, `BoardView` (the match).
  `GameController` owns moving between them. Shared parts: `UiKit`, `UiDropdown`, `HeroSeatView`
  (a seat in either lobby), `EnergyOrb`. `CollectionFilter` is plain logic, so it's unit-tested.
- **`Assets/Scripts/Net/`** — online play. **`ScriptableObjects/`** — `CardDefinition`
  (+ Guy/Spell) and loaders. **`Editor/`** — pipelines, and NUnit EditMode tests in `Editor/Tests/`.

## Networking

Host-authoritative, 2 players, over LAN (TCP 7777) or Unity Relay.
- `GameController` picks the `IGameServer`: `LocalGameServer`, `NetworkHostServer` (host =
  **player 0**, runs the resolver) or `NetworkClientServer` (guest = **player 1**, resolves nothing).
- The host resolves every command, then sends the guest the **entire** `GameState` + that
  event batch. No prediction, no deltas.
- `NetworkHostServer.IsAllowedFromGuest` filters guest commands: `PlayerId == 1`, and never
  `StartGame` / `Dev` / `ForceEnd*`. **A new system-only command must be added to that list.**
- The guest makes one move at a time: every player action goes through `GameController.Act`,
  which refuses while `AwaitingHost`.
- **Serialization** (`NetJson`): new `Command`/`GameEvent`/`NetMessage` records need no
  registration. Public settable properties and fields on `GameState`/`Player`/`CardInstance`
  travel automatically; computed get-only ones don't. Asset references can't (`[JsonIgnore]`).
- **The guest rebuilds state from JSON, so two lists never share a `CardInstance`**: compare
  by `InstanceId`, never by reference or `Contains`.
- **Fingerprint** (`NetProtocol`): hashes `Version` + all content; a mismatch can't join. **Bump
  `NetProtocol.Version`** (now **22**) when adding a command/event/message/state field an older
  build couldn't follow. Content hashes itself, so both players need the same Import All. A new
  card field must be added to the hash.
- **Timers** are `DateTime` stamps from the **host's** clock, rebased on the guest. Deadlines are
  enforced by `ForceEnd*Command`s sent only by the authority (host / local).
- `INetLink.Send` never blocks. `Application.runInBackground` must stay true: the host's Update
  resolves both players' moves. A dropped guest can rejoin; a host crash ends the match.
- Relay needs the project linked to Unity Cloud with Relay + Authentication on; otherwise
  rooms are LAN-only and say so.
- Online is **never** `TestMode`. It is not hidden-info safe (the guest receives both hands);
  the fix belongs in `NetworkHostServer.BuildViewFor` and is deliberately left for later.

**Online-safe feature checklist:**
1. Put the rule in `CommandResolver` behind a `Command`, never in a view.
2. Keep new state in public fields / settable properties.
3. Use the acting player's id (`ShopViewerId` / `ActingPlayerId`), never "player 0".
4. Client-side-only gating must be safe if skipped; timed polls go through the `authority`
   check in Update.
5. Bump `NetProtocol.Version` if old builds can't follow.
6. Cover it in `Editor/Tests/NetworkTests.cs`: guest state must equal
   `NetJson.Serialize(host.State)` apart from the `*Utc` stamps.

## Content pipeline (JSON is the source of truth)

- `Assets/GameData/`: `cards/<cardId>.json` (filename must equal `cardId`), `abilities.json`,
  `heroes.json` (exactly 2 archetypes each), `augments.json`, `borders.json` (one per rarity),
  `skins.json`.
- **Nothing is live until the user runs `Cards ▸ Pipeline ▸ Import All` in Unity.** Always say
  when a change needs it. (Packs don't.)
- **A card does nothing in game but its JSON is right?** Its baked `.asset` is stale (a merge can
  drop fields). `python tools/carddata.py` lists such cards under DRIFT; Import All fixes them.
- **Import never deletes**: a removed or renamed card leaves an orphan `.asset` that the game
  still loads. Delete the old `Assets/Resources/Cards/*.asset` + `.meta`.
- **Abilities have no event bus.** Call sites ask `AbilityRuntime.Sum(card, TRIGGER, EFFECT,
  TARGET)`, so the triple IS the behaviour. **A triple no call site asks for loads cleanly and
  does nothing, with no error.** `carddata.scan_wired()` finds the wired ones by reading the C#;
  a new call-site shape must be taught to it (`self_check()` catches a miss). `turndraw`,
  `energyboost`, `armyboost` and `packluck` work on augments only.
- Conjure filters that match nothing conjure nothing, silently.

```
python tools/card_editor.py       # Card Studio, the GUI (pip install tkinterdnd2)
python tools/cards.py validate | list | new | set | batch | rename
python tools/cards.py art         # which cards still need real artwork; --real lists the finished ones
python tools/carddata.py          # self-check: wired abilities, and baked assets that don't match the JSON
python tools/cost_check.py        # audit; --over --under --rarity --type --explain <id>
python tools/cost_check.py --apply-gold | --apply-bounty     # preview; add --write to apply
python tools/gen_placeholder_art.py    # only fills in missing art; --force redoes placeholders only
python tools/pack_editor.py       # Pack Studio
python tools/gen_packs.py         # packs -> C#
python tools/run_tests.py         # smoke tests; `full` for every test, --import to Import All first
```

Card Studio writes `tools/PENDING_ABILITIES.md`, the list of unwired abilities. JSON house style
is in `tools/carddata.py`: 2-space, CRLF, canonical key order, defaults omitted.

### Card art, skins and text
- **An art = a picture + an optional entry in `skins.json`** with the same `cardId` + `artId`. It
  changes looks and names, never rules, so it isn't in the fingerprint. Plain alt art = just
  `art/cards/knight_01__alt.png`. All fields but the ids are optional: `hero` (a hero skin), `name`,
  `flavor`, `layout`, `hide`, `focusX`/`focusY`. No picture yet = the base art's picture.
- **Which art shows**, first match wins: the player's pick for that hero → the hero's own version →
  their pick for all heroes → `CardInstance.ArtId` (only F1 sets it) → `base`. So a hero version is
  on by default and picking `base` for that hero turns it off.
- **Picks live in `CosmeticLoadout`** (PlayerPrefs, this machine only; local P1 and P2 share it).
  Everything counts as unlocked. At match start `LookFor(hero)` flattens it into `Player.Look`
  (`PlayerLook`: hero skin + cardId → artId), which is public state, so both online players see
  each other's. Never put an art on a card as it's created: the look covers every card by itself.
- **To draw a card outside a match**: `CardFactory.Preview(def, artId)`.
- **Heroes** (`heroes.json`): `summary`, `tags` and `skins: [{skinId, name}]` are display only (not in
  the fingerprint). Pictures are `Assets/Resources/UI/heroes/<heroId>__<skinId>.png`, `base` for the
  normal look; a missing one falls back (`HeroPortraits`). `base` is never listed in `skins`.
- **The text box writes itself** (`CardText.cs`): one line per ability, then the card's
  `description`, then the flavor text. A `description` holds ONLY what abilities can't say (spell
  effects, a conjure, "Aquatic."). `cards.py validate` warns.
- **Only basic abilities are keywords** ("Defend 2", "Pierce", "Dodge 50%"): the nine in
  `CardText.Keywords`. Every other ability prints its sentence from `abilities.json`. A new ability
  is a sentence unless it is a simple combat rule many cards share.
- **What a keyword does is written in one place**: the explanation that opens when it's clicked.
  `CardPreviewLayer`: hover = big copy + stats, text and keywords; click pins it, then each keyword
  or created card is a button. Where a left click already picks the card, a right click pins
  (`Attach(pinOnClick: false)`). An `EffectRow.Label` is a name only, never a sentence.
- A renamed card always shows its real name too. `hide` (`name`, `cost`, `rules`, `stats`, `frame`)
  never hides the truth: attack/health always show in play (`Spawn(..., inPlay: true)`), and a
  hidden number appears once it differs from the card's normal one.
- **Layouts** (`default`, `fullart`, `fullcard`) are a table in `Editor/CardViewPrefabBuilder.cs`.
  Never edit the card prefabs by hand: change the table, run `Cards ▸ Setup ▸ Build Card Layouts`.
- Frame colour = rarity; class isn't drawn on the card. Rarity colours live in `CardPalette.cs`, with
  a copy in `gen_placeholder_art.py`.
- Real art or filler? `gen_placeholder_art.art_status()` compares pixels with `PLACEHOLDER_PRINTS`;
  a redrawn placeholder needs its new print added. `ArtImportRules.cs` sets import settings itself.
- Panels read over other things must be fully opaque: in linear space even 97% shows smudges.

### Costing (`tools/cost_check.py`)
Advisory only: it never blocks, and no C# reads its dials, so retuning needs no Import All.
Writing `goldCost` / `killRewardGold` does (both are fingerprinted).

    value(n) = base + per*(n-1) + ramp*(n-1)*(n-2)/2
    cost     = stats + effects - drawbacks
    budget   = value(energy+1) x rarity (1 / 1.5 / 2 / 2.5 / 3), snapped to 5

- Ability dials (`costBase`/`costPerX`/`costRamp`) sit on each ability in `abilities.json`;
  everything else, spell fields included, is in `tools/costing.json`.
  **Never add a non-ability entry to `abilities.json`**: it would change the fingerprint.
- Shop price = a card's **cost**, not its budget, so rarity doesn't predict price. Kill bounty =
  50/40/35/30/30 % of cost by rarity, paid on **combat** kills only.
- The dials aren't fitted to the existing cards, so many flagged cards is normal. Conjure
  filters and `spellTarget` aren't priced.
- A big Blood Price can push a card's cost below 0 (Bloodbound Killer). Price those by hand:
  `--apply-gold --write` would write the negative number.

### Recipes
- **New card**: JSON → `cards.py validate` + `cost_check.py` → placeholder art → Import All.
- **New ability**: add any new `AbilityTrigger`/`AbilityEffect`/`AbilityTarget` value, wire the
  call site in Core, add it to `abilities.json` with cost dials (`cardId` if it creates cards),
  and describe it in `CardPreviewLayer` if the hover needs it.
- **Token**: tag `"token"` → never offered, conjured or drawn from an empty deck.
- **Spells have no ability list**; they use fields on `SpellCardDefinition` (`damageAmount`,
  `drawCount`, `tutorCount`, `lifeCost`, `destroy`, `sacrifice`, `summonEachLaneCardId`,
  `enemyDeckCardId`, …). `"spellTarget": "MoveFriendlyGuy"` imports as `FriendlyGuy` + `MoveTarget`:
  the spell moves its target to the lane/slot in the `PlayCardCommand` (picked with `SlotPicker`).
- **New rarity**: `Common < Rare < Epic < Mythic < Legendary` is an **ordinal enum stored as
  ints in `.asset` files**. Inserting one shifts the rest: renumber the assets (card `Rarity`,
  borders' `RarityForDefault`, conjure filters) and update CardPoolRoller, PackRoller,
  CardPalette, `tools/packs/model.py`, `cards.py`, `tools/costing.json`, `borders.json`,
  `gen_placeholder_art.py`.

## Card packs

**`docs/MAKING_PACKS.md` is the manual. Read `docs/PACKS_TOWIRE.md` before assuming a pack
field does anything.**

- Source is `tools/packs/catalog.py` → `gen_packs.py` → `PackCatalog.Generated.cs` (never edit
  it). Hand-written packs go in `PackCatalog.Manual.cs`. No JSON, no Import All.
- All pack and shop randomness goes through `state.Rng`.
- **No fallbacks**: an unreachable weight is dropped, an unmatched slot stays empty, and both
  raise `PackContentWarningEvent`.
- Stock, price and rerolls belong to the shop **slot**, not the pack. The lineup is state
  (`Player.PackStock`): `ShopView` renders it and must never decide which packs exist.
- `ShopSlotEffects` is the only thing that changes a lineup after it is rolled. `AddPack` tiles
  have a `SlotIndex` past the authored slots, so never index `PackCatalog.ShopSlots` unchecked.
- Prices are computed per hero: use `PriceFor(state, player)`, not `GoldCost`.
- A player's real rarity odds are `PackRoller.WeightsFor(slot, player)` (Lucky bends them), not
  `slot.Weights`. Prices stay on the authored weights.
- `tools/packs/cardmatch.py` mirrors `CardFilter.Matches`; change both together.

## Rules checkpoints

- **Rotation**: `P0 P1 P1 P0 | Combat | P1 P0 P0 P1 | Combat | interlude`. A player's first slot in
  a stretch is guys-only, the second spells-only. Interludes cycle Augment → Shop → Event → Shop.
- **Events** need no input, except one with `FreePackForEach` (Bountiful): the match parks on the Event
  slot until both packs are dealt with, using the shop's pack commands, timer (`ShopDeadlineUtc`,
  60 s) and screen. Code that walks a match past an event must resolve those packs.
- **Draw step**: at the top of each stretch both players draw 1 (+ `DrawStep` augments), except
  in the opening stretch.
- **After each combat**: owed hand choices → `StartNewEnergyBlock`: refill, max energy +1, income →
  `AfterCombat` effects → lane upkeep (mining, then Volcanic Vent) → next slot. The 2 s pause before
  the next turn is client-side only.
- **`AfterCombat` effects** (growth, regen, hero regen, gold gen/steal, Dark Pact, bleed, Dividends;
  `ApplyAfterCombatEffects`) fire for **both** players, twice per rotation. **There is no start-of-turn
  trigger**: a card that says "start of turn" means this. Both dying here is a draw.
- **Numbers** (mostly consts in `CommandResolver`): hero health 30, opening hand 4, hand cap 9
  (when full, draws stay in the deck and conjures are lost), deck 10, random starter decks max 3
  spells. 100 starting gold (dealt in `HandleStartGame`, not the `Player` ctor), income 50 + 20 per
  rotation after each combat. Timers: shop 60 s, draft 60 s, augment 30 s, hand choice 15 s.
- **Draft**: 8 offers, keep 4, cut 4. Odds Rare 75 / Epic 15 / Mythic 10. Simultaneous online,
  sequential hot-seat.
- **Shop**: packs only, plus deck thinning (25 gold, +5 per removal, reset each visit; ask
  `CommandResolver.NextRemoveCost`). 5 slots: the free pack + 4 random different ones. A pack still
  open at the timeout is submitted with the current selection.

**Who can be offered a card** (`CardPoolRoller.ClassifyForPlayer`; used by draft, `hero_pool`
pack slots, starter decks, conjures, empty-deck draws), in this order:
1. `heroes: [...]` set → only those heroes; archetypes are ignored.
2. No real class → everybody.
3. `archetypeMatch`: `"All"` (default) needs every listed class, `"Any"` needs one.

Tokens are never offered. Never pad a class with `Colorless`: it is stripped. A player with no
hero or archetypes is *unconfigured*, so `HasPool` turns narrowing off (tests rely on this).
Conjures use the pool unless `conjure.anyHero`. An empty deck conjures a Common from your pool.

**Combat** (`CombatResolver`) is simultaneous per lane: every guy swings, then the dead are removed.
- A guy killed this round still swings, but double tap's extra swing needs it to survive round 0.
  Thorns land after all swings.
- Defend reduces **all** damage to a guy (attacks, spells, thorns, lanes), not just combat. Damage it
  fully absorbs is no hit at all: no event, no Enrage.
- Dodge: X is in **tens of percent**, combat hits only, rolled after armour; a dodged hit gives no
  thorns or overkill.
- Overkill carries to the guys behind, then the hero. Pierce never overkills.
- Lifesteal heals the attacker's **hero**, even if the attacker died in the exchange. It never
  revives a dead hero.
- Bloodlust (`OnAttack`) counts once per swing that dealt damage, after the round.
- Enrage (`OnDamaged` / `BuffAttack`) counts every hit survived, from any source.

**Effects**
- Hand choices (discard / top-deck / bottom-deck), tutors and enemy-board placements are owed on
  `Player.Pending*` and block that player's actions (`HasPendingChoice`). Only hand choices are
  timed.
- Paying life (Blood Price, `lifeCost`, bleed, Dark Pact) is not damage, but it can kill you and
  it does count as losing health: `Player.HealthLosses` goes up once per loss, which feeds Frenzy.
- `destroy` and `sacrifice` set health to 0: not damage, no kill gold. A sacrifice is chosen with
  the cast (`PlayCardCommand.SacrificeCardInstanceId`) and can't be the spell's own target.
- `summonEachLaneCardId` guys are put into play, not played: no `OnPlay`, no Restless. Front slot
  first, then back; a full lane gets nothing.
- Continuous effects (`bulk`, `spite`, spell-cost auras) are recomputed after every command in
  `ApplyContinuousEffects`. `ContinuousStats.Sync` does the same for Inspire, Lifebound and
  Frenzy, and also runs before each lane fights. Spell auras are set **from scratch**, never by
  deltas, because the 0 floor makes deltas lossy. `CardInstance.CurrentCost` is the one cost
  everything reads.

## Test mode & dev tools

Local matches run with `GameState.TestMode = true`, which allows dev commands and the Test Pack.
**F1** (Editor/dev builds): set gold/energy/health, draw, add any card or pack, jump to a phase,
shop slot effects, pack Test x1000. **Who am I?** prints each player's hero and card pool: check
it first when a card looks off-class (an unpicked seat defaults to the first hero).

## Verifying changes (Unity is usually open and locks the project)

1. **Tests**: `python tools/run_tests.py`, which works with Unity open: it runs them in a copy it
   keeps in the temp folder. Add `--import` when `GameData` changed since the user's last Import All.
   - **Smoke** (the default): run after every change. `SmokeTests.cs`, one short test per system on
     the real content, plus anything marked `[Category("Smoke")]`. Keep the set to about 30 seconds.
   - **Full** (`run_tests.py full`): every test. CI runs smoke, then full, on each push
     (`.github/workflows/tests.yml`); locally only when the user asks.
   - New rules get their detailed tests in the matching suite; the smoke set only gains one for a new system.
2. **Compile check**: build csc response files from `Assembly-CSharp.csproj` /
   `Assembly-CSharp-Editor.csproj` (resolve HintPaths, drop `$(…)` defines,
   `-nostdlib+ -noconfig -langversion:9.0`), **plus any `.cs` not yet in the csproj**, and run the
   .NET SDK's `csc.dll`. Output to the scratchpad.
3. **Headless**: a net10 console app referencing the built DLLs + `UnityEngine*.dll` +
   `Newtonsoft.Json.dll` can drive `CommandResolver` and invoke NUnit tests by reflection (working
   directory = project root). Anything using `ScriptableObject.CreateInstance` / `JsonUtility`
   fails with "ECall" there; only Unity can run it.
4. **Visuals**: the scratch copy can play a match and render it to PNGs in batch mode
   (`-force-d3d11`, canvases switched to a camera; unpause every frame). Shaders only compile in Unity.
5. Always tell the user what was **not** run (Test Runner, in-game visuals).

## Conventions

- Match the existing style: `///` summaries explaining *why*, plain-English comments, `const`
  knobs at the top of a class labelled "easily changeable".
- Every state mutation emits an event; client effects key off state/events, not timers.
- **New animation**: emit or enrich an event in Core (append fields with defaults), handle it in
  `BoardAnimator` (`PlayOnOldBoard` or `PlayOnNewBoard`), add it to `IsWorthAnimating`, bump
  `NetProtocol.Version`. The state is already final, so animation is display only.
- UI: wrapping text uses `UiKit.FlowLabel`, never a fixed height. Banners go through
  `BoardView.Announce` (queued).
- New MonoBehaviours go in their own file named after the class.
- Don't commit unless asked; the user commits themselves.
