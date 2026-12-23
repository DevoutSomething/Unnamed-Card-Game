# Packs and the shop — the manual

You write Python; a script turns it into the C# the game compiles. No JSON and **no Import
All** (that is only for cards). Some fields are accepted but do nothing yet: check
[PACKS_TOWIRE.md](PACKS_TOWIRE.md).

- **A pack is a list of slots.** Each slot is one card position: a *filter* (which cards),
  optional rarity *weights*, and a *keep mode* (what the player may take).
- **The shop is a list of slots too**, each holding a pack.
- **Stock, price and rerolls belong to the shop slot, not the pack.**

## The loop

1. Edit `tools/packs/catalog.py` (or use Pack Studio).
2. Run `python tools/gen_packs.py`. If anything is wrong it says what and writes nothing.
3. Unity recompiles on its own. Press Play.

```
python tools/gen_packs.py --check      # validate only
python tools/gen_packs.py --print      # show the C# it would write
python tools/packs/selftest.py         # check the authoring layer itself
python tools/pack_editor.py            # Pack Studio, the GUI
```

In Unity: **Cards ▸ Pipeline ▸ Generate Packs / Validate Packs**.

Never edit `PackCatalog.Generated.cs`. A pack the model can't express goes in
`PackCatalog.Manual.cs`, which the generator never touches.

## Your first pack

```python
DRAGON_PACK = Pack(
    id="dragon_hoard",
    name="Dragon Hoard",
    description="Four dragons. Nothing but dragons.",
    tier=PREMIUM,
    slots=Slot(tribes_any=["dragon"], hero_pool=True) * 4,
)
```

Creating the object registers it, and the random shop slots can roll it straight away.

- End variable names in `_PACK`: a pack called `RARE` would shadow the rarity.
- **Art**: add the pack id to `PACK_THEMES` in `tools/gen_placeholder_art.py` and run it. Real art
  is `Assets/Resources/UI/packs/pack_<id>.png`, plus `_top` and `_body` for the rip.

## Slots

```python
slots=[
    Slot(rarity=LEGENDARY),                 # one guaranteed Legendary
    Slot(rarity_at_least=RARE) * 3,         # plus three Rare-or-better
]
```

`Slot(...) * 3` makes independent copies, and nested lists are flattened. Besides its filter, a
slot takes `weights`, `keep`, `mult` (price lever, default 1.0), `link`, `allow_duplicate`,
`transmute`, or one non-card payload.

### Filters: what a slot may roll

Everything is optional and **narrows** (they AND together). Write filters inline, or share one
with `filter=Filter(...)`, never both. `.copy(...)` on a filter makes a separate variation.

| What you write | What it means |
|---|---|
| `rarity=`, `rarity_at_least=`, `rarity_at_most=` | rarity |
| `hero_pool=True` | only cards this hero could be offered. **The usual one**; prices per hero |
| `archetypes_any=`, `archetypes_all=`, `archetypes_none=` | classes |
| `neutral_only=True` | classless cards only |
| `sharing_any=[...]` | card is **one of** these shapes (below) |
| `hero="berserker"`, `signed_to_me=True`, `unsigned_only=True` | hero signing |
| `tribes_any=`, `tribes_all=`, `tribes_none=` | tribe |
| `tags_any=`, `tags_all=`, `tags_none=` | card tags |
| `card_ids=`, `exclude_card_ids=` | exact cards |
| `energy=`, `energy_min=`, `energy_max=` | printed energy cost |
| `energy_at_most_my_max=True` | only cards they could play now |
| `kind=GUY` / `kind=SPELL` | card type |
| `has_ability="lifesteal"` | has that keyword |
| `attack_min=`, `health_min=`, `total_stat_min=` | minimum body |
| `allow_in_deck=False` / `only_in_deck=True` | never / only cards they already own |
| `gold_min=`, `gold_max=` | by the card's gold price |
| `allow_tokens=True` | let tokens through |

**Sharing shapes.** The values in `sharing_any` add up rather than narrow. Every card is exactly one:

| Shape | A card is this when |
|---|---|
| `UNIVERSAL` | it has no real class |
| `ONE_CLASS` | it has one class |
| `CROSS_CLASS` | 2+ classes, `archetypeMatch: "Any"` |
| `HERO_DEFINING` | 2+ classes, `archetypeMatch: "All"` |
| `SIGNED` | it has `heroes: [...]` |

Who a hero can be offered is explained in `CLAUDE.md` ▸ Rules checkpoints.

### Weights: biasing the rarity

```python
Slot(hero_pool=True, weights=weights(common=650, rare=300, epic=40, mythic=8, legendary=2))
```

Weights are relative to each other and needn't add to 100. A rarity you leave out never rolls. A
rarity with no matching card is dropped and reported. No weights = every match is equally likely.

### Keep modes and what they are worth

| `keep=` | What the player does | Price factor |
|---|---|---|
| `AUTO` | goes straight in | 1.00 |
| `ANY` (default) | tick it or bin it | 0.75 |
| `AT_MOST(k)` | keep at most k | 0.75 |
| `EXACTLY(k)` | must take k | 0.60 |
| `PICK_1_OF(k)` | k candidates, take one | 1 + 0.15 × (k−1) |

