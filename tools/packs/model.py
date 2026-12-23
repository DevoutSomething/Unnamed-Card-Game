"""
The pack authoring model — the vocabulary you write packs in.

You don't edit this file to make a pack; you edit `catalog.py`. This file is the
list of everything a pack is *allowed* to say, which is also exactly what the
future pack GUI will put in its dropdowns.

Hard rule: a pack is DATA. No logic, no lambdas, no conditions in code. Anything
a pack expresses has to be a field here, because `gen_packs.py` turns these
objects into C# the game compiles, and a GUI has to be able to round-trip them.
If you need something genuinely exotic, write that one pack by hand in
`Assets/Scripts/Core/Packs/PackCatalog.Manual.cs` instead.

Read `docs/MAKING_PACKS.md` for the friendly version with worked examples.
"""

from __future__ import annotations

import copy as _copy
from dataclasses import dataclass, field, replace
from typing import Dict, List, Optional, Sequence, Tuple, Union

# ---------------------------------------------------------------------------
# Vocabulary. These strings are the C# enum member names — keep them in sync
# with Assets/Scripts/Core/Packs/*.cs and Assets/Scripts/ScriptableObjects/Card.cs.
# ---------------------------------------------------------------------------

# Card rarity, low to high. Ordered, so "at least Rare" is a comparison.
COMMON, RARE, EPIC, MYTHIC, LEGENDARY = "Common", "Rare", "Epic", "Mythic", "Legendary"
RARITIES = (COMMON, RARE, EPIC, MYTHIC, LEGENDARY)

# Card classes.
COLORLESS, TANK, BRUISER, ASSASSIN, MAGE, HEALER = (
    "Colorless", "Tank", "Bruiser", "Assassin", "Mage", "Healer")
ARCHETYPES = (COLORLESS, TANK, BRUISER, ASSASSIN, MAGE, HEALER)

# How a CARD's class list is read when deciding whose pool it is in. Named
# MATCH_* because plain ANY/ALL already mean a keep mode and an amount.
MATCH_ALL = "All"   # the hero must have EVERY class the card lists (the default)
MATCH_ANY = "Any"   # the hero needs just ONE of them, so the card is cross-class
ARCHETYPE_MATCHES = (MATCH_ALL, MATCH_ANY)

# WHO a card is shared with. Every card is exactly one of these, so a slot asks
# for a LIST of them and they union - the one filter that widens rather than
# narrows, because no amount of narrowing can add the universal cards back in.
UNIVERSAL = "Universal"          # no real class: every hero
ONE_CLASS = "OneClass"           # one class: every hero with it
CROSS_CLASS = "CrossClass"       # 2+ classes read as Any: every hero with one
HERO_DEFINING = "HeroDefining"   # 2+ classes read as All: the one hero with the lot
SIGNED = "Signed"                # heroes=[...]: those heroes, classes ignored
SHARINGS = (UNIVERSAL, ONE_CLASS, CROSS_CLASS, HERO_DEFINING, SIGNED)

# Pack tier, low to high. Separate from card rarity on purpose: tier is how good
# the PACK is, rarity is how rare its CARDS are. Ordered, so a shop slot can ask
# for "Premium or better" and an ability can do "tier + 1".
BASIC, STANDARD, PREMIUM, FEATURE, APEX = (
    "Basic", "Standard", "Premium", "Feature", "Apex")
TIERS = (BASIC, STANDARD, PREMIUM, FEATURE, APEX)

# What kind of card a slot may roll.
ANY_KIND, GUY, SPELL = "Any", "Guy", "Spell"


@dataclass(frozen=True)
class Keep:
    """How the player gets to keep what a slot rolled. Also sets the slot's
    'realization factor' when pricing — see docs/MAKING_PACKS.md."""
    mode: str
    count: int = 0


AUTO = Keep("Auto")            # goes straight in, no choice
ANY = Keep("Any")              # the default: tick it or bin it


def AT_MOST(k: int) -> Keep:
    """See every card, but keep at most k of them."""
    return Keep("AtMost", k)


def PICK_1_OF(k: int) -> Keep:
    """The slot deals k candidates and you take exactly one. Draft-style."""
    return Keep("PickOne", k)


def EXACTLY(k: int) -> Keep:
    """You must take k, dud or not."""
    return Keep("Exactly", k)



# ---------------------------------------------------------------------------
# Amount — "how many", and which ones
#
# Used anywhere something acts on a number of things: how many shop slots an
# effect hits, how many packs a grant gives, how much stock to add. One shared
# vocabulary so "all of them" and "2 at random" mean the same everywhere.
# ---------------------------------------------------------------------------

