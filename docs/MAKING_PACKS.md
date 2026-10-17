# Making packs

How to add or change a card pack. You write Python; a script turns it into the C# the
game compiles. No JSON, and **no Import All / rebake** — that's only for cards.

For *why* it works this way, see [PACKS_DESIGN.md](PACKS_DESIGN.md).

---

## The loop

1. Edit **`tools/packs/catalog.py`**
2. Run **`python tools/gen_packs.py`**
3. Unity notices and recompiles on its own (a few seconds). Press Play.

If you typo something, step 2 tells you exactly what and writes nothing.

```
$ python tools/gen_packs.py
wrote Assets\Scripts\Core\Packs\PackCatalog.Generated.cs - 4 pack(s), 16 slot(s)
```

Useful variants:

```
python tools/gen_packs.py --check      # just validate, write nothing
python tools/gen_packs.py --print      # show the C# it would write
python tools/packs/selftest.py         # check the authoring layer itself still works
```

**Never edit `PackCatalog.Generated.cs`** — the next run overwrites it.

---

## Your first pack

```python
DRAGON_PACK = Pack(
    id="dragon_hoard",
    name="Dragon Hoard",
    description="Four dragons. Nothing but dragons.",
    tier=PREMIUM,
    price=300,
    slots=Slot(tribes_any=["dragon"], hero_pool=True) * 4,
)
```

That's a complete pack. `id` is what the rest of the game calls it, `name` is what the
player sees, and `slots` is the whole of what's inside.

> **Naming rule:** call the variable `DRAGON_PACK`, not `DRAGON`. Bare names like `RARE`,
> `EPIC` and `LEGENDARY` are rarities, and a pack called `RARE` would silently shadow one.

---

## Slots

A pack is a list of slots. One slot = one card position.

```python
slots=[
    Slot(rarity=LEGENDARY),                 # exactly one guaranteed Legendary
    Slot(rarity_at_least=RARE) * 3,         # plus three Rare-or-better
]
```

`Slot(...) * 3` makes three independent copies. Lists nest freely — they get flattened —
so you can mix single slots and repeated ones in the same list.

Any number of slots is fine. One, four, nine.

---

## Filters: what a slot may roll

Filter options go straight into `Slot(...)`. Everything is optional, and **everything you
set narrows it further** (they AND together). A slot with no filter can roll any
non-token card in the game.

