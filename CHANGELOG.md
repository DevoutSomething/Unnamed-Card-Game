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
- `NetProtocol.Version` **13** (`PackContentWarningEvent`, `Player.PackStockBonus`).
- **Deliberately not wired yet** — model-driven pricing, player tags, the 6-slot
  packs-only shop, grants, keep modes in the UI, non-card payloads, animations.
  `docs/PACKS_TOWIRE.md` is the list.
