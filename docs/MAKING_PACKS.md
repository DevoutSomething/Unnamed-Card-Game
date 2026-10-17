# Packs and the shop — the manual

Everything about card packs: what they are, how they work, how to make one, and how the
shop that sells them is put together.

You write Python; a script turns it into the C# the game compiles. No JSON, and **no
Import All / rebake** — that's only for cards.

**Where things live**

| Doc | What it's for |
|---|---|
| **this file** | how it works and how to use it |
| [PACKS_DESIGN.md](PACKS_DESIGN.md) | *why* it works this way — the decisions, so they don't get re-litigated |
| [PACKS_TOWIRE.md](PACKS_TOWIRE.md) | what the model accepts that the game doesn't act on **yet**. Check it before assuming a field does something |
| `CLAUDE.md` § Card packs | the short version, for someone working on the code |

---

## Contents

**Part 1 — How it works**
[The shape of the thing](#the-shape-of-the-thing) ·
[The pipeline](#the-pipeline-python-in-c-out) ·
[What happens when a pack opens](#what-happens-when-a-pack-opens) ·
[What happens when the shop opens](#what-happens-when-the-shop-opens) ·
[What a pack costs](#what-a-pack-costs) ·
[The one rule: no fallbacks](#the-one-rule-no-fallbacks)

**Part 2 — Making a pack**
[The loop](#the-loop) · [Your first pack](#your-first-pack) · [Slots](#slots) ·
[Filters](#filters-what-a-slot-may-roll) · [Weights](#weights-biasing-the-roll) ·
[Keep modes](#keep-modes-what-the-player-may-take) ·
[Slots that aren't cards](#slots-that-arent-cards) ·
[Duplicates and linked slots](#duplicates-and-linked-slots) ·
[Transmutes](#transmutes-a-pack-that-might-become-something-better) ·
[Copy and derive](#copy-and-derive) ·
[Reusing slots and filters](#reusing-slots-and-filters) ·
[Every pack field](#every-pack-field)

**Part 3 — The shop**
[The lineup](#the-lineup) · [Shop slot options](#shop-slot-options) ·
[Pool filters](#pool-filters-which-packs-may-land-here) · [Stock](#stock) ·
[Rerolls](#rerolls) · [Slot effects](#slot-effects-what-can-change-a-lineup) ·
[Amounts](#amounts-how-many-and-which-ones) ·
[What the player sees](#what-the-player-sees)

**Part 4 — Tools**
[The generator](#the-generator) · [What the validator catches](#what-the-validator-catches) ·
[Pack Studio](#pack-studio-the-gui) · [The simulator](#the-simulator-f1) ·
[The self-tests](#the-self-tests)

**Part 5 — Reference**
[Which options live on what](#which-options-live-on-what) · [Recipes](#recipes) ·
[Troubleshooting](#troubleshooting) · [Not built yet](#not-built-yet)

---
---

# Part 1 — How it works

## The shape of the thing

Two levels, same idea at both.

**A pack is a list of slots.** Each slot is one card position, and it carries a *filter*
saying which cards may land there, optional *weights* biasing which rarity shows up, and
a *keep mode* saying what the player may take.

```
Rare Pack
├── slot 0  in-class card, weighted 10/75/10/0/5   → Battle Healer
├── slot 1  in-class card, weighted 10/75/10/0/5   → Giant Ape
├── slot 2  in-class card, weighted 10/75/10/0/5   → Knight
└── slot 3  in-class card, weighted 10/75/10/0/5   → Stone Warden
```

**The shop is a list of slots too** — but a shop slot holds a *pack* rather than a card,
and its filter selects over the pack catalog rather than the card catalog.

```
Shop
├── slot 0  always "free"                 → Free Pack        (free, locked)
├── slot 1  any pack, tier ≤ Standard     → Rare Pack
├── slot 2  any pack, tier ≤ Standard     → Rare Pack
├── slot 3  any pack, tier ≥ Standard     → Legendary Pack
├── slot 4  any pack, tier ≥ Standard     → Rare Pack
├── slot 5  any pack, tier ≥ Premium      → Legendary Pack
└── slot 6  always "test"                 → (local test matches only)
```

Because it is the same idea twice, the vocabulary repeats: `Filter` picks cards,
`PackFilter` picks packs; a card slot has rarity weights, a shop slot has tier weights;
a slot that matches nothing is left empty in both cases.

**Stock, prices and rerolls belong to the SLOT, not to the pack.** The same pack landing
in two shop slots is two separate purchases, with two separate supplies, possibly at two
different prices (one slot can be free) and with their own reroll charges. That is the
single most important thing to know about the shop.

## The pipeline: Python in, C# out

```
tools/packs/catalog.py          you edit this
        │
        │  python tools/gen_packs.py
        ▼
Assets/Scripts/Core/Packs/PackCatalog.Generated.cs     machine-written, never edit
        │
        │  Unity notices and recompiles, a few seconds
        ▼
PackCatalog.All  /  PackCatalog.ShopSlots              what the game reads
```

**Why packs need no Import All when cards do:** a card is a ScriptableObject holding
*object references* (sprite → texture → art asset), and only the Unity editor can bind
those, which is what baking is for. A pack holds only strings — `ArtId`, `OpenAnim` —
resolved at runtime. So a pack is a plain C# class, and plain C# just compiles.

A pack that needs something the declarative model genuinely can't express goes in
`Assets/Scripts/Core/Packs/PackCatalog.Manual.cs`, which the generator never touches.
Use it rarely: Pack Studio can list a manual pack but not edit it.

> **Cards are a different story.** Pack prices are computed from each card's `goldCost`,
> which *is* baked. So rebalancing a card changes every pack price — after you run
> **Import All**.

## What happens when a pack opens

`PackRoller` (`Assets/Scripts/Core/Server/PackRoller.cs`) is the only place pack
randomness happens, and all of it goes through the match RNG so the host stays the single
authority and an online guest has nothing to desync on.

1. **The pack may become a different pack.** Each pack-level transmute is an independent
   roll, checked in order; the first that fires replaces the pack. Capped at 3 hops so an
   accidental loop can't hang the host.
2. **Slot order is decided.** Left to right by default; `roll_left_to_right=False`
   shuffles it. Order only matters when duplicates are forbidden — whoever rolls first
   gets the pick of a thin pool.
3. **Each slot rolls**, in that order:
   - the slot itself may transmute into a different slot;
   - a slot sharing a `link` name with one already rolled just reuses that card;
   - two pools are built: **everything the filter accepts** (used to judge whether a
     rarity is reachable at all) and **what's still spare** after duplicate prevention;
   - if the slot has weights, a rarity is rolled from them — dropping any weight with no
     matching card — then a card is picked uniformly from that rarity;
   - with no weights, a card is picked uniformly from everything that qualifies;
   - `PICK_1_OF(k)` repeats the pick `k` times to deal `k` candidates.
4. **The cards are dealt in slot order**, regardless of the order they were rolled in.
   `shuffle_order=True` shuffles the dealt order afterwards, so a fixed-rarity pack like
   the Test Pack doesn't give itself away.
5. **Problems are reported**, deduplicated per pack, as `PackContentWarningEvent`. They
   never block the opening.

Then the resolver (`CommandResolver.HandleBuyPack`) charges the player, puts the cards in
`Player.OpenPack`, and the shop UI takes over for the rip-and-pick.

**The order of checks when you click a pack** matters and is deliberate:

```
is it a real pack?  →  is a pack already open?  →  is it test-only outside a test match?
→  which slot was clicked, and does it still hold this pack?  →  does that slot have stock?
→  can you afford it?  →  ROLL  →  did it produce anything?  →  charge  →  open
```

Affordability is checked **before** the roll, because rolling advances the RNG — a buy
rejected for being too expensive would otherwise quietly shift every later roll in the
match.

## What happens when the shop opens

`CommandResolver.EnterShop` → `StockShopPacks` → `ShopRoller.Roll`, once per player:

1. Per-visit state resets (ShopReady, the open pack, removals).
2. **The lineup is rolled** from the authored shop slots. For each slot:
   - a slot that names a pack takes it, or nothing if that pack isn't available;
   - a pool slot gathers every pack that passes its filter, has `shop_weight > 0`, isn't
     test-only outside a test match, and isn't a `once_per_match` pack already shown;
   - if the slot biases by tier, a tier is rolled first (unreachable tiers dropped);
   - then a pack is picked weighted by each candidate's `shop_weight`.
3. **Each dealt slot gets its own stock and reroll charges** (see [Stock](#stock),
   [Rerolls](#rerolls)).
4. Every pack dealt is recorded in `Player.PacksOfferedThisMatch`, which is what makes
   `once_per_match` possible — and it applies *within* one lineup too, so such a pack
   can't fill two slots of the same shop.
5. `ShopRefreshedEvent` goes out; the view renders `Player.PackStock`.

**The lineup is state, not a view decision.** `ShopView` renders `Player.PackStock` and
never works out for itself which packs exist. When it used to, the view's idea and the
resolver's could drift and a tile could end up permanently unbuyable.

On leaving, the lineup is cleared. The next shop rolls a fresh one.

## What a pack costs

Every pack is **model-priced from the cards it can actually roll**. There is no second
costing model to keep in step: each card already carries a `goldCost` written by
`tools/cost_check.py --apply-gold`, so rebalancing a card reprices every pack holding it.

```
price = SUM over slots( slotEV × realization(keep) × slot.mult ) × pack.markup
        rounded to the nearest 25
```

- **`slotEV`** — the average `goldCost` of the cards that match the slot. If the slot has
  rarity weights, it's the weighted average, and a weight whose rarity has no matching
  card drops out rather than counting as free value.
- **`realization`** — how much of that you actually keep. Computed from the keep mode,
  never authored:

  | Keep mode | Realization | Why |
  |---|---|---|
  | `AUTO` | 1.00 | it goes straight in; you keep all of it |
  | `ANY` (default) | 0.75 | you tick roughly three of four |
  | `AT_MOST(k)` | 0.75 | this slot still shows one card, so it reads as `ANY` |
  | `EXACTLY(k)` | 0.60 | forced to take it, dud or not |
  | `PICK_1_OF(k)` | 1.0 + 0.15 × (k−1) | best-of-k beats one random card |

- **`slot.mult`** — a per-slot price lever, in case one slot should weigh more than its
  contents suggest. Default 1.0.
- **`markup`** — the one authored dial on the pack. 1.0 means "costs exactly what it is
  worth". This is Pack Studio's price slider.
- **`price=`** on the pack pins a hard number and skips all of the above. Only the free
  and test packs use it.

### Worked example

Say the hero opening a Rare Pack has an in-class pool of 10 Commons averaging 50 gold,
6 Rares averaging 120, 2 Epics averaging 240, and no Mythics or Legendaries. The pack's
four identical slots weight `common=10, rare=75, epic=10, legendary=5`, keep mode `ANY`.

```
Legendary weight 5   → no in-class Legendary exists, so it is DROPPED (and reported)
remaining weight     = 10 + 75 + 10 = 95
slotEV               = (10×50 + 75×120 + 10×240) / 95
                     = (500 + 9000 + 2400) / 95   =  125.3
per slot             = 125.3 × 0.75 (ANY) × 1.0 (mult)   =  94.0
four slots           = 375.8
× markup 1.0         = 375.8
rounded to 25        → 375 gold
```

### Prices are per hero

A slot with `hero_pool=True` only rolls cards that hero could be offered, so the same
pack is **worth different amounts to different heroes** and is priced accordingly. The
shop always uses the per-hero price (`pack.PriceFor(state, player)`); the global
`pack.GoldCost` averages over every card and is only used where no player is known.

A pack can therefore read *cheaper* than one of a lower tier — that is the model honestly
reporting that the better pack's pool is weak for that hero, not a pricing bug. Fix it
with card balance, not with a price override.

## The one rule: no fallbacks

The old pack system, when a rolled rarity had no card behind it, stepped **down** to the
next rarity. That quietly hid content gaps for months. The v2 rule, everywhere:

- **An unreachable rarity weight is dropped** and the rest renormalized — so the pack is
  still full, but it never rolls an outcome that can't happen.
- **A slot whose filter matches nothing comes back empty** rather than being filled with
  something the author didn't ask for.
- **A shop slot whose pool matches nothing is left out** — the shop shows five tiles
  instead of six.
- **Every one of those is reported**, deduplicated, as a warning event. A content gap
  stays loud.

The corollary: judge reachability on the slot's *whole* matching pool, never on what
duplicate prevention has left — otherwise spending a pack's only Epic reads as a gap.

---
---

# Part 2 — Making a pack

## The loop

1. Edit **`tools/packs/catalog.py`**
2. Run **`python tools/gen_packs.py`**
3. Unity notices and recompiles on its own (a few seconds). Press Play.

If you typo something, step 2 tells you exactly what and writes nothing.

```
$ python tools/gen_packs.py
wrote Assets/Scripts/Core/Packs/PackCatalog.Generated.cs - 4 pack(s), 16 slot(s), 7 shop slot(s)
```

Useful variants:

```
python tools/gen_packs.py --check      # just validate, write nothing
python tools/gen_packs.py --print      # show the C# it would write
python tools/packs/selftest.py         # check the authoring layer itself still works
```

**Never edit `PackCatalog.Generated.cs`** — the next run overwrites it.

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

That's a complete pack. `id` is what the rest of the game calls it, `name` is what the
player sees, and `slots` is the whole of what's inside. Leave `price` off and the model
works it out.

> **Naming rule:** call the variable `DRAGON_PACK`, not `DRAGON`. Bare names like `RARE`,
> `EPIC` and `LEGENDARY` are rarities, and a pack called `RARE` would silently shadow one.

Creating the object registers it — there's no separate list to add it to.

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
| `sharing_any=[CROSS_CLASS, UNIVERSAL]` | card is **one of** these sharing shapes (see below) |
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

### Sharing shapes — the one filter that widens

Every other filter field **narrows**, and they all AND together. That makes one thing
impossible to say: *"a universal card, or a cross-class one, or one of my hero's own"* —
because narrowing can never add the universal cards back in. `sharing_any` is the
exception. Every card is exactly **one** of five shapes, so a list of them unions:

| Shape | A card is this when | Who it reaches |
|---|---|---|
| `UNIVERSAL` | no real class | every hero |
| `ONE_CLASS` | one class | every hero with that class |
| `CROSS_CLASS` | 2+ classes, `archetypeMatch: "Any"` | every hero with one of them |
| `HERO_DEFINING` | 2+ classes, `archetypeMatch: "All"` | the single hero holding the pair |
| `SIGNED` | `heroes: [...]` | those heroes, classes ignored |

```python
Slot(hero_pool=True, sharing_any=[UNIVERSAL, ONE_CLASS])   # nothing hero-exclusive
Slot(sharing_any=[SIGNED])                                 # only signed cards
Slot(sharing_any=[CROSS_CLASS, UNIVERSAL, SIGNED])         # the union, 13 cards today
```

Blank means no restriction, which is almost always what you want. `neutral_only=True` is
the shorthand for `sharing_any=[UNIVERSAL]`.

Note which shape a single-class card is: **`ONE_CLASS`, not `CROSS_CLASS`**. With one
class `All` and `Any` mean the same thing, so "cross-class" has to mean *deliberately
shared across two or more* for the filter to be worth anything — ask for both shapes when
you want both.

`hero_pool=True` defers to the exact rule the shop and the draft already use
(`CardPoolRoller.ClassifyForPlayer`), so "a card from my classes" can never drift between
systems. It's also what makes a pack price per hero.

That rule reads a card's own `archetypes` plus its `archetypeMatch`, in this order:

| The card | Who can be offered it |
|---|---|
| `heroes: ["thief"]` | **only** Thief |
| `heroes: ["thief", "berserker"]` | **only** those two — a card shared by named heroes, no class needed |
| no archetypes (or Colorless only) | **every** hero — neutral |
| one archetype | every hero with that class |
| two+, `archetypeMatch: "All"` *(the default)* | only a hero holding **all** of them. Heroes have exactly two classes, so a two-class card belongs to one hero |
| two+, `archetypeMatch: "Any"` | every hero with **at least one** of them |

**Never pad a class with `Colorless`.** Colorless means "no class" and every reader
strips it before deciding anything, so `["Assassin", "Colorless"]` has always been exactly
`["Assassin"]` — it just *looks* like the sharing switch. Use `archetypeMatch` to widen a
card and leave Colorless for cards that genuinely have no class. `cards.py validate` warns
if the padding comes back.

**Signing wins outright.** The moment `heroes` is non-empty it decides on its own, and the
archetypes are not consulted — so `heroes` is how you share a card between specific heroes
rather than between classes, and how you keep a card off every hero but one. The
archetypes on a signed card still describe *what the card is*, so conjure filters and pack
slots with `archetypes_any` keep reading them; they just have no say in who is offered it.
That is why `ghost` can be Assassin + Bruiser and still be Thief's alone.

Tokens are never offered to anybody. `python tools/cards.py validate` errors on a card no
hero can reach and warns on a two-class card that doesn't say which mode it means — the
one case where the default silently decides something. In game, **F1 ▸ CARD POOL ▸ Who am
I?** prints the hero each player was actually given and every card it can deal them.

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
> renormalized, so the pack is still full. The game logs a warning naming the pack, rarity
> and hero so the content gap stays visible — it means you need more cards, not a
> different weight. Weights also drive the price, so a dropped weight makes the pack
> cheaper, honestly.

## Keep modes: what the player may take

```python
Slot(hero_pool=True, keep=ANY)            # default: tick it or bin it
Slot(rarity=LEGENDARY, keep=AUTO)         # goes straight in, no choice
Slot(hero_pool=True, keep=PICK_1_OF(3))   # deals 3 candidates, take exactly one
Slot(hero_pool=True, keep=AT_MOST(2))     # see everything, keep up to 2
Slot(rarity=COMMON, keep=EXACTLY(1))      # must take it, dud or not
```

Keep mode also changes what the pack is worth, so the price follows it automatically —
see the [realization table](#what-a-pack-costs). `PICK_1_OF(k)` is the only one that puts
more than one card on screen.

## Slots that aren't cards

```python
Slot(gold=150)              # a pile of gold
Slot(max_energy=1)          # +1 permanent max energy
Slot(augment="study_habit") # a specific augment ("" = a random one)
Slot(pack="free")           # a pack inside the pack
```

Set **at most one** payload per slot; the generator refuses two. A gold slot is priced at
its face value and a nested-pack slot at that pack's price; augment and max-energy slots
aren't priced yet. **These roll but don't pay out yet** — see
[Not built yet](#not-built-yet).

## Duplicates and linked slots

By default **a card can't fill two slots of the same pack**. Two ways to change that:

```python
Pack(..., allow_duplicates=True)          # anything can repeat
Slot(..., allow_duplicate=True)           # just this slot may repeat

Slot(rarity=EPIC, link="pair") * 2        # roll ONCE, both slots show it (2 copies)
```

A `link` name is shared: every slot carrying it rolls once and shows the same card. Use it
for "two copies of one thing", not for "two of the same kind".

## Transmutes: a pack that might become something better

```python
# 5% chance the whole pack becomes a Mythic Cache when opened
Pack(..., transmute=[Transmute(0.05, "mythic_cache")])

# 10% chance this one slot becomes a Legendary slot
Slot(hero_pool=True, transmute=[Transmute(0.10, Slot(rarity=LEGENDARY))])
```

Chances are 0–1, each rolled independently in order, and chained at most 3 deep. A
pack-level transmute names a **pack id**; a slot-level one names a **whole Slot**.

**Keep chances small** — transmute chance is deliberately left out of the price, so a big
chance would make a pack quietly underpriced. A transmute target usually wants
`shop_weight=0` so it can't also be bought directly.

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

On a derived pack these are **recorded as well as applied**, so when the parent changes,
the child re-reads it and replays its own edits on top.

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

> Variables like `IN_CLASS` and `DRAGONS` are **not** preserved by a Pack Studio save —
> the GUI rewrites `catalog.py` with every pack spelled out. Reasoning you want to keep
> belongs in the pack's `note=` field, which *is* written back out as a comment.

## Every pack field

| Field | Default | What it does |
|---|---|---|
| `id=` | — | what the rest of the game calls it. Alphanumeric + underscores |
| `name=` | — | what the player sees |
| `description=` | `""` | the line under the name on the hover card |
| `note=` | `""` | a design note, written out as a comment above the pack. Survives a GUI save; loose comments don't |
| `tier=` | `STANDARD` | `BASIC < STANDARD < PREMIUM < FEATURE < APEX`. How good the *pack* is, nothing to do with card rarity. Shop slots filter on it |
| `slots=` | `[]` | the whole of what's inside |
| `price=` | computed | pins a hard price. Leave it off and the model prices the pack from the cards its slots can roll, **per hero** |
| `markup=` | `1.0` | fraction of its worth the player pays. 1.0 = fair |
| `art=` | the pack id | `Resources/UI/Packs/pack_<art>.png` |
| `idle_anim=`, `hover_anim=`, `open_anim=`, `transmute_anim=` | none | named effects |
| `tags=` | `[]` | free-form, so a shop slot or a grant can gather packs by theme |
| `shop_weight=` | `100` | relative chance of filling a pool shop slot. **0 = never rolled** — for transmute targets, grant-only packs, templates, and any pack pinned to its own slot |
| `stock=` | `1` | how many purchases that pack brings to a shop slot. `None` = never runs out. Counted **per slot** |
| `once_per_match=` | `False` | never offered twice in a match, including twice in one shop |
| `requires_tags_all=`, `requires_tags_any=` | none | player tags needed to see it (not checked yet) |
| `test_only=` | `False` | local test matches only, enforced by the resolver |
| `transmute=` | `[]` | chances to become a different pack |
| `roll_left_to_right=` | `True` | off = roll slots in a random order |
| `allow_duplicates=` | `False` | may one card fill two slots |
| `shuffle_order=` | `False` | shuffle the dealt order so it tells nothing |

---
---

# Part 3 — The shop

## The lineup

The shop sells **packs and nothing else** — individual card offers are gone. Its lineup is
a list of slots at the bottom of `catalog.py`. Change the number of slots by adding or
removing lines; the shop UI sizes its tiles to fit however many there are.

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

A slot either **names a pack** or holds a **pool** to roll from. A pool slot picks among
every pack that passes its filter, weighted by each pack's `shop_weight`.

**A pack pinned to its own slot should set `shop_weight=0`**, or it can roll into a pool
slot as well and show up twice — that's why the free and test packs do. A named slot
ignores the weight entirely, which is the point: being pinned is not winning a lottery.

A slot whose pool matches nothing is **left out**, not filled with a substitute, and the
generator warns you at build time. A slot naming a test-only pack is skipped outside a
local test match, which is how the Test Pack gets a slot of its own without costing you a
real one.

## Shop slot options

| What you write | Default | What it means |
|---|---|---|
| `pack="free"` | none | pin one pack here; no rolling |
| `pool=PackFilter(...)` or inline fields | empty | which packs may land here |
| `weights_by_tier={PREMIUM: 70, FEATURE: 30}` | none | bias the roll by tier before `shop_weight` applies. A tier with no candidate is dropped and reported |
| `stock=3` | none | override what the pack brings. `None` = use the pack's |
| `rerolls=1` | `0` | reroll charges this slot starts each visit with |
| `free=True` | `False` | this slot's pack costs nothing, whatever it's worth |
| `locked=True` | `False` | rerolls and **every** slot effect skip it |
| `rerollable=False` | `True` | a reroll may not change which pack sits here |

## Pool filters: which packs may land here

Inline on `ShopSlot(...)`, or as `pool=PackFilter(...)` — one or the other, not both.

| What you write | What it means |
|---|---|
| `tier=FEATURE` | exactly that tier |
| `tier_at_least=`, `tier_at_most=` | a bound |
| `tags_any=`, `tags_all=`, `tags_none=` | by the pack's `tags` |
| `pack_ids=`, `exclude_pack_ids=` | by name |
| `price_min=`, `price_max=` | by what the pack costs **this player** |
| `affordable=True` | only packs they can pay for right now |

Price and affordability are evaluated per hero, like everything else about a pack's price.

## Stock

```
slot stock = ShopSlot.stock  (if set)  else  Pack.stock        then + Player.PackStockBonus
```

- `Pack(stock=1)` is the rule: one slot, one purchase. `stock=None` never runs out — only
  the Test Pack uses that, deliberately.
- `ShopSlot(stock=3)` overrides it for that position.
- `Player.PackStockBonus` is a lasting per-player grant that deepens **every limited slot**
  on every future shop. An unlimited slot ignores it, and it can never stock a slot at 0.

Because stock is per slot, **the same pack in two slots is two supplies**. With today's
four packs the two Standard-capped slots can only hold the Rare Pack, so it really does
appear twice — and really can be bought twice.

Buying names the **slot**, not just the pack (`BuyPackCommand.SlotIndex`), because the
same pack could sit in a free slot and a paid one. A click whose slot has since been
rerolled is refused rather than redirected to whatever is there now.

## Rerolls

A reroll puts a **different pack** in one slot. Charges live on the slot:

```
slot charges = ShopSlot.rerolls + Player.ShopRerollBonus     (0 for a slot that can't be rerolled)
```

**Why per slot and not one pool per player:** a pool can only ever express "more rerolls".
Per slot, an effect can say "+1 on every slot", "+2 on two random slots", or "+1 on the
slots holding a Premium pack", and those are three different effects.

Three rules:

- **A slot that can't be rerolled never receives a charge** — no dead charges piling up on
  the locked free slot.
- **A reroll doesn't refill the charge that paid for it.** The new pack brings its own
  stock; the charge count is left alone.
- **A reroll that has nothing else to roll is refused**, before the charge is spent and
  before any randomness is used. A slot whose pool only one pack passes genuinely cannot
  be rerolled, and saying so is better than silently rolling the same pack back in.

Charges are what a **player** spends. An *effect* that rerolls slots doesn't need or
consume them — `ShopSlotEffects.Reroll` rerolls outright.

## Slot effects: what can change a lineup

`ShopSlotEffects` (`Assets/Scripts/Core/Server/ShopSlotEffects.cs`) is the **one place**
anything changes a lineup after it's dealt. This is the surface spells, guy abilities,
augments, match events and player tags will call.

| Effect | What it does |
|---|---|
| `AddStock(which, n, where?)` | deepens a slot's supply |
| `AddRerolls(which, n, where?)` | puts reroll charges on a slot |
| `MakeFree(which, where?)` | that slot's pack costs nothing this visit |
| `Reroll(which, problems?, where?)` | a different pack lands in the slot |
| `BumpTier(which, steps, problems?, where?)` | re-rolls the slot against a raised tier floor |

Every one takes the same two selectors:

- **`which`** — an [`Amount`](#amounts-how-many-and-which-ones): all of them, N at random,
  exactly the first N, a random count in a range.
- **`where`** — an optional `PackFilter`, matched against the pack **currently sitting in
  the slot**. So "restock the tribe packs" or "+1 reroll on the Premium-or-better slots"
  needs no new vocabulary.

The filter runs **before** the amount, so "2 random Premium slots" means two of the
Premium ones, not two at random that might not be Premium.

A **locked** slot is skipped by all of them — that's what protects the guaranteed freebie.
Each returns how many slots it actually changed, so a caller can report honestly or refuse
to spend a charge on nothing.

```csharp
// every slot gets a reroll
ShopSlotEffects.AddRerolls(state, player, Amount.All(), 1);

// two random slots get two more purchases each
ShopSlotEffects.AddStock(state, player, Amount.Random(2), 2);

// the expensive slots get a reroll; the cheap ones don't
ShopSlotEffects.AddRerolls(state, player, Amount.All(), 1,
    new PackFilter { TierAtLeast = PackTier.Premium });

// push every slot that can go up a tier
ShopSlotEffects.BumpTier(state, player, Amount.All(), steps: 1);
```

> These are C# calls, not something you author in `catalog.py`. What's missing is the
> *trigger* — nothing in the game calls them yet except the dev panel. See
> [PACKS_TOWIRE.md](PACKS_TOWIRE.md) item 4.

## Amounts: "all", "2 at random", "1–3"

One vocabulary, used anywhere something acts on a number of things — how many shop slots
an effect hits, how many packs a grant gives, how much stock to add.

| Python (authoring) | C# (effects) | What it means |
|---|---|---|
| `ALL` | `Amount.All()` | every one of them |
| `ONE` | `Amount.Exactly(1)` | exactly one |
| `EXACTLY_N(2)` | `Amount.Exactly(2)` | the first 2, in order |
| `RANDOM(2)` | `Amount.Random(2)` | 2 of them, chosen at random |
| `RANDOM_BETWEEN(1, 3)` | `Amount.Between(1, 3)` | a random count from 1 to 3 |

Random picks never repeat a target and never ask for more than exist. They roll through
the match RNG, so the host stays the only authority.

> `ALL` is an *Amount*. The list of every pack is `ALL_PACKS`.

## What the player sees

A shop tile is the pack art, a price strip, and a row of two little chips underneath for
the things that belong to the **slot** rather than the pack in it:

```
┌──────────────────┐
│                  │
│    pack art      │
│   [PACK NAME]    │
│                  │
├──────────────────┤
│    235 GOLD      │   the price strip — this slot's price, so FREE if the slot is free
├──────────────────┤
│[REROLL 2][1 LEFT]│   this slot's charges, and this slot's stock
└──────────────────┘
```

- `REROLL n` greys out at 0 rather than disappearing, so it says *why* it can't be
  clicked. A locked slot shows only the stock chip.
- Stock reads `3 LEFT` (green) / `1 LEFT` (grey) / `0 LEFT` (red) / `NO LIMIT`.
- The header's "n REROLLS" is the whole shelf's total; spending is per slot.
- **Hovering** lifts the tile off the shelf with a shadow and a glow, and fills the
  details card below it: description, the authored odds per rarity, where the pack draws
  from, that slot's stock, and its tags.

The hover card shows the **authored** odds, not this hero's. A weight no card can satisfy
still appears there, deliberately — the shop is not where you want to learn about a
content gap. [The simulator](#the-simulator-f1) is.

---
---

# Part 4 — Tools

## The generator

```
python tools/gen_packs.py            # write the C#
python tools/gen_packs.py --check    # validate only
python tools/gen_packs.py --print    # dump the C# to stdout
```

Or, in Unity: **Cards ▸ Pipeline ▸ Generate Packs** / **Validate Packs**.

It validates everything first and writes nothing if anything fails. Slots that no pack can
fill today come out as **warnings** rather than errors — writing `tier_at_least=APEX` the
day before you author the Apex pack is reasonable, and the game copes.

## What the validator catches

**Packs:** duplicate ids · a pack with no slots · a non-positive markup · stock below 1 ·
a negative shop weight · a tier that isn't real · transmutes pointing at a pack that
doesn't exist · a chance outside 0–1 · nested packs that don't exist · a keep count of
zero · a non-positive slot mult · two payloads on one slot · a rarity or archetype that
isn't real · negative or all-zero weights · `only_in_deck` with `allow_in_deck=False`
(matches nothing, ever) · `energy_min` above `energy_max` · misspelled field names.

**The shop:** `set_shop` never called · a slot naming a pack that doesn't exist · a named
slot that *also* sets a pool (the pool would be silently ignored) · stock below 1 ·
negative rerolls · rerolls on a slot that can't be rerolled (the charges could never be
spent) · a tier that isn't real · a pool naming an unknown pack · negative or all-zero
tier weights · `price_min` above `price_max`.

It does **not** know whether any cards actually match your filter — that depends on the
card catalog at runtime, and shows up as a warning event plus the simulator.

## Pack Studio (the GUI)

    python tools/pack_editor.py

Left is every pack; right is the one you picked. Save (Ctrl+S) rewrites `catalog.py` and
runs the generator, so Unity recompiles on its own.

- Sections **fold away**. Only Identity and Slots start open; a shut section shows a
  one-line summary of anything you set inside it, so folding never hides that a field is
  in use.
- Every slot says **how many cards it can actually roll**, under its filters, updated as
  you type: `matches 17-31 of 47 card(s), depending on hero`. A filter that matches
  **nothing** turns red and says so — that is an error, not a style note, because the
  roller does not substitute: the slot comes back empty and raises a content warning. The
  count is computed by `tools/packs/cardmatch.py`, which is diffed against the real
  `CardFilter` so the number is the one the game will honour.
- Every choice box is **searchable with a scrollable dropdown**. Click ▾ (or press Down)
  to browse the whole list; typing narrows that same list rather than replacing it, so a
  long vocabulary — every card id, every ability — stays usable when you don't know what
  you're looking for. Up/Down move, Enter takes, Escape closes, and a half-typed value
  snaps to the nearest real one when you leave it.
- Tags, tribes, archetypes and card ids are **tag boxes**: the same dropdown, but clicking
  a suggestion (or pressing Enter) adds a chip, and each chip has an x. Typing something
  new is allowed — the list is a convenience, not a vocabulary.
- **New pack** starts valid and sensible: four in-class cards. You are never staring at a
  form of blanks.
- Slots are edited as **slot types with a copy count**. Each slot has a **Copies in pack**
  field, so a pack of 3 of one slot and 12 of another is two slot editors, not fifteen. It
  is exactly `Slot(...) * n` in `catalog.py`: every copy rolls its own card, and the pack
  still holds a flat list, so the generator, pricing and roller see no difference. On
  load, consecutive identical slots group into one type (the same rule the writer uses to
  collapse runs). So a duplicated type that you leave unedited merges back into its
  neighbour on the next save.
- The **Slot library** row under the Slots heading lists ★ saved slots plus every distinct
  slot already used in any pack. Pick one, set ×n, **Insert**. Each slot's **Save to
  library…** button names and saves it. Inserting **copies**: editing or removing a library
  entry never changes a pack that already used it. The library lives in
  `tools/packs/slot_library.py` (authoring only — the game never reads it). It is written
  in the same canonical `Slot(...)` style, saved at once (not by Save + generate), refused
  if it wouldn't round-trip, and backed up to `.bak`.
- **Hover any pack in the list** to see its tier, price, stock, every slot in plain words,
  and how it relates to other packs.

Saving refuses anything it can't reproduce exactly (it emits, re-reads, re-emits and
compares) and keeps a `.bak` of the previous file. The shop lineup is written back out
too — it has to be, or a save would quietly leave the game with no shop.

**It does not edit the shop.** The lineup is hand-edited in `catalog.py` for now; the GUI
only preserves it.

### Linked vs separate duplicates

| Button | What you get |
|---|---|
| **Duplicate — linked** | `derive()`. Keeps reading the original, so changing the original's values changes this one too. Use it for a family that should stay in step. |
| **Duplicate — separate** | `copy()`. A snapshot taken now; the original can change freely and this won't follow. |

The form says which you're looking at, the list's **Link** column shows `→ parent` or
`n linked`, and **Unlink from parent** bakes a linked pack into a standalone one that
keeps everything it currently has.

Because a linked parent feeds its children, editing a parent is editing several packs at
once — which is why the link is stated at the top of the form rather than buried.

### Adding a new field to the form

The form is built from spec lists, so a new pack or slot feature is **one line** — no
widget code:

```python
# tools/pack_editor.py, in PACK_SECTIONS or SLOT_SECTIONS
("intn", "my_new_field", "My new field", "a hint shown beside it", None),
```

The kinds are `str` · `text` (wider) · `int` · `intn` (blank = none) · `float` · `bool` ·
`choice` (searchable; pass the options as the last item) · `tags` (chips; pass suggestions
as the last item). Add the matching field to `model.py`, map it in `gen_packs.py`, and it
is editable, saved, generated and summarised automatically.

## The simulator (F1)

In a local test match, **F1 ▸ SIMULATE A PACK (x1000)** opens a pack a thousand times on a
scratch state and reports what actually comes out: the real rarity spread, the price
against what it's worth, and every filter that matched nothing.

Reading a pack's authored weights tells you what you *meant*. This tells you what it
*does* — for the hero you're playing, against the cards that currently exist. It's the
right way to find a content gap.

**F1 ▸ SHOP SLOTS** drives the slot effects by hand, since nothing in the game grants them
yet: `+1 Reroll (all)`, `+1 Reroll (2 slots)`, `+2 Stock`, `Reroll All`, `Bump a Tier`.
Open a shop first — they act on its lineup.

## The self-tests

```
python tools/packs/selftest.py     # the authoring layer: copy vs derive, the validator,
                                   # deterministic generation, the shop surviving a save,
                                   # and that the generated C# matches catalog.py
```

In Unity: **Window ▸ General ▸ Test Runner ▸ EditMode ▸ Run All** covers the C# side
(`PackTests`, `PackRollerTests`, `PackPricingTests`, `AmountTests`, `ShopTests`).

---
---

# Part 5 — Reference

## Which options live on what

Five objects, five vocabularies. The commonest mistake is reaching for one on the wrong
object, so:

| Object | What it is | What it carries |
|---|---|---|
| **`Pack`** | one kind of pack | identity, tier, art, price/markup, stock, availability, transmutes, roll order — and its slots |
| **`Slot`** | one card position in a pack | a `Filter`, rarity `weights`, a `keep` mode, `mult`, `link`, `allow_duplicate`, slot transmutes, or a non-card payload |
| **`Filter`** | which **cards** a slot may roll | rarity, class, hero signing, tribe, tags, card ids, energy, kind, ability, stats, deck ownership, gold |
| **`ShopSlot`** | one pack position in the shop | a named `pack` **or** a `pool`, tier weights, `stock`, `rerolls`, `free`, `locked`, `rerollable` |
| **`PackFilter`** | which **packs** a shop slot may roll | tier, pack tags, pack ids, price, affordability |

Filter fields can be written **inline** on the thing that owns them —
`Slot(rarity=EPIC, hero_pool=True)` and `ShopSlot(tier_at_least=PREMIUM)` — or passed
whole as `filter=` / `pool=`. Never both at once.

Ordered enums, low to high:

```
rarity:  COMMON < RARE < EPIC < MYTHIC < LEGENDARY
tier:    BASIC < STANDARD < PREMIUM < FEATURE < APEX
```

## Recipes

**A tribe pack that joins the shop automatically**

```python
DRAGON_PACK = Pack(
    id="dragon_hoard", name="Dragon Hoard", tier=PREMIUM,
    tags=["tribe"],
    slots=Slot(tribes_any=["dragon"], hero_pool=True) * 4,
)
```
No shop edit needed — the existing `tier_at_least=STANDARD` and `tier_at_least=PREMIUM`
slots will start rolling it. Give it `shop_weight=40` if it should be rarer than the
staples.

**A hero-locked pack**

```python
BERSERKER_PACK = Pack(
    id="berserker_rage", name="Berserker's Rage", tier=FEATURE,
    slots=Slot(hero="berserker", rarity_at_least=RARE) * 3,
)
```
Nothing matches for other heroes, so it prices at 0 for them — pin it to a slot or gate it
on a player tag once those land, rather than letting it roll into a general pool.

**A draft-style pack**

```python
CHOICE_PACK = Pack(
    id="choose", name="Collector's Choice", tier=PREMIUM,
    slots=Slot(hero_pool=True, rarity_at_least=RARE, keep=PICK_1_OF(3)) * 2,
)
```
Two picks, three candidates each. The price follows automatically — best-of-3 is worth
1.30× one random card.

**A guaranteed hit, plus filler**

```python
MYTHIC_PACK = Pack(
    id="mythic_cache", name="Mythic Cache", tier=FEATURE, shop_weight=0,
    slots=[
        Slot(rarity_at_least=MYTHIC, hero_pool=True, keep=AUTO),
        Slot(hero_pool=True, weights=weights(common=50, rare=40, epic=10)) * 3,
    ],
)
```
`shop_weight=0` keeps it out of the shop — this one is a transmute target or a grant.

**A pack that can't give you what you already own**

```python
Slot(hero_pool=True, allow_in_deck=False) * 4
```

**A shop slot that only ever shows cheap packs**

```python
ShopSlot(price_max=200)
```

**A shop with eight slots and two freebies**

```python
set_shop(
    ShopSlot(pack="free", free=True, locked=True, rerollable=False),
    ShopSlot(tier_at_most=STANDARD, free=True, locked=True),
    ShopSlot(tier_at_most=STANDARD) * 2,
    ShopSlot(tier_at_least=STANDARD) * 2,
    ShopSlot(tier_at_least=PREMIUM, rerolls=1),
    ShopSlot(pack="test", locked=True, rerollable=False),
)
```

## Troubleshooting

**"My pack doesn't show up in the shop."**
Check `shop_weight` isn't 0, that some shop slot's pool actually accepts its tier and
tags, and that it isn't `test_only` in a non-test match. `python tools/gen_packs.py` warns
about slots nothing can fill, which catches the reverse case.

**"The shop is showing five tiles, not six."**
A slot's pool matched nothing. The generator warns at build time; the game also emits a
`PackContentWarningEvent` naming the slot.

**"My pack is free / costs almost nothing."**
Its slots match nothing (or only cheap cards) for that hero. `price` is computed from the
cards that match — run the simulator to see the real pool. A pack whose filter matches
zero cards is worth zero, honestly.

**"A pack of better cards is cheaper than a worse one."**
That's the model reporting that the better pack's pool is undertuned for its rarity. Fix
the cards (`python tools/cost_check.py --under`), not the price.

**"My rarity never comes up."**
There is probably no card of that rarity matching the slot's filter for that hero, so the
weight was dropped. The pack opens with a warning saying exactly that.

**"I changed a card and the pack price didn't move."**
Card prices are baked. Run **Cards ▸ Pipeline ▸ Import All** in Unity.

**"I changed a pack and nothing happened."**
Run `python tools/gen_packs.py`, and check Unity actually recompiled (click into the
editor window to make it refresh).

**"The GUI ate my comment."**
Pack Studio rewrites `catalog.py` wholesale. Put reasoning in the pack's `note=` field,
which is written back out as a comment.

**"The same pack appears twice in the shop."**
That's allowed and usually intended — each slot has its own stock. If it's a pack you
pinned to its own slot, set `shop_weight=0` so it can't also roll into a pool slot.

## Not built yet

The authoring model accepts all of these, but the game doesn't act on them yet. Writing
them now is fine — they'll start working as the phases land.
[PACKS_TOWIRE.md](PACKS_TOWIRE.md) is the burn-down list.

- **Player tags** (`requires_tags_*`) aren't checked — nothing grants tags.
- **Nothing grants slot effects.** `ShopSlotEffects`, `PackStockBonus` and
  `ShopRerollBonus` all work; no spell, ability or augment calls them. F1 ▸ SHOP SLOTS
  until one does.
- **Keep modes** other than `ANY` roll and price correctly, but the UI still shows plain
  ticking.
- **Non-card slots** (`gold=`, `augment=`, `max_energy=`, `pack=`) roll as empty — the
  resolver hands nothing out.
- **`rerollable` on a pack Slot** (rerolling one card inside an open pack) is recorded and
  unread. Shop-slot rerolls are a different thing and do work.
- **A per-slot discount** (as opposed to free) isn't modelled; "packs cost 20% less" has
  nowhere to live.
- **Transmutes roll but don't announce themselves** — no reveal animation.
- **Animations** (`idle_anim` / `hover_anim` / `open_anim` / `transmute_anim`) are
  recorded; only the existing rip plays. The shop tile's hover lift, shadow and glow are
  built in and are not these.
- **Pack art has no fallback** — a missing `pack_<art>.png` shows a flat tile.
- **The build fingerprint doesn't hash packs**, so two builds with different pack
  catalogs still look compatible to each other online.
- **Pack Studio doesn't edit the shop** — it preserves `set_shop(...)` across a save.