@dataclass(frozen=True)
class Amount:
    """How many, and whether they're picked in order or at random.

    mode: "All"           - every one of them
          "Exactly"       - the first `low`, in order
          "Random"        - `low` of them, chosen at random
          "RandomBetween" - a random count in [low, high], chosen at random
    """
    mode: str
    low: int = 0
    high: int = 0

    def describe(self) -> str:
        if self.mode == "All":
            return "all"
        if self.mode == "Exactly":
            return f"{self.low}"
        if self.mode == "Random":
            return f"{self.low} at random"
        return f"{self.low}-{self.high} at random"


ALL = Amount("All")


def EXACTLY_N(n: int) -> Amount:
    """The first n, in order."""
    return Amount("Exactly", n)


def RANDOM(n: int) -> Amount:
    """n of them, chosen at random."""
    return Amount("Random", n)


def RANDOM_BETWEEN(low: int, high: int) -> Amount:
    """A random count between low and high, chosen at random."""
    return Amount("RandomBetween", low, high)


ONE = EXACTLY_N(1)


# ---------------------------------------------------------------------------
# PackFilter — which PACKS qualify (the card-filter idea, one level up)
# ---------------------------------------------------------------------------

@dataclass
class PackFilter:
    """Which packs a shop slot may roll, or a grant may hand out.

    Same shape as Filter: everything optional, everything ANDs together, and an
    empty filter means every pack that is currently offerable to the player.
    """

    tier: Optional[str] = None
    tier_at_least: Optional[str] = None
    tier_at_most: Optional[str] = None

    tags_any: List[str] = field(default_factory=list)
    tags_all: List[str] = field(default_factory=list)
    tags_none: List[str] = field(default_factory=list)

    pack_ids: List[str] = field(default_factory=list)
    exclude_pack_ids: List[str] = field(default_factory=list)

    price_min: Optional[int] = None
    price_max: Optional[int] = None
    affordable: bool = False        # only packs the player can pay for right now

    def copy(self, **overrides) -> "PackFilter":
        out = _copy.deepcopy(self)
        for key, value in overrides.items():
            _require_field(out, key, "PackFilter")
            setattr(out, key, value)
        return out


_PACK_FILTER_FIELDS = tuple(PackFilter.__dataclass_fields__.keys())


# ---------------------------------------------------------------------------
# ShopSlot — one position in the shop
# ---------------------------------------------------------------------------

@dataclass
class ShopSlot:
    """One pack position in the shop.

    Either a fixed pack:

        ShopSlot(pack="free", locked=True)

    or a POOL to roll from, filtered and biased exactly like a card slot:

        ShopSlot(tier_at_least=PREMIUM, weights_by_tier={PREMIUM: 70, FEATURE: 30})

    Stock and reroll charges are both per slot, so the same pack rolled into
    two slots gives two independent supplies, and an effect can hand a reroll
    to one slot without touching the rest.
    """

    pack: Optional[str] = None          # a fixed pack id; None = roll from the pool
    pool: PackFilter = field(default_factory=PackFilter)
    weights_by_tier: Optional[Dict[str, int]] = None

    stock: Optional[int] = None         # override what the pack brings; None = use the pack's
    free: bool = False                  # this slot's pack costs nothing
    locked: bool = False                # rerolls and slot effects skip it
    rerollable: bool = True

    # Reroll charges THIS SLOT starts each visit with. 0 is the rule - a reroll
    # is something an effect grants, not something the shop hands out. Charges
    # live on the slot, not in one pool per player, so an effect can say "+1 on
    # every slot", "+2 on two random slots" or "+1 on the Premium slots" and
    # mean three different things. Player.ShopRerollBonus adds on top of this.
    rerolls: int = 0

    def __init__(self, pack: Optional[str] = None, pool: Optional[PackFilter] = None, **kwargs):
        inline = {k: kwargs.pop(k) for k in list(kwargs) if k in _PACK_FILTER_FIELDS}
        if pool is not None and inline:
            raise ValueError(
                "ShopSlot(): pass pool=... OR inline pool fields, not both "
                f"(got pool= plus {sorted(inline)})")
        self.pack = pack
        self.pool = pool if pool is not None else PackFilter(**inline)
        self.weights_by_tier = kwargs.pop("weights_by_tier", None)
        self.stock = kwargs.pop("stock", None)
        self.free = kwargs.pop("free", False)
        self.locked = kwargs.pop("locked", False)
        self.rerollable = kwargs.pop("rerollable", True)
        self.rerolls = kwargs.pop("rerolls", 0)
        if kwargs:
            raise ValueError(f"ShopSlot(): unknown argument(s) {sorted(kwargs)}")

    def __mul__(self, n: int) -> List["ShopSlot"]:
        if not isinstance(n, int) or n < 0:
            raise ValueError("ShopSlot * n needs a non-negative integer")
        return [_copy.deepcopy(self) for _ in range(n)]

    __rmul__ = __mul__