All of them roll and price correctly, but the UI still shows plain ticking.

### Slots that aren't cards

`Slot(gold=150)`, `Slot(max_energy=1)`, `Slot(augment="study_habit")` (`""` = random),
`Slot(pack="free")`. One per slot. **They don't pay out yet.**

### Duplicates, links, transmutes

```python
Pack(..., allow_duplicates=True)          # any card may repeat (default: none may)
Slot(..., allow_duplicate=True)           # just this slot may repeat
Slot(rarity=EPIC, link="pair") * 2        # roll once, both slots show the same card

Pack(..., transmute=[Transmute(0.05, "mythic_cache")])                    # 5%: another pack
Slot(hero_pool=True, transmute=[Transmute(0.10, Slot(rarity=LEGENDARY))]) # 10%: another slot
```

Transmutes chain at most 3 deep and are **not in the price**, so keep chances small. Give a
transmute target `shop_weight=0` so it can't be bought directly.

## Every pack field

| Field | Default | What it does |
|---|---|---|
| `id=`, `name=`, `description=` | — | id is letters, digits, underscores |
| `note=` | `""` | design note. Survives a Pack Studio save; loose comments don't |
| `tier=` | `STANDARD` | `BASIC < STANDARD < PREMIUM < FEATURE < APEX`; shop slots filter on it |
| `slots=` | `[]` | the contents |
| `price=` | computed | pins a hard price |
| `markup=` | `1.0` | multiplies the computed price |
| `art=` | the id | not read by the shop yet, which uses the id |
| `tags=` | `[]` | lets shop slots pick packs by theme |
| `shop_weight=` | `100` | chance of filling a random shop slot. **0 = never rolled** |
| `stock=` | `1` | purchases per shop slot. `None` = unlimited |
| `once_per_match=` | `False` | never offered twice in a match |
| `test_only=` | `False` | local test matches only |
| `transmute=` | `[]` | chances to become another pack |
| `one_tribe=` | `False` | all cards from one tribe, picked when bought. Only tribes with enough different cards for this hero count |
| `roll_left_to_right=` | `True` | off = roll slots in random order |
| `allow_duplicates=` | `False` | may one card fill two slots |
| `shuffle_order=` | `False` | shuffle the dealt order |
| `requires_tags_all=`, `requires_tags_any=` | none | not wired |
| `idle_anim=`, `hover_anim=`, `open_anim=`, `transmute_anim=` | none | not wired |

### Basing a pack on another

```python
A = RARE_PACK.copy("a", "A")            # snapshot: later edits to RARE_PACK don't reach it
B = RARE_PACK.derive("b", "B").every_slot(tribes_any=["dragon"])   # linked: they do
```

Helpers, which chain: `.every_slot(...)`, `.slot_at(0, ...)`, `.replace_slot(2, Slot(...))`,
`.add_slots(Slot(...))`. A derived pack replays its own edits on top of the parent's.

## What a pack costs

```
price = SUM over slots( slotEV × keep factor × slot.mult ) × pack.markup, rounded to 25
```

`slotEV` is the average `goldCost` of the cards the slot can roll (weighted by rarity if it has
weights). So rebalancing a card reprices its packs, after **Import All**. With `hero_pool` the
price differs per hero. A `one_tribe` pack averages over its possible tribes. The Free and Test
packs pin 0; the Cheap Pack pins 50.

If a better pack costs less than a worse one, its cards are undertuned: fix the cards, not the price.

## The shop

The lineup is at the bottom of `catalog.py`. Today:

```python
set_shop(
    ShopSlot(pack="free", free=True, locked=True, rerollable=False),
    ShopSlot() * 4,                          # any pack, no two alike
)
```

| Pack | Tier | What's inside |
|---|---|---|
| Free | Basic | 4 cards, mostly Common |
| Cheap | Basic | 4 cards, better odds than Free, 50 gold |
| Rare | Standard | 4 cards, 75% Rare, the rest better |
| All-Rare | Standard | 4 Rares |
| Spell | Standard | 4 spells |
| Tribal | Standard | 3 cards of one random tribe (only Oceanlord today) |
| Big Cards | Premium | 3 cards costing 5+ energy; repeats allowed |
| Legendary | Premium | 4 cards, Rare or better |
| Test | Feature | local only, no slot; add it with F1 |

A slot **names a pack** or rolls from a **pool**. A pool picks by `shop_weight`, skips packs with
no cards for this hero, and avoids packs already on the shelf unless nothing else fits. A slot
with no match is left out. A pack with its own slot should set `shop_weight=0`, or it can also
roll into a pool slot.

| `ShopSlot` option | Default | What it means |
|---|---|---|
| `pack="free"` | none | pin one pack |
| `pool=PackFilter(...)` or inline fields | any | which packs may land here |
| `weights_by_tier={PREMIUM: 70, FEATURE: 30}` | none | roll a tier first |
| `stock=3` | the pack's | override the stock |
| `rerolls=1` | `0` | reroll charges per visit |
| `free=True` | `False` | costs nothing |
| `locked=True` | `False` | rerolls and slot effects skip it |
| `rerollable=False` | `True` | can't be rerolled |

