# What's New — orientation for anyone coming from the old repo

*If the last thing you saw was the live GitHub repo (commit `4e03253`, "tested opus out…"),
this file catches you up. Four commits land at once; together they take the project from a
compiling skeleton to a playable game. Verified before push: headless compile with zero
errors, 57/57 EditMode tests, and the card validator reporting 22 cards / 0 problems.*

## Where the repo left off

The old tip had the core scaffolding: a `GameState` with lanes/players/energy, a
`CommandResolver` handling basic commands (untested), simple combat, and a hand-authored
`Card` ScriptableObject loaded from `Assets/Resources`. No way to play, no real card
content, no tests to speak of.

## `8d636b7` — "claudes plan v1": the card pipeline skeleton

Introduces the architecture that everything since builds on: **cards are authored as JSON,
not clicked together in Unity.**

- `Assets/GameData/cards/*.json` — card data as plain JSON (4 sample cards at this point),
  plus `abilities.json` (the ability vocabulary) and `costing.json` (balance weights).
- `tools/cards.py` — a Python CLI to create/edit/validate cards from the terminal.
- `Assets/Scripts/Editor/CardPipeline.cs` — Unity menu (`Cards ▸ Pipeline ▸ Import All`)
  that bakes the JSON into `Assets/Resources` assets the game loads at runtime.
- New core pieces: ability definitions (trigger/effect/target + magnitude X),
  `CardZones` (deck/hand/lane placement rules), card skin/art/layout ScriptableObjects,
  first view classes (`CardView`, `CardViewFactory`, `CardGallery`), and a first test file.

## `a73f394` — "mvp": the game is playable

The big one (~295 files — most are Unity `.meta` files and baked card assets).

- **You can play.** Open `Assets/Scenes/Game.unity`, press Play: local hot-seat for two
  players sharing a mouse. Click a hand card, click a lane to play it, End Phase (or Space)
  to pass. Turn rotation is P0 P1 P1 P0 → combat → repeat, with an energy refill and +1 max
  energy after each combat. First hero to 0 HP loses; Play Again restarts. The whole board
  UI (`GameController` + `BoardView`) is built from code — the scene file is nearly empty.
- **Real content:** 22 cards across 5 archetypes (tank/mage/healer/assassin/bruiser), each
  with generated placeholder art and per-archetype borders (`tools/gen_placeholder_art.py`).
  Decks are 10 random Commons, seeded (set the seed on the `Game` object to reproduce).
- **Abilities are data-driven:** 18 keywords defined in `abilities.json` and resolved at
  runtime (defend, thorns, bounty, pierce, precision, doubletap, overkill, growth, heal,
  mending, regen, heroregen, goldgen, goldsteal, rob, herodamage, guydamage, draw).
  14 are live in combat; the rest await their systems.
- **Combat got its real shape:** per lane — start-of-combat wave (growth → heals →
  guy/hero damage), then front cards swing simultaneously, then back cards; overkill
  spills to the hero; deaths pay kill-reward gold to the opponent and bounty to the killer.
- **Tests:** NUnit suites under `Assets/Scripts/Editor/Tests/` (they must live in an editor
  assembly): command resolver, card system, and one test per ability keyword.
- Deleted along the way: the old hand-made `Knight.asset`, `TestCardCreator.cs`, and the
  original 4 sample cards (replaced by the 22).

## `15a19dc` — combat bookkeeping fixes

Post-MVP review pass; four gameplay-logic fixes, each with regression coverage:

- **Thorns can't erase kill credit anymore.** A card killed in the simultaneous swing still
  counterattacks; the thorns it takes back used to overwrite the record of who killed it,
  costing the real killer its gold. A corpse's death attribution is now frozen.
- **Mutual kills pay both sides fairly.** Death rewards are awarded for both sides of a lane
  *before* any corpse is removed, so a killer that died in the same trade still collects
  its bounty (previously player 0's side was swept first and lost out). *(The fix itself
  landed in the mvp commit; this commit finished the group.)*
- **One armor system.** A legacy hardcoded `"Armored"` status stacked with the data-driven
  `defend` keyword; the legacy branch is gone and the old test harness now uses `defend`.
- **One placement path.** `HandlePlayCard` re-implemented lane placement; it now goes
  through `CardZones.TryPlaceInLane` like everything else.

## Latest commit — prefab builder restored, this file