# The shop lineup. Edited like a pack's slots; set by catalog.py.
SHOP: List[ShopSlot] = []


def set_shop(*slots) -> List[ShopSlot]:
    """Define the shop lineup. Nested lists flatten, so `ShopSlot(...) * 3` works."""
    SHOP.clear()
    for item in slots:
        if isinstance(item, ShopSlot):
            SHOP.append(item)
        elif isinstance(item, (list, tuple)):
            SHOP.extend(_flatten_shop(item))
        else:
            raise ValueError(f"set_shop() takes ShopSlot objects, got {type(item).__name__}")
    return SHOP


def _flatten_shop(items) -> List[ShopSlot]:
    out: List[ShopSlot] = []
    for item in items:
        if isinstance(item, ShopSlot):
            out.append(item)
        elif isinstance(item, (list, tuple)):
            out.extend(_flatten_shop(item))
        else:
            raise ValueError(f"shop slots must be ShopSlot objects, got {type(item).__name__}")
    return out


# ---------------------------------------------------------------------------
# Filter — what cards qualify
# ---------------------------------------------------------------------------

@dataclass
class Filter:
    """Which cards a slot is allowed to roll.

    Every field is optional and they all AND together: a filter that sets
    nothing matches the whole catalog, and each field you set narrows it.
    Tokens are never matched by anything.

    A Filter can be shared by reference across slots — assign it to a variable
    and pass the same one to several slots, and editing it changes all of them.
    """

    # --- rarity (restricts; the *weights* that bias the roll live on the Slot) ---
    rarity: Optional[str] = None            # exactly this rarity
    rarity_at_least: Optional[str] = None
    rarity_at_most: Optional[str] = None

    # --- class ---
    archetypes_any: List[str] = field(default_factory=list)   # has at least one
    archetypes_all: List[str] = field(default_factory=list)   # has all of them
    archetypes_none: List[str] = field(default_factory=list)  # has none of them
    hero_pool: bool = False      # only cards THIS hero could be offered (shop rules)
    neutral_only: bool = False   # only classless / Colorless-only cards
    # Card is ONE OF these shapes, e.g. [CROSS_CLASS, UNIVERSAL, SIGNED].
    # Empty = no restriction. neutral_only is the shorthand for [UNIVERSAL].
    sharing_any: List[str] = field(default_factory=list)

    # --- hero signing ---
    hero: Optional[str] = None   # signed to this specific hero id
    signed_to_me: bool = False   # signed to the opening player's hero
    unsigned_only: bool = False  # not signed to anybody

    # --- tribe / tags ---
    tribes_any: List[str] = field(default_factory=list)
    tribes_all: List[str] = field(default_factory=list)
    tribes_none: List[str] = field(default_factory=list)
    tags_any: List[str] = field(default_factory=list)
    tags_all: List[str] = field(default_factory=list)
    tags_none: List[str] = field(default_factory=list)

    # --- named cards ---
    card_ids: List[str] = field(default_factory=list)          # only these
    exclude_card_ids: List[str] = field(default_factory=list)  # never these

    # --- energy ---
    energy: Optional[int] = None
    energy_min: Optional[int] = None
    energy_max: Optional[int] = None
    energy_at_most_my_max: bool = False   # playable right now

    # --- shape ---
    kind: str = ANY_KIND          # ANY_KIND / GUY / SPELL
    has_ability: Optional[str] = None     # ability id, e.g. "lifesteal"
    attack_min: Optional[int] = None
    health_min: Optional[int] = None
    total_stat_min: Optional[int] = None

    # --- what the player already owns ---
    allow_in_deck: bool = True    # False = never roll a card already in my deck
    only_in_deck: bool = False    # True  = ONLY roll cards already in my deck

    # Tokens (Clutter, the test cards) are excluded from everything by default.
    # The Test Pack is the one thing that wants them.
    allow_tokens: bool = False

    # --- price ---
    gold_min: Optional[int] = None
    gold_max: Optional[int] = None

    def copy(self, **overrides) -> "Filter":
        out = _copy.deepcopy(self)
        for key, value in overrides.items():
            _require_field(out, key, "Filter")
            setattr(out, key, value)
        return out