Pool filter fields: `tier`, `tier_at_least`, `tier_at_most`, `tags_any/all/none`, `pack_ids`,
`exclude_pack_ids`, `price_min`, `price_max`, `affordable`. Prices are this player's.

- **Stock** = slot's `stock` or else the pack's, + `Player.PackStockBonus` (limited slots only).
- **Rerolls** = slot's `rerolls` + `Player.ShopRerollBonus`. A reroll with nothing else to roll is
  refused for free, and a successful one doesn't refill its charge.

### Slot effects (C#)

`ShopSlotEffects` is the only place a lineup changes after it is rolled: `AddStock`,
`AddRerolls`, `MakeFree`, `Reroll`, `BumpTier`. Each takes an `Amount` and an optional
`PackFilter` on the pack in the slot (the filter runs first), and skips locked slots. `AddPack`
adds an extra free, locked tile. Only the dev panel calls these today.

```csharp
ShopSlotEffects.AddRerolls(state, player, Amount.All(), 1,
    new PackFilter { TierAtLeast = PackTier.Premium });
```

`Amount`: `All()`, `Exactly(n)` (the first n), `Random(n)`, `Between(a, b)`. In Python: `ALL`,
`EXACTLY_N(n)`, `RANDOM(n)`, `RANDOM_BETWEEN(a, b)`.

## Tools

**Pack Studio** edits packs and saves `catalog.py`, then runs the generator.
- Each slot shows how many cards it can roll; red means none.
- *Duplicate — linked* is `derive()`, *Duplicate — separate* is `copy()`.
- The slot library inserts copies, so editing an entry never changes a pack.
- It keeps the shop lineup but can't edit it.
- A save rewrites the whole file (with a `.bak`): variables and loose comments are lost, so put
  reasoning in `note=`.
- New form field: one line in `PACK_SECTIONS` / `SLOT_SECTIONS` in `pack_editor.py`, plus the
  field in `model.py`, `gen_packs.py` and `writer.py`.

**F1 ▸ ADD PACK TO SHOP** (local matches): *Add* puts a free one in the shop. *Test x1000* reports
the real rarity spread, price against worth, and slots that match nothing.
**F1 ▸ SHOP SLOTS** tries the slot effects on an open shop.

## Recipes

```python
# Hero-locked: hero_pool=True is what hides it from everyone else
Slot(hero="berserker", hero_pool=True, rarity_at_least=RARE) * 3

# Draft-style: two picks, three candidates each
Slot(hero_pool=True, rarity_at_least=RARE, keep=PICK_1_OF(3)) * 2

# Nothing you already own
Slot(hero_pool=True, allow_in_deck=False) * 4

# Big cards: thin pool, so set allow_duplicates=True on the pack
Slot(hero_pool=True, energy_min=5) * 3

# A pack that is in every shop (and shop_weight=0 on the pack)
ShopSlot(pack="cheap", locked=True, rerollable=False)

# A shop slot for cheap packs only
ShopSlot(price_max=200)
```

## Troubleshooting

| Problem | Check |
|---|---|
| Pack never shows up | It's random: add it with F1. Then check `shop_weight`, `test_only`, that a shop slot accepts its tier and tags, and that it has cards for your hero |
| Fewer tiles than expected | A slot's pool matched nothing; see the generator's warning |
| Pack is free or nearly free | Its slots match few or only cheap cards for that hero; run Test x1000 |
| A rarity never comes up | No matching card for that hero, or it isn't in the slot's weights |
| Card changed, price didn't | Run Import All |
| Pack changed, nothing happened | Run `gen_packs.py`, then click into Unity so it recompiles |
| Same pack twice in the shop | Not enough different packs, or a pinned pack without `shop_weight=0` |

## Why it works this way

- **A pack is data, never logic**, so a GUI can edit it and the generator can check it.
- **Packs skip Import All** because they hold only strings; cards hold asset references, which
  only Unity can bake.
- **No fallbacks.** The old system stepped down a rarity when one was missing, which hid content
  gaps. Now gaps are dropped or left empty, and reported. Whether a rarity is reachable is judged
  on the slot's whole pool, not on what duplicate prevention has left.
- **Tier is separate from rarity**: how good the pack is, not its cards. It isn't stored in assets,
  so adding a tier needs no renumbering.
- **Stock and rerolls are per slot** so an effect can target all slots, two random ones, or only
  the Premium ones. One pool per player could only mean "more rerolls".
- **Buying names the slot**, because the same pack can be free in one and paid in another. A stale
  click is refused, not redirected. `SlotIndex = -1` means any slot with stock (dev and tests).
- **The lineup is state** (`Player.PackStock`), so the view and the resolver can't disagree.
- **All rolls use `state.Rng`** on the host. Checks such as "can you afford it" run before the
  roll, so a refused action never shifts later rolls.