| What you write | What it means |
|---|---|
| `rarity=EPIC` | exactly Epic |
| `rarity_at_least=RARE` / `rarity_at_most=EPIC` | a bound |
| `hero_pool=True` | only cards this hero could be offered anyway — **the usual one** |
| `archetypes_any=[MAGE, HEALER]` | has at least one of these classes |
| `archetypes_all=[...]` / `archetypes_none=[...]` | has all / has none |
| `neutral_only=True` | classless cards only |
| `hero="berserker"` | signed to that hero |
| `signed_to_me=True` | signed to whoever opens the pack |
| `unsigned_only=True` | not signed to anyone |
| `tribes_any=["dragon"]` | tribe, also `tribes_all` / `tribes_none` |
| `tags_any=["starter"]` | tag, also `tags_all` / `tags_none` |
| `card_ids=["ghost", "knight_01"]` | only these exact cards |
| `exclude_card_ids=[...]` | never these |
| `energy=2`, `energy_min=`, `energy_max=` | printed energy cost |
| `energy_at_most_my_max=True` | only cards they could play right now |
| `kind=GUY` / `kind=SPELL` | guys or spells only |
| `has_ability="lifesteal"` | guys carrying that keyword |
| `attack_min=`, `health_min=`, `total_stat_min=` | a minimum body |
| `allow_in_deck=False` | never a card they already own |
| `only_in_deck=True` | **only** cards they already own |
| `gold_min=`, `gold_max=` | by shop price |
| `allow_tokens=True` | let tokens through (they're excluded everywhere by default) |

Examples:

```python
Slot(kind=SPELL, energy_max=2, hero_pool=True)          # a cheap spell from your class
Slot(has_ability="lifesteal", rarity_at_least=EPIC)     # a big lifesteal guy
Slot(card_ids=["ghost"])                                # that card, specifically
Slot(allow_in_deck=False, hero_pool=True)               # something you don't own yet
```

---

## Weights: biasing the roll

Weights decide which **rarity** a slot leans toward, among the cards that already passed
the filter.

```python
Slot(hero_pool=True, weights=weights(common=650, rare=300, epic=40, mythic=8, legendary=2))
```

Weights are relative **to each other and nothing else**, so they don't have to add to 100
— the above is a per-mille scale, which is how the Free Pack gets a 0.2% Legendary.

**No weights at all** means no rarity bias: every card that passes the filter is equally
likely. That's often what you want for a tightly filtered slot.

> **If a weighted rarity has no cards behind it, that weight is dropped** and the rest are
> renormalized, so the pack is still full. There are no fallback chains. The game logs a
> warning naming the pack, slot and hero so the content gap stays visible — it means you
> need more cards, not a different weight.

---

## Keep modes: what the player may take

```python
Slot(hero_pool=True, keep=ANY)            # default: tick it or bin it
Slot(rarity=LEGENDARY, keep=AUTO)         # goes straight in, no choice
Slot(hero_pool=True, keep=PICK_1_OF(3))   # deals 3 candidates, take exactly one
Slot(hero_pool=True, keep=AT_MOST(2))     # see everything, keep up to 2
Slot(rarity=COMMON, keep=EXACTLY(1))      # must take it, dud or not
```

Keep mode also changes what the pack is worth, so the price follows it automatically —
`PICK_1_OF(3)` is worth more than one random card, `AUTO` is worth full value.

---

## Copy and derive

Two ways to base a pack on another, and the difference matters:

```python
# SNAPSHOT: a clone taken right now. Later edits to BASIC_PACK never reach this.
CHEAP_PACK = BASIC_PACK.copy("cheap", "Cheap Pack", price=100)

# LIVE: re-reads BASIC_PACK every time you generate. Edit the parent, this changes too.
DRAGON_PACK = BASIC_PACK.derive("dragon_hoard", "Dragon Hoard").every_slot(tribes_any=["dragon"])
```

Use `derive` for a family of packs that should stay in step, and `copy` when you want to
take an idea and then go your own way. A derived pack always gets its own art rather than
silently wearing its parent's.

Editing helpers (they chain, and they work on both):

```python
.every_slot(tribes_any=["dragon"])      # same change to every slot
.slot_at(0, rarity=LEGENDARY)           # just one slot
.replace_slot(2, Slot(kind=SPELL))      # swap a slot out
.add_slots(Slot(gold=100))              # tack more on
```

---

## Reusing slots and filters

Name a slot once and spend it everywhere:

```python
IN_CLASS = Slot(hero_pool=True)

FREE_PACK = Pack(id="free", ..., slots=IN_CLASS.copy(weights=weights(common=650, ...)) * 4)
```

Or share a *filter* between slots, so editing it moves all of them:

```python
DRAGONS = Filter(tribes_any=["dragon"], hero_pool=True)

Pack(id="hoard", name="Hoard", slots=[
    Slot(filter=DRAGONS),                            # shares it - edits to DRAGONS reach here
    Slot(filter=DRAGONS),
    Slot(filter=DRAGONS.copy(rarity_at_least=EPIC)), # a one-off variation (a snapshot)
])
```

Pass `filter=` **or** inline filter options on a slot, never both — the generator refuses
that rather than guessing which wins. To vary a shared filter, use `.copy(...)` as above;
that gives you a snapshot, so later edits to `DRAGONS` won't reach that one slot.

---

## Transmutes: a pack that might become something better

```python
# 5% chance the whole pack becomes a Mythic Cache when opened
Pack(..., transmute=[Transmute(0.05, "mythic_cache")])

# 10% chance this one slot becomes a Legendary slot
Slot(hero_pool=True, transmute=[Transmute(0.10, Slot(rarity=LEGENDARY))])
```

Chances are 0–1. **Keep them small** — transmute chance is deliberately left out of the
price, so a big chance would make a pack quietly underpriced.

---

## Slots that aren't cards

```python
Slot(gold=150)              # a pile of gold
Slot(max_energy=1)          # +1 permanent max energy
Slot(augment="study_habit") # a specific augment ("" = a random one)
Slot(pack="free")           # a pack inside the pack
```

---

## Duplicates and linked slots

By default **a card can't fill two slots of the same pack**. Two ways to change that:

```python
Pack(..., allow_duplicates=True)          # anything can repeat
Slot(..., allow_duplicate=True)           # just this slot may repeat

Slot(rarity=EPIC, link="pair") * 2        # roll ONCE, both slots show it (2 copies)
```

---

## The rest of the pack fields

| Field | Default | What it does |
|---|---|---|
| `tier=` | `STANDARD` | `BASIC < STANDARD < PREMIUM < FEATURE < APEX`. How good the *pack* is, nothing to do with card rarity |
| `price=` | computed | Leave it off and the model prices the pack from the cards its slots can roll, **per hero**. Set it to pin a price (the free pack pins 0) |
| `markup=` | `1.0` | Fraction of its worth the player pays. 1.0 = fair |
| `art=` | the pack id | `Resources/UI/Packs/pack_<art>.png` |
| `idle_anim=`, `hover_anim=`, `open_anim=`, `transmute_anim=` | none | named effects |
| `shop_weight=` | `100` | Chance of filling a shop slot. **0 = never sold directly** — for transmute targets, grant-only packs, and templates |
| `stock=` | `1` | How many that pack brings to a shop slot. `None` = never runs out. Counted **per slot**, so the same pack in two slots gives two supplies |
| `once_per_match=` | `False` | Never offered twice in a match |
| `requires_tags_all=`, `requires_tags_any=` | none | player tags needed to see it |
| `test_only=` | `False` | Local test matches only |
| `roll_left_to_right=` | `True` | Off = roll slots in random order |
| `shuffle_order=` | `False` | Shuffle the dealt order so it tells nothing |

---

## Amounts: "all", "2 at random", "1-3"

One vocabulary, used anywhere something acts on a number of things — how many
shop slots an effect hits, how many packs a grant gives, how much stock to add.

```python
ALL                    # every one of them
ONE                    # exactly one
EXACTLY_N(2)           # the first 2, in order
RANDOM(2)              # 2 of them, chosen at random
RANDOM_BETWEEN(1, 3)   # a random count from 1 to 3, chosen at random
```

Random picks never repeat a target and never ask for more than exist. They roll
through the match RNG, so the host stays the only authority.

> `ALL` is an *Amount*. The list of every pack is `ALL_PACKS`.

## The shop: a pool of packs per slot

The shop sells **packs and nothing else**. Its lineup is a list of slots at the
bottom of `catalog.py`, and a slot either names one pack or holds a **pool** —
filtered and tier-weighted the same way a pack slot filters cards. Change the
number of slots by adding or removing lines; the shop UI sizes itself to fit.

This is what ships today:

```python
set_shop(
    ShopSlot(pack="free", free=True, locked=True, rerollable=False),
    ShopSlot(tier_at_most=STANDARD) * 2,     # two bread-and-butter slots
    ShopSlot(tier_at_least=STANDARD) * 2,    # two that can step up
    ShopSlot(tier_at_least=PREMIUM),         # one treat
    ShopSlot(pack="test", locked=True, rerollable=False),
)
```

A pool slot picks among every pack that passes its filter, weighted by each
pack's `shop_weight`. **A pack pinned to its own slot should set
`shop_weight=0`**, or it can roll into a pool slot as well and show up twice —
that is why the free and test packs do. A named slot ignores the weight, which
is the point: being pinned is not winning a lottery.

A slot whose pool matches nothing is **left out**, not filled with a
substitute — the shop shows five tiles instead of six, and the generator warns
you at build time. Same rule as everywhere else in packs: no fallbacks.

A slot naming a test-only pack is skipped outside a local test match, which is
how the Test Pack gets a slot of its own without costing you a real one.

Pool filters (inline on `ShopSlot(...)`, or as `pool=PackFilter(...)`):

| What you write | What it means |
|---|---|
| `tier=FEATURE`, `tier_at_least=`, `tier_at_most=` | by pack tier |
| `tags_any=`, `tags_all=`, `tags_none=` | by pack tag |
| `pack_ids=`, `exclude_pack_ids=` | by name |
| `price_min=`, `price_max=` | by cost |
| `affordable=True` | only packs the player can pay for right now |

Slot options: `stock=` (override what the pack brings), `free=True`,
`locked=True` (rerolls and slot effects skip it), `rerollable=False`,
`weights_by_tier={PREMIUM: 70, FEATURE: 30}`.

Because stock is per slot, **the same pack in two slots is two supplies.** With
today's four packs the two Standard-capped slots can only hold the Rare Pack, so
it really does appear twice — and really can be bought twice.

### What can happen to a slot mid-match

`ShopSlotEffects` (Core/Server) is the one place anything changes a lineup, and
every call takes an `Amount`, so "all of them" and "2 at random" mean the same
thing in each:

| Effect | What it does |
|---|---|
| `AddStock(amount, n)` | deepens a slot's supply |
| `MakeFree(amount)` | that slot's pack costs nothing this visit |
| `Reroll(amount)` | a different pack lands in the slot |
| `BumpTier(amount, steps)` | re-rolls the slot against a raised tier floor |

A **locked** slot is skipped by all of them. A reroll that has nothing else to
roll is refused rather than quietly re-rolling the same pack back in, and it
never costs the charge — `Player.ShopRerolls`, which spells, abilities, augments
and tags will grant. Until something does, F1 ▸ SHOP SLOTS has a button for each.

---

## What the validator catches

Running the generator checks all of this before writing anything:

duplicate pack ids · a pack with no slots · transmutes pointing at a pack that doesn't
exist · a chance outside 0–1 · nested packs that don't exist · misspelled field names ·
a rarity, archetype or tier that isn't real · negative or all-zero weights · a keep count
of zero · two payloads on one slot · `only_in_deck` with `allow_in_deck=False` (matches
nothing, ever) · `energy_min` above `energy_max`.

It does **not** know whether any cards actually match your filter. That shows up at
runtime as a warning naming the pack and slot — and the pack simulator will show it
up front once that lands.

---

## Pack Studio (the GUI)

    python tools/pack_editor.py

Left is every pack; right is the one you picked. Save (Ctrl+S) rewrites
`catalog.py` and runs the generator, so Unity recompiles on its own.

- Sections **fold away**. Only Identity and Slots start open; a shut section
  shows a one-line summary of anything you set inside it, so folding never
  hides that a field is in use.
- Every choice box is **searchable** — type `prem` instead of scrolling to
  Premium. A half-typed value snaps to the nearest real one when you leave it.
- Tags, tribes, archetypes and card ids are **tag boxes**: type to search the
  known list, click a suggestion (or press Enter) to add a chip, click the x to
  remove it. Typing something new is allowed — the list is a convenience, not a
  vocabulary.
- **New pack** starts valid and sensible: four in-class cards at 100 gold. You
  are never staring at a form of blanks.
- **Hover any pack in the list** to see its tier, price, stock, every slot in
  plain words, and how it relates to other packs.

### Linked vs separate duplicates

| Button | What you get |
|---|---|
| **Duplicate — linked** | `derive()`. Keeps reading the original, so changing the original's values changes this one too. Use it for a family that should stay in step. |
| **Duplicate — separate** | `copy()`. A snapshot taken now; the original can change freely and this won't follow. |

The form says which you're looking at, the list's **Link** column shows
`→ parent` or `n linked`, and **Unlink from parent** bakes a linked pack into a
standalone one that keeps everything it currently has.

Because a linked parent feeds its children, editing a parent is editing several
packs at once — which is why the link is stated at the top of the form rather
than buried.

### Adding a new field to the form

The form is built from spec lists, so a new pack or slot feature is **one line**
— no widget code:

```python
# tools/pack_editor.py, in PACK_SECTIONS or SLOT_SECTIONS
("intn", "my_new_field", "My new field", "a hint shown beside it", None),
```

The kinds are `str` · `text` (wider) · `int` · `intn` (blank = none) · `float` ·
`bool` · `choice` (searchable; pass the options as the last item) · `tags`
(chips; pass suggestions as the last item). Add the matching field to
`model.py`, map it in `gen_packs.py`, and it is editable, saved, generated and
summarised automatically.

---

## Not built yet

The authoring model accepts all of these, but the game doesn't act on them yet. Writing
them now is fine — they'll start working as the phases land.

- **`markup` and `mult` are live** — they scale the computed price.
- **Player tags** (`requires_tags_*`) aren't checked yet — nothing grants tags.
- **Keep modes** other than `ANY` roll correctly but the UI still shows plain ticking.
- **Non-card slots** roll as empty — the resolver doesn't hand out gold or augments yet.
- **`rerollable` is live**, but nothing in the game grants `Player.ShopRerolls`
  yet — use F1 ▸ SHOP SLOTS ▸ +1 Reroll until an augment does.
- **`stock` works** and so do the slot effects, but nothing raises
  `PackStockBonus` by itself yet either.
- **A per-slot DISCOUNT** (as opposed to free) isn't modelled; a tag that wants
  "packs cost 20% less" has nowhere to put that number yet.
- **Pack Studio doesn't edit the shop.** It preserves `set_shop(...)` exactly
  across a save, but the lineup is hand-edited in `catalog.py` for now.
- **Animations** (`idle_anim` / `hover_anim` / `open_anim` / `transmute_anim`) are
  recorded; only the existing rip plays. The shop tile's hover lift, shadow and glow
  are built in and are not these.
