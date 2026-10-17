# Pack system v2 — design

Status: **phases 1-5 are built** - the model, the roller, pricing, and the packs-only
shop. See the phase list at the bottom for what is left, and
[PACKS_TOWIRE.md](PACKS_TOWIRE.md) for the field-by-field backlog.

This file is the decision record, so the reasoning doesn't have to be re-derived. For how
to actually use any of it, read **[MAKING_PACKS.md](MAKING_PACKS.md)**, the manual.

## The one rule

A pack is **data**: slots, filters, weights, strings. It contains no logic. Everything a
pack can express must be declarative, because a Python GUI has to be able to edit it in
dropdowns. Anything genuinely exotic is registered by name in C# and referenced as a string.

## Pipeline — Python authored, C# compiled

```
tools/packs/catalog.py        <- you edit (Python classes + instances)
  or the Python GUI (later)   <- edits the same file
          |
          |  python tools/gen_packs.py      (also a Unity menu item)
          v
Assets/Scripts/Core/Packs/PackCatalog.Generated.cs   <- generated, never hand-edited
          |
          v  Unity recompiles (5-15s, automatic)
       the game
```

- **No JSON** is ever authored. **No Import All / rebake** is ever needed for a pack.
- New pack art is a PNG dropped in `Resources/UI/Packs/`; Unity imports it automatically.
- Because Python is the source, `cost_check.py` and `gen_placeholder_art.py` can
  `import catalog` directly — no manifest export, no second source of truth.
- Packs are plain C# classes, not ScriptableObjects (same as `MatchEventCatalog`), which
  is why they escape the card bake: they hold strings, not Unity object references.

### Hand-editing C#

The **generated** file is never hand-edited — regenerating wipes it, and it carries a
DO-NOT-EDIT header saying so. The escape hatch is a second file:

```
PackCatalog.Generated.cs   <- from Python, overwritten every generation
PackCatalog.Manual.cs      <- hand-written C#, never touched by the generator
         \        /
       one registry, both feed it
```

So a pack that needs something the declarative model can't express gets written straight
into `Manual.cs` in normal C# and works exactly like any other pack. The only cost is that
the future GUI can list but not edit manual packs — it shows them read-only with a note.

### Copy modes
- `copy()` — **snapshot**. Deep clone at definition time. Parent edits don't propagate.
- `derive()` — **live inheritance**. Parent reference, re-resolved at generation. Parent
  edits propagate. The GUI shows this as a "linked to parent" checkbox with an unlink
  button that bakes a derive into a copy.

## Data model

### `CardFilter` — the universal "what cards qualify"