# Every Filter field name, so Slot() can accept them inline.
_FILTER_FIELDS = tuple(Filter.__dataclass_fields__.keys())


# ---------------------------------------------------------------------------
# Slot — one position in a pack
# ---------------------------------------------------------------------------

@dataclass
class Transmute:
    """A chance for something to turn into something else when the pack opens.

    `chance` is a probability 0..1. Keep these small — transmute chance is
    deliberately NOT included in a pack's price.
    """
    chance: float
    into: Union[str, "Slot"]   # a pack id (pack-level) or a Slot (slot-level)


@dataclass
class Slot:
    """One card position in a pack.

    Filter fields can be passed inline for brevity:

        Slot(rarity=LEGENDARY, tribes_any=["dragon"], keep=AUTO)

    which is the same as:

        Slot(filter=Filter(rarity=LEGENDARY, tribes_any=["dragon"]), keep=AUTO)

    Multiply a slot to repeat it:  Slot(...) * 3
    """

    filter: Filter = field(default_factory=Filter)

    # Rarity bias among the cards that pass the filter. None = no bias, pick
    # uniformly from everything that qualifies. Weights are relative to each
    # other, so {COMMON: 650, RARE: 300} is a perfectly good per-mille scale.
    weights: Optional[Dict[str, int]] = None

    keep: Keep = ANY
    mult: float = 1.0            # price lever for this slot alone
    rerollable: bool = False     # can a reroll effect re-roll this slot?
    link: Optional[str] = None   # slots sharing a link name roll ONCE together
    allow_duplicate: bool = False  # may repeat a card another slot already rolled
    transmute: List[Transmute] = field(default_factory=list)

    # --- non-card payloads. Set at most one; leave all None for a card slot. ---
    gold: Optional[int] = None
    augment: Optional[str] = None     # augment id, or "" for a random one
    max_energy: Optional[int] = None
    pack: Optional[str] = None        # a nested pack id

    def __init__(self, filter: Optional[Filter] = None, **kwargs):
        inline = {k: kwargs.pop(k) for k in list(kwargs) if k in _FILTER_FIELDS}
        if filter is not None and inline:
            raise ValueError(
                "Slot(): pass filter=... OR inline filter fields, not both "
                f"(got filter= plus {sorted(inline)})")
        self.filter = filter if filter is not None else Filter(**inline)
        self.weights = kwargs.pop("weights", None)
        self.keep = kwargs.pop("keep", ANY)
        self.mult = kwargs.pop("mult", 1.0)
        self.rerollable = kwargs.pop("rerollable", False)
        self.link = kwargs.pop("link", None)
        self.allow_duplicate = kwargs.pop("allow_duplicate", False)
        self.transmute = list(kwargs.pop("transmute", []))
        self.gold = kwargs.pop("gold", None)
        self.augment = kwargs.pop("augment", None)
        self.max_energy = kwargs.pop("max_energy", None)
        self.pack = kwargs.pop("pack", None)
        if kwargs:
            raise ValueError(f"Slot(): unknown argument(s) {sorted(kwargs)}")

    def __mul__(self, n: int) -> List["Slot"]:
        """Slot(...) * 3 -> three independent copies."""
        if not isinstance(n, int) or n < 0:
            raise ValueError("Slot * n needs a non-negative integer")
        return [_copy.deepcopy(self) for _ in range(n)]

    __rmul__ = __mul__

    def copy(self, **overrides) -> "Slot":
        out = _copy.deepcopy(self)
        out._apply(overrides)
        return out

    def _apply(self, overrides: dict) -> None:
        """Set fields on this slot; filter fields are routed to the filter."""
        for key, value in overrides.items():
            if key in _FILTER_FIELDS:
                setattr(self.filter, key, value)
            else:
                _require_field(self, key, "Slot")
                setattr(self, key, value)

    @property
    def payload(self) -> str:
        """Which C# SlotPayload this is."""
        set_payloads = [name for name, value in (
            ("Gold", self.gold), ("Augment", self.augment),
            ("MaxEnergy", self.max_energy), ("Pack", self.pack))
            if value is not None]
        if len(set_payloads) > 1:
            raise ValueError(f"Slot: set at most one payload, got {set_payloads}")
        return set_payloads[0] if set_payloads else "Card"