`CardViewPrefabBuilder.cs` (accidentally deleted during the MVP pass) is back: the
`Cards ▸ Setup ▸ Build Default Card Prefab` menu rebuilds the card's visual template
(art window, name, description, cost/attack/health, border frame) entirely from code —
the only way to iterate on the card's look without hand-editing the prefab.

## Getting oriented

| Where | What |
|---|---|
| `Assets/GameData/` | Source of truth: card JSON, abilities, costing, art PNGs |
| `tools/cards.py` | `py tools/cards.py validate` / `cost-check` / `set <id> field=value` |
| `Assets/Scripts/Core/` | Pure C# simulation — commands in, events out, no Unity in the logic |
| `Assets/Scripts/Client/` | `LocalGameServer` (in-process stand-in for a future real server) + UI |
| `Assets/Scripts/Editor/` | The import pipeline, scene/prefab builders, and the NUnit tests |

Day-to-day loop: edit JSON (or use `cards.py`) → Unity menu `Cards ▸ Pipeline ▸ Import All`
→ press Play. Tests: `Window ▸ General ▸ Test Runner ▸ EditMode ▸ Run All` (57 tests).

Known gaps, all deliberate for the MVP: no shop/augments/events (rotation slots exist but
pass through), no spells (all 22 cards are guys), an empty deck silently stops drawing
(no reshuffle/fatigue yet).

## Unreleased — basic online play

Closes the "both players share one machine" gap. The main menu now offers Local
(hot-seat, unchanged) alongside Host/Join over the network.

- **`Assets/Scripts/Net/`** — a small hand-rolled layer, not a networking package:
  `NetChannel` frames JSON over a raw TCP socket; `NetworkHostServer` is the host's
  own `GameController` plus the authoritative `GameState` (it runs `CommandResolver`
  for both players and broadcasts the result); `NetworkClientServer` just forwards
  the joining player's commands to the host and displays whatever comes back. Both
  implement the same `IGameServer` interface `LocalGameServer` now also implements,
  so `GameController`/`BoardView` don't know or care which kind of match they're in.
- **`LobbyView`** — code-built like `BoardView`: a main menu (name, Local/Host/Join),
  the host's waiting room (share address, wait for opponent, Start Match), and the
  joining client's connection status. `GameController` now boots into this instead
  of starting a match immediately.
- **Wire format** is Newtonsoft JSON (`com.unity.nuget.newtonsoft-json`, added to
  `Packages/manifest.json`) with a short-type-name binder for the polymorphic
  `Command`/`GameEvent`/`NetMessage` hierarchies. `GameState` needed a `[JsonConstructor]`
  (it has no default constructor) and two spots marked `[JsonIgnore]`: `Player.CardBack`
  (a ScriptableObject reference — can't cross the wire) and `Sublane.Cards` (a computed
  LINQ view over `Slots`, which is already serialized).
- **Known limitations, deliberately deferred:** the host sends the *full* GameState
  (both hands) to the client every update — fine between trusted friends, not
  hidden-information-safe against a modified client. LAN works out of the box;
  internet play needs the host to port-forward the TCP port (default 7777) and share
  their public address. No rematch over a network match yet (Play Again backs out to
  the main menu instead). Exactly one opponent slot — a second connection attempt
  gets a polite rejection, not a bigger lobby.

## Unreleased — pack system v2 (slots, filters, per-slot stock)

Replaces the hardcoded four-pack catalog with a slot-based one that is authored in
Python and compiled into C#, plus a GUI to edit it.

- **Authoring moved to `tools/packs/catalog.py`.** `python tools/gen_packs.py` emits
  `Assets/Scripts/Core/Packs/PackCatalog.Generated.cs`; Unity recompiles on its own.
  No JSON, and **no Import All** — packs are plain C# classes, not ScriptableObjects,
  so nothing has to be baked. `PackCatalog.Manual.cs` is the hand-written escape hatch.
- **A pack is a list of slots.** Each slot carries a `CardFilter` (rarity, class, hero,
  tribe, tags, card ids, energy, card type, ability, stats, deck ownership, gold), an
  optional rarity weight table, a keep mode, transmutes, and optional non-card payloads.
  Slots can repeat, link (roll once, share the card), and forbid or allow duplicates.