All fields optional, all AND together. Also reusable outside packs (can absorb
`ConjureSpec`'s filter half later).

| Axis | Forms |
|---|---|
| Rarity | exactly / at-least / at-most / range / weighted table |
| Class | archetypes any-of / all-of / none-of; hero-pool toggle; neutral-only |
| Hero | signed-to-hero / signed-to-me / unsigned-only |
| Tribe | any-of / all-of / none-of |
| Tags | any-of / all-of / none-of |
| Card ids | include-list / exclude-list |
| Energy | min / max / exact / <= my max energy |
| Type | Guy / Spell / Any |
| Abilities | has ability id |
| Stats | attack / health / total minimums |
| Ownership | `allow_in_deck` (default true), `only_in_deck` |
| Gold cost | min / max |

A filter object can be shared by reference across slots (edit once, both update).

### `PackSlot`

`filter`, `weights`, `keep` mode, `mult` (price lever), `rerollable`, `link` group,
`allow_duplicate`, optional slot-level `transmute`, and non-card payloads.

**Keep modes** — drive both UI and price:

| Mode | Realization factor |
|---|---|
| `AUTO` | 1.00 |
| `ANY` (default) | ~0.75 |
| `AT_MOST(k)` | between |
| `PICK_1_OF(k)` | ~1.30 |
| `EXACTLY(k)` | < 1.00 |

**Non-card slots (v1):** gold, augment, max-energy, nested pack.

**Linked slots** — both meanings supported, and orthogonal:
- `link="pair"` — the linked slots roll **once** and all show the same card (2 copies).
- shared filter object — same rules, independent rolls, edited in one place.

**Duplicates** — off by default (a card can't fill two slots), overridable per slot.
`link` is the explicit exception.

**Roll order** — left to right by default, per-pack toggle.

**Zero-match slot** — yields nothing and raises an error event naming pack, slot and hero.
No fallback chains: a dead filter is a content gap, and it should be loud.

### `PackDefinition`

`id`, `name`, `description`, `tier`, art/animation strings, `slots`, availability
conditions, `transmute` list, `markup`, `once_per_shop` (always true), `once_per_match`.

**Tiers** — a named ordinal enum separate from card `Rarity`:
`Basic < Standard < Premium < Feature < Apex`. Ordinal, so `tier_at_least` is a comparison
and an upgrade is `tier + 1` clamped. Not stored in `.asset` files, so inserting a tier
later needs no renumbering (unlike `Rarity`).

**Transmutes** — weighted `(chance, target)` entries, at pack level (becomes another pack)
or slot level (becomes another slot). Rolled at open; emits `PackTransmutedEvent` so the
reveal can animate. Depth cap 3. **Excluded from price** — chances stay small on purpose.

## Player tags — the single hook currency

```
Player.Tags : List<string>     // host-authoritative, public field, syncs free
```

**Granted by** heroes (innate), augments (one new `grantsTags` field), abilities/spells
(a `GrantPlayerTag` effect), match events.

**Derived automatically** each shop (all thresholds are consts):
`behind` / `ahead` (hero health vs theirs), `winstreak_2`, `winstreak_3`,
`lowhealth` (<=30% max), `rich` / `poor`, `rotation_3plus`, `rotation_5plus`,
`hero_<id>` (one per hero).

**Read by** one registry, which the GUI can list and edit:

```
Tag("dragon_keeper")  .Unlocks("dragon_hoard")
Tag("lucky")          .PackOdds(Legendary, +10)
Tag("merchant")       .PackPrice(x0.80)
Tag("hoarder")        .ExtraShopPackSlots(+1)
Tag("prepared")       .FreePacks(+1)
Tag("fickle")         .SlotRerolls(+1)
Tag("behind")         .Unlocks("comeback_cache").PackPrice(x0.75)
Tag("hero_berserker") .Unlocks("rage_cache")
```

Hero-locking a pack is just `requires_tag="hero_berserker"`. A pack never cares where a
tag came from.

## Shop v2  *(built — phase 5)*

**Individual card offers are removed. The shop sells packs only.**
`BuyCardCommand`, `CardBoughtEvent`, `CardZone.Shop` and `Player.ShopOffers` are
gone with them; `CardPoolRoller` keeps serving the draft and every hero-pool
pack slot, unchanged. Deck thinning ("Edit Draw Pile") stays.

- **The lineup is authored**, not a constant: `set_shop(...)` in
  `tools/packs/catalog.py`, emitted into `PackCatalogGenerated.ShopSlots`.
  Today that is 6 slots plus a test-only 7th. Adding one is a line.
- **Slot 0 is the guaranteed free pack**, pinned and locked.
- A shop slot is itself a filtered slot over the *pack* catalog — same machinery as a card
  slot — defaulting to a weighted roll by `ShopWeight`, filterable by tier / tag / hero /
  condition. So "upgrade a shop slot to Premium or higher", "show only tribe packs", and
  "add a 7th slot" are all one line, and spells/augments/guys can modify slots.
- **Stock is per SHOP SLOT, not per pack.** Each slot carries its own supply
  (`Player.PackStock`), so the same pack rolled into two slots can be bought twice — a
  slot's supply belongs to the slot, not to the pack's identity. A pack declares how much
  stock it brings when it lands in a slot (`stock`, default 1, `None` = unlimited), so
  "you can't buy the same pack twice" is the default and a bulk pack just says `stock=3`.
  Spells, guy abilities, augments and tags raise `Player.PackStockBonus`, which deepens
  every limited slot without editing any pack. Plus `once_per_match` for packs that must
  never reappear.
- **Buying names the SLOT** (`BuyPackCommand.SlotIndex`), not just the pack: the
  same pack can sit in a free slot and a paid one, so a pack id alone doesn't say
  what to charge or whose stock to spend. A click whose slot now holds something
  else is refused rather than redirected. `SlotIndex = -1` means "any slot with
  stock left", which is what dev commands and tests want.
- **Shop rerolls are charges ON THE SLOT** (`PackStockEntry.RerollsLeft`,
  seeded from the authored `ShopSlot.Rerolls` plus `Player.ShopRerollBonus`).
  Per slot rather than one pool per player, because a pool can only ever say
  "more rerolls" — per slot, an effect can hand one to every slot, to two random
  slots, or only to the slots holding a Premium pack, and those are three
  different effects. Whether anything *could* change is decided before the charge
  is spent and before any randomness is used, so a refused reroll neither costs a
  charge nor shifts a later roll; and a successful one does not refill the charge
  that paid for it.
- **Slot effects** — `ShopSlotEffects.AddStock / AddRerolls / MakeFree / Reroll /
  BumpTier`, each taking an `Amount` **and** an optional `PackFilter` matched
  against the pack in the slot. This is the surface spells, abilities, augments
  and tags will call; F1 ▸ SHOP SLOTS drives it until they do.
- **Slot rerolls inside an open pack** — still to come (`slot.rerollable` on a
  PACK slot is recorded and unread).
- **Hover** — the pack lifts off the table with a shadow and a glow; a panel below shows
  the description, the odds summary, where it draws from, the stock and the tags.

## Pricing

```
price = SUM( slotEV * realization(keep) * slot.mult ) * pack.markup,  rounded to nearest 25
```

- `slotEV` = **average `goldCost` of the cards that actually match the slot** (pool-derived).
  `goldCost` is already on every card asset, written by `cost_check.py --apply-gold`, so
  there is no second model to maintain and a balance pass moves pack prices automatically.
- **Global pool by default.** A slot with the hero-pool filter on recomputes **per hero** —
  so rarity/cost-based packs price per hero, while hero-specific and general-pool packs
  price once.
- `realization` is computed from the keep mode (table above), not authored. It is a
  correction for cards you bin, not a discount.
- `markup` is authored, **defaults to 1.0** (fair value). This is the GUI's slider.
- Free packs are pinned to 0.
- Known consequence: the two existing Mythics are undertuned, so today a pool-derived
  Legendary pack may price below a Rare pack. That is the model telling the truth about
  the set; the fix is balancing cards, not the formula. The audit flags it.

## Granting packs outside the shop

`GrantPack(selector, mode, destination)` — available to spells, guy abilities, augments
and match events.

- **selector** — either a specific pack id *or* a filtered roll over the pack catalog,
  using the same controls a shop slot has.
- **mode** — `NEXT_SHOP` (queues to `Player.PendingPacks`, appears as a free tile at the
  front of the next shop) or `OPEN_NOW`.
- **destination** — `HAND` or `DECK`.

`OPEN_NOW` pauses the turn: board dims, opponent sees "OPENING A PACK...", 30 s host-clock
deadline then `ForceResolvePackCommand` auto-adds the selection. It blocks acting exactly
like a pending hand choice, and waits for `BoardAnimator`.

**There is no stack in this game.** Spells resolve on cast; there is no priority or
response window, so `OPEN_NOW` cannot be countered. Instant-speed play is a separate,
much larger project (priority passing, response windows, online timing).

## Art and animations

Plain string fields from day one so the GUI has somewhere to write:
`art`, `idle_anim`, `hover_anim`, `open_anim`, `transmute_anim`.

- Art: `Resources/UI/Packs/pack_<id>.png`, falling back to a generated default image so a
  new pack never shows a blank tile.
- Animations resolve against a C# registry of named effects. Ship 2-3 of each (today's
  rip, plus a shatter and a burn).

## Networking

- The pack catalog is hashed into `NetProtocol.Fingerprint` (automatic, like cards), so a
  build with different packs can't join.
- `NetProtocol.Version` is bumped as each phase adds a command/event/state field an
  older build could not follow. **Now 13** (packs v2: `PackContentWarningEvent`,
  `Player.PackBuyLimitBonus`).
- Every roll goes through `state.Rng`. Enforced by a test; `UnityEngine.Random` is banned
  in pack code.

## Deferred, deliberately

- **Economy retune.** Removing card offers deletes a gold sink; the 340/740/1300 curve was
  built around it. Separate pass once pack prices are live.
- **Augments stay JSON** for now; revisit after packs ship.
- **Pity systems** — do it with a guaranteed-rarity or min-cost slot instead.
- **Lane-reroll slots**, **shared-choice linked slots**, **instant speed / counterplay**.
- **Subclasses** — tribes + tags are enough for now.

## Python GUI backlog (after the system ships)

Eligible-card count per slot and per pack · EV per slot and per pack · markup slider ·
pack image upload + default image · idle / hover / open / transmute animation pickers ·
copy vs derive toggle with unlink · shop lineup editing (shop slots are the same type) ·
tag effect registry editing.

## Implementation phases

1. **Model + generator.** `CardFilter`, `PackSlot`, `PackDefinition`, tiers, keep modes,
   the Python authoring module and `gen_packs.py`. Port the existing 4 packs; prove
   behaviour is identical.
2. **Roller.** `PackRoller` in Core/Server — slots, filters, weights, links, duplicates,
   roll order, zero-match error events. All through `state.Rng`.
3. **Pricing + audit.** Realization factors, markup, rounding to 25, and the F1 pack
   simulator (open 1000x, report distribution vs EV vs price).
4. **Player tags.** `Player.Tags`, derived tags, the tag effect registry, `grantsTags` on
   augments.
5. **Shop v2.** *(done)* Card offers removed; the lineup rolled from authored
   `ShopSlot`s; per-slot stock; shop rerolls and the `Amount`-driven slot
   effects; hover panel with lift/shadow/glow.
6. **Pack UI for N slots.** Extract `PackOpenView` out of `ShopView`; keep modes in the UI;
   non-card slots.
7. **Grants.** `GrantPack` selector/mode/destination, `Player.PendingPacks`, `OPEN_NOW`
   turn pause and its force-resolve timer.
8. **Transmutes + animations.** Pack-level and slot-level, the reveal animation, the named
   animation registry.
9. **Content.** ~10 packs: rarity staples per tier, 2-3 tribe/class themed, 1-2
   hero-locked, a comeback pack, a winstreak pack, a feature pack with a transmute.
10. **Fingerprint + version bump + headless host/guest verification.**