# ---------------------------------------------------------------------------
# Pack
# ---------------------------------------------------------------------------

ALL_PACKS: List["Pack"] = []  # every pack, in definition order
BY_ID: Dict[str, "Pack"] = {}


@dataclass
class Pack:
    """One pack. Creating it registers it — there is no separate list to update.

    A pack you don't want sold directly (a transmute target, a grant-only pack,
    or a template you derive from) just sets shop_weight=0.
    """

    id: str
    name: str
    description: str = ""
    tier: str = STANDARD

    # A design note, written out as a comment above the pack. It lives on the
    # pack rather than as a loose comment so the GUI can rewrite catalog.py
    # without throwing your reasoning away.
    note: str = ""

    # Art and animations are plain names resolved at runtime. Art lives at
    # Resources/UI/Packs/pack_<art>.png; a missing file falls back to a
    # generated default so a new pack never shows a blank tile.
    art: Optional[str] = None          # defaults to the pack id
    idle_anim: Optional[str] = None
    hover_anim: Optional[str] = None
    open_anim: Optional[str] = None
    transmute_anim: Optional[str] = None

    slots: List[Slot] = field(default_factory=list)

    # Price = sum(slot EV * realization(keep) * slot.mult) * markup, to nearest 25.
    # markup 1.0 means "costs exactly what it is worth".
    markup: float = 1.0
    price: Optional[int] = None        # hard override; None = computed

    # Availability.
    tags: List[str] = field(default_factory=list)   # free-form, for PackFilter

    shop_weight: int = 100             # 0 = never rolled into a shop slot

    # How much stock this pack brings when it lands in a SHOP SLOT. 1 is the
    # rule: one slot, one purchase. A pack meant to be bought in bulk just says
    # stock=3. None = never runs out.
    #
    # Stock is counted per slot, so the same pack rolled into two slots gives
    # two independent supplies. Spells, augments, guys and player tags raise a
    # player's PackStockBonus at runtime without touching this number.
    stock: Optional[int] = 1

    once_per_match: bool = False       # never offered twice in one match
    requires_tags_all: List[str] = field(default_factory=list)
    requires_tags_any: List[str] = field(default_factory=list)
    test_only: bool = False            # local TestMode matches only

    transmute: List[Transmute] = field(default_factory=list)

    # Every card shares ONE tribe, picked at random when the pack is bought. The
    # tribes are read off the cards, so a new tribe needs no change here.
    one_tribe: bool = False

    roll_left_to_right: bool = True
    allow_duplicates: bool = False     # may the same card fill two slots?
    shuffle_order: bool = False        # shuffle the dealt order so it tells nothing

    # Set by derive(). The generator calls resolved() at build time, which
    # re-reads the parent and replays this pack's own differences on top.
    _parent: Optional["Pack"] = field(default=None, init=False, repr=False, compare=False)
    _overrides: dict = field(default_factory=dict, init=False, repr=False, compare=False)
    _slot_mods: List[tuple] = field(default_factory=list, init=False, repr=False, compare=False)

    def __post_init__(self):
        self.slots = _flatten(self.slots)
        if self.id in BY_ID:
            raise ValueError(f"duplicate pack id '{self.id}'")
        ALL_PACKS.append(self)
        BY_ID[self.id] = self

    # --- copy / derive -----------------------------------------------------

    def copy(self, id: str, name: Optional[str] = None, **overrides) -> "Pack":
        """SNAPSHOT. A deep clone taken right now. Later edits to the parent do
        NOT reach this pack."""
        return self._spawn(id, name, overrides, parent=None)

    def derive(self, id: str, name: Optional[str] = None, **overrides) -> "Pack":
        """LIVE INHERITANCE. Keeps a link to the parent and re-reads it when the
        catalog is generated, so editing the parent updates this pack too."""
        return self._spawn(id, name, overrides, parent=self)

    def _spawn(self, id, name, overrides, parent) -> "Pack":
        if id in BY_ID:
            raise ValueError(f"duplicate pack id '{id}'")
        child = _copy.deepcopy(self)
        child._parent = parent
        child._overrides = {}
        child._slot_mods = []
        child.id = id
        if name is not None:
            child.name = name
            child._overrides["name"] = name
        # Art never inherits silently — a child with its own identity should not
        # quietly wear its parent's picture.
        child.art = overrides.pop("art", id)
        child._overrides["art"] = child.art
        for key, value in overrides.items():
            _require_field(child, key, "Pack")
            if key == "slots":
                value = _flatten(value)
            setattr(child, key, value)
            child._overrides[key] = value
        ALL_PACKS.append(child)
        BY_ID[id] = child
        return child

    # --- bulk slot editing, chainable after copy() / derive() --------------
    #
    # On a snapshot (copy, or an original pack) these edit the slots directly.
    # On a derived pack they are ALSO recorded, so resolved() can re-read the
    # parent's slots and replay them — that is what makes inheritance live.

    def every_slot(self, **overrides) -> "Pack":
        """Apply the same change to every slot. Filter fields are routed to the
        slot's filter, so every_slot(tribes_any=["dragon"]) works."""
        return self._mod(("every", overrides))

    def slot_at(self, index: int, **overrides) -> "Pack":
        return self._mod(("at", index, overrides))

    def replace_slot(self, index: int, slot: Slot) -> "Pack":
        return self._mod(("replace", index, slot))

    def add_slots(self, *slots) -> "Pack":
        return self._mod(("add", _flatten(slots)))

    def _mod(self, mod: tuple) -> "Pack":
        _apply_slot_mod(self.slots, mod)
        if self._parent is not None:
            self._slot_mods.append(mod)
        return self

    # --- resolution --------------------------------------------------------

    def resolved(self) -> "Pack":
        """This pack with live inheritance applied. A derived pack re-reads its
        parent's (itself resolved) slots and fields, then replays its own
        overrides and slot edits on top. A snapshot returns itself."""
        if self._parent is None:
            return self
        parent = self._parent.resolved()
        out = _copy.deepcopy(parent)
        out._parent = None          # resolved packs are flat
        out._overrides = {}
        out._slot_mods = []
        out.id = self.id
        for key, value in self._overrides.items():
            setattr(out, key, _copy.deepcopy(value))
        for mod in self._slot_mods:
            _apply_slot_mod(out.slots, mod)
        return out