- **No fallback chains.** The old roller stepped down a rarity when one was missing.
  Now an unreachable weight is dropped, the rest renormalized, and the gap reported as
  `PackContentWarningEvent` — the pack stays full and the missing content stays visible.
- **Stock is per shop slot** (`Player.PackStock`), not per pack, so the same pack in two
  slots can be bought twice. A pack declares what it brings; `Player.PackStockBonus`
  (for spells/augments/guys) deepens every limited slot.
- **The shop lineup is state.** `ShopView` renders `PackStock` instead of filtering the
  catalog itself, so the view and the resolver can no longer disagree about what exists.
- **Pack Studio** (`python tools/pack_editor.py`): folding sections, searchable choice
  boxes, tag chips, hover details with pack relationships, and linked vs separate
  duplicates. Saves by rewriting `catalog.py`, refusing anything it cannot round-trip.
- **Packs are model-priced**, per hero: `price = SUM(slotEV x realization(keep) x mult)
  x markup`, snapped to 25, where `slotEV` is the average `goldCost` of the cards a slot
  can actually roll. Rebalancing a card reprices every pack holding it, and a pack with
  in-class slots genuinely costs different heroes different amounts. Only the free and
  test packs pin a price.
- **Deliberately not wired yet** — player tags, grants, keep modes in the UI, non-card
  payloads, animations. `docs/PACKS_TOWIRE.md` is the list.

## Unreleased — shop v2 (packs only, authored lineup, slot effects)

The shop stops selling individual guys and becomes a shelf of packs whose lineup is
authored rather than hardcoded.

- **No more card offers.** `BuyCardCommand`, `CardBoughtEvent`, `CardZone.Shop` and
  `Player.ShopOffers` are gone, along with the ten-offer grid. Deck thinning ("Edit
  Draw Pile") stays. The tests that went through the offers moved down to the rule they
  were really about — `CardPoolRoller`'s class and signing filter, which every hero-pool
  pack slot still uses.
- **The lineup is authored and rolled.** `set_shop(...)` at the bottom of
  `tools/packs/catalog.py` defines the slots (6 today, plus a test-only 7th); a slot
  either names a pack or holds a filtered pool, and `ShopRoller` fills it per player on
  shop entry. Pool slots roll weighted by each pack's `shop_weight`, unreachable tier
  weights are dropped and reported, and a slot that matches nothing is left out rather
  than substituted — the same no-fallback rule packs already follow.
- **Buying names the slot.** `BuyPackCommand.SlotIndex`, because the same pack can sit
  in a free slot and a paid one. A click whose slot has since been rerolled is refused
  rather than redirected. `stock=1` is now the rule for every pack but the Test Pack.
- **Shop rerolls are charges on the SLOT** (`PackStockEntry.RerollsLeft`, authored as
  `ShopSlot(rerolls=N)` and topped up by `Player.ShopRerollBonus`), not one pool per
  player — a pool could only ever mean "more rerolls", where per-slot charges let an
  effect grant one to every slot, to two random slots, or only to the slots holding a
  Premium pack. Whether a slot has anything else to roll is decided before the charge is
  spent and before any randomness is used, so a refused reroll costs nothing and shifts
  no later roll; a successful one doesn't refill the charge that paid for it.
- **`ShopSlotEffects`** is the one place a lineup changes afterwards: `AddStock`,
  `AddRerolls`, `MakeFree`, `Reroll`, `BumpTier` — each driven by an `Amount` ("all",
  "2 at random", "exactly 1") plus an optional `PackFilter` matched against the pack in
  the slot, so an effect can be about a kind of slot. Each skips locked slots. This is
  the surface spells, guy abilities, augments and tags will call; until they do,
  **F1 ▸ SHOP SLOTS** has a button for each.
- **The shop looks different.** One shelf of pack tiles across the screen, sized to
  however many slots the lineup has. Under each pack sit two little chips — `REROLL n`
  (n = **that slot's** charges) and the slot's stock (`3 LEFT` / `0 LEFT` / `NO LIMIT`)
  — so both numbers are readable without hovering anything. Hovering lifts a tile off the shelf
  with a shadow and a glow and fills a details card below it: description, the authored
  odds per rarity, where the pack draws from, that slot's stock, and its tags.
- `NetProtocol.Version` **15**.
- The dead `packPricing` block in `tools/costing.json` is removed — nothing had read it
  since packs became model-priced.

## Unreleased — who can be offered a card

Reported as "I picked Berserker and got a Thief card". The shop and draft turned out to be
filtering correctly; three other paths weren't filtering at all, and the rule itself could
only express one kind of two-class card.

- **Cards say how their archetypes are read.** New `archetypeMatch` on a card: `"All"`
  (the default) means a hero must hold *every* archetype listed, `"Any"` means one is
  enough. Heroes carry exactly two classes, so the modes only differ on a card listing two
  or more — `All` makes it hero-defining, `Any` shares it across both classes. Together
  with the existing `heroes` signing and the neutral case, that covers every shape:
  open to everyone, open to one class, open to several classes, one hero's alone.
  `All` is the enum's zero value, so **no existing card changes behaviour** (checked: zero
  card/hero pairs differ across the whole catalog).
- **An empty draw pile no longer deals from the whole game.** It conjured a random Common
  from the entire catalog; decks are ten cards, so from mid-match on *every* draw came
  through it. For a Berserker that was a 14-in-25 chance of an off-class card, every turn.
  It now draws from the hero's own Commons (11–15 per hero rather than 25).
- **Random starter decks** are pool-filtered too — five of the six heroes have an empty
  `baseDeck`, so they were opening the match holding other classes' cards. Falls back to
  the whole catalog only if a hero's pool is empty, the same last resort the draft has.
- **Conjures respect the opener's pool** unless they opt out with `conjure.anyHero`, so
  "conjure a random guy" means a random guy *you* could be offered. `arcane_surge_01` goes
  from 11 catalog-wide spells to 6–9 per hero, `conjurer_01` from 36 guys to 10–22.
- **The tools say who gets what.** `cards.py validate` errors on a card no hero can reach
  and warns on a two-class card that leaves the mode unstated; Card Studio names the heroes
  live under the archetype ticks, and the conjure preview reports the real per-hero count
  next to the catalog-wide one.
- `petty_thief01` — the card in the report — now states `"archetypeMatch": "All"` rather
  than relying on the default. It was always Thief-only; the draft that showed it was
  Thief's, because an unpicked seat defaults to the roster's first hero.
- **Sharing a card between named heroes** needed no new field — `heroes` was always a
  list, so `heroes: ["thief", "berserker"]` with no archetypes at all gives exactly those
  two heroes and nobody else. Everything *describing* it was wrong, though: the field's
  tooltip and Card Studio's hint both said a signed card is offered "on top of" the
  archetype matches, when signing is exclusive and overrides them outright. Corrected, and
  covered by tests. (The archetypes on a signed card still describe what it IS, so conjure
  and pack filters keep reading them — `ghost` is Assassin+Bruiser *and* Thief's alone.)
- **You can now see which hero each seat is playing.** The menu's hero chip read player
  1's pick and nothing else, so in a local match player 2's hero — which silently defaults
  to the first hero on the roster if you never switch tabs — was not shown anywhere at
  all; it now names both seats when they differ. The draft header said "YOUR PICKS" and
  never which hero's pool the offers came from; it now names the hero, on your own picks
  and while waiting on the opponent. Between them these were the reason an odd-looking
  draft card couldn't be diagnosed from inside the game.
- **The catalog was migrated onto the new vocabulary.** 22 of 53 cards padded their class
  with `Colorless` — `["Assassin", "Colorless"]` — which never did anything, because every
  reader strips Colorless before deciding who a card is for. Harmless before; beside an
  explicit `archetypeMatch` it reads like the sharing switch, so it is gone. No card
  changed which heroes it reaches (asserted by the migration, and re-checked against the
  real resolver afterwards), and `cards.py validate` now warns if the padding comes back.
  The other 31 cards already stated their rule correctly.
- **Pack slots filter on the new axis by sharing SHAPE**: `Slot(sharing_any=[CROSS_CLASS,
  UNIVERSAL, SIGNED])`. Every card is exactly one of `UNIVERSAL` / `ONE_CLASS` /
  `CROSS_CLASS` / `HERO_DEFINING` / `SIGNED` (`CardDefinition.Sharing`), so a slot takes a
  list and they **union**. This is the only filter field that widens; every other one
  ANDs, so "cross-class or universal or signed" could not be written at all — `neutral_only`
  plus `signed_to_me` matches nothing. Replaces the first attempt at this, which asked
  whether `archetypeMatch` was literally `Any` and so wrongly excluded single-class cards,
  for which the two modes are identical anyway. Validated, emitted, saved as the authoring
  constants, and a chip picker in Pack Studio.
- **Pack Studio says what each slot can actually roll** — `matches 17-31 of 47 card(s),
  depending on hero`, live as you type, and **red when nothing matches**. That case is an
  error rather than a style note: the roller does not substitute, so the slot comes back
  empty and raises a content warning, which until now you only discovered by opening the
  pack in game. The count comes from `tools/packs/cardmatch.py`, a Python mirror of
  `CardFilter.Matches` — and it is **diffed against the real compiled C#** over the real
  cards (30 filters x 6 heroes = 180 rows, exact match) so the GUI cannot promise
  something the game won't honour. Writing that check immediately caught a bug in the
  harness feeding it.
- **Searchable fields got a real dropdown.** `SearchCombo` was a `ttk.Combobox` whose
  values were swapped out as you typed; it is now an entry plus a ▾ and a scrollable list
  that **searching narrows in place** — so you can browse when you don't know what you're
  looking for, which is most of the time with card ids and ability names. Up/Down move,
  Enter takes, Escape closes. `TagBox` uses the same list.
- **Card Studio uses it too.** Every choice field there — type, rarity, spell target,
  conjure kind/rarity, the ability pickers, the abilities tab's trigger/effect/target —
  was a flat read-only combobox and is now the same searchable dropdown. It drives the
  StringVars the form already owned, so no load/collect plumbing changed.
- **Both GUIs are covered by smoke tests now.** Pack Studio's gained the new filter; Card
  Studio had none at all and now has ten checks, including that **all 53 cards survive
  load → collect unchanged** — the path a save takes, where a field the form forgets is a
  field a save silently deletes.
- **F1 ▸ CARD POOL ▸ Who am I?** prints each player's hero, its archetypes and every card
  `ClassifyForPlayer` will deal them. An unpicked seat silently defaults to the roster's
  first hero, so "which hero am I actually playing" is the first thing worth checking when
  a card looks off-class.
- The build fingerprint hashes the match mode, so two builds can't disagree about pools.
  `NetProtocol.Version` is unchanged — no new state crosses the wire.

## Unreleased — card art: skins, full arts, readable cards

- **Cards can be read without squinting.** Hovering a card shows its stats, text and ability
  names in a panel beside it. Clicking it keeps that panel open, and clicking an ability in it
  shows what the ability does, with the board still visible. Right-click does the same where
  a click already picks the card (packs, tutoring, discarding). This replaces the full-screen
  view.
- **Cards print their own ability keywords** ("Defend 1", "Pierce"), straight from the ability
  data, with flavor text in italics under them. Cards with no hand-written text used to be blank, and written text could
  be wrong (Basic Barbarian said Blood Price 1; it charges 3). The 37 descriptions that only
  repeated abilities were cleared or trimmed, and "Hes a Guy.", "big ape" and "He steals."
  became flavor text.
- **Skins** (`Assets/GameData/skins.json`): an art can now change a card's name and flavor
  text, belong to one hero, use a different layout, and leave out text that's painted into
  the picture. The original name always stays visible, attack and health always show in play,
  and rules never change. First one: a Berserker's Zap is called **Rend**.
- **Full arts**: two new layouts, `fullart` (tall picture, text over it) and `fullcard` (the
  picture is the whole card).
- **Art is never stretched.** Pictures of any shape are cropped around a focus point.
- **Frame colour = rarity, always.** The five class frames are gone; Legendary is gold and
  the Rare Pack is blue, matching the rest of the game.
- **Real art is protected.** Card Studio asks before replacing it, `cards.py art` lists what
  still needs drawing, and Unity's placeholder-art menu (which the tools couldn't tell from
  real art) is gone. Card Studio's Artwork box edits skins and previews the crop.
- **Fixes:** adding an alternate art could replace a card's normal one; packs ignored their
  `art` field; Card Studio's and Pack Studio's dropdowns listed only the value already picked.
- **Content:** the Priest is the Blood Mage again. The Rend card is gone (it was a copy of
  Zap, and still in the Berserker's starter deck as a card that didn't exist); the Berserker
  starts with Zap, which every hero can now get. `cards.py validate` checks starter decks.
- `NetProtocol.Version` is unchanged, but the cards and heroes did change: **both players
  need this build and an Import All** to play online.