# ---------------------------------------------------------------------------
# helpers
# ---------------------------------------------------------------------------

import contextlib


@contextlib.contextmanager
def scratch_registry():
    """Define throwaway packs without touching the real catalog. For tests and
    for the GUI's preview, which both need to build a pack and discard it.

    SHOP is saved too: re-running a catalog calls set_shop(), which would
    otherwise leave the scratch lineup behind as the real one."""
    saved_all, saved_by_id, saved_shop = list(ALL_PACKS), dict(BY_ID), list(SHOP)
    ALL_PACKS.clear()
    BY_ID.clear()
    SHOP.clear()
    try:
        yield
    finally:
        ALL_PACKS.clear()
        ALL_PACKS.extend(saved_all)
        BY_ID.clear()
        BY_ID.update(saved_by_id)
        SHOP.clear()
        SHOP.extend(saved_shop)


def _flatten(items) -> List[Slot]:
    """slots=[a, b*3, c] -> [a, b, b, b, c]"""
    out: List[Slot] = []
    for item in items or []:
        if isinstance(item, Slot):
            out.append(item)
        elif isinstance(item, (list, tuple)):
            out.extend(_flatten(item))
        else:
            raise ValueError(f"slots must hold Slot objects, got {type(item).__name__}")
    return out


def _apply_slot_mod(slots: List[Slot], mod: tuple) -> None:
    """Replay one recorded slot edit against a slot list, in place."""
    kind = mod[0]
    if kind == "every":
        for slot in slots:
            slot._apply(mod[1])
    elif kind == "at":
        slots[mod[1]]._apply(mod[2])
    elif kind == "replace":
        slots[mod[1]] = _copy.deepcopy(mod[2])
    elif kind == "add":
        slots.extend(_copy.deepcopy(mod[1]))
    else:
        raise ValueError(f"unknown slot mod '{kind}'")


def _require_field(obj, key: str, what: str) -> None:
    if key not in obj.__dataclass_fields__:
        raise ValueError(
            f"{what}: unknown field '{key}'. "
            f"Valid: {', '.join(sorted(k for k in obj.__dataclass_fields__ if not k.startswith('_')))}")


def weights(**kwargs) -> Dict[str, int]:
    """Readable rarity weights: weights(common=650, rare=300, epic=40)."""
    out = {}
    for key, value in kwargs.items():
        name = key.capitalize()
        if name not in RARITIES:
            raise ValueError(f"weights(): '{key}' is not a rarity {RARITIES}")
        out[name] = value
    return out
