"""
THE PACKS. This is the file you edit to add or change a pack.

After editing, run:   python tools/gen_packs.py
Unity then recompiles on its own. No Import All, no baking.

See docs/MAKING_PACKS.md for a guided tour, and model.py for every field a
pack or slot can set.
"""

from .model import *  # noqa: F401,F403  (the authoring vocabulary)

# ---------------------------------------------------------------------------
# Reusable slots. Name a slot once here and spend it across many packs; change
# it in one place and every pack using it follows.
# ---------------------------------------------------------------------------

# A card from the cards your hero could be offered anyway — the normal case.
IN_CLASS = Slot(hero_pool=True)

# ---------------------------------------------------------------------------
# The packs
#
# Name pack variables with a _PACK suffix. RARE, EPIC, LEGENDARY and friends
# are rarity names from model.py, and a pack called RARE would quietly shadow
# one -- the generator catches it, but the error is confusing.
# ---------------------------------------------------------------------------

FREE_PACK = Pack(
    id="free",
    name="Free Pack",
    description="4 cards, mostly Common. Free once per shop.",
    tier=BASIC,
    art="free",
    price=0,   # a giveaway on purpose, whatever the model says it is worth
    # Per-mille, so the top end can be genuinely rare: 65% / 30% / 4% / 0.8% /
    # 0.2%. A Legendary here is a once-in-a-match thrill, not a plan.
    slots=IN_CLASS.copy(weights=weights(common=650, rare=300, epic=40,
                                        mythic=8, legendary=2)) * 4,
)

RARE_PACK = Pack(
    id="rare",
    name="Rare Pack",
    description="4 cards, mostly Rare or better.",
    tier=STANDARD,
    art="rare",
    # No price: the model prices it from the cards each slot can actually roll,
    # per hero. Undercosted cards make their packs cheaper, which is the point.
    # Unlimited for now only because that is today's behaviour; the v2 shop
    # makes stock=1 the rule for every pack. Drop this line then.
    stock=None,
    slots=IN_CLASS.copy(weights=weights(common=10, rare=75, epic=10,
                                        legendary=5)) * 4,
)

LEGENDARY_PACK = Pack(
    id="legendary",
    name="Legendary Pack",
    description="4 cards, Rare or better - Mythics and Legendaries live here.",
    tier=PREMIUM,
    art="legendary",
    # Model-priced, per hero. Currently cheaper than the Rare Pack for heroes with
    # no in-class Mythic/Legendary, because Mythics average less than Commons --
    # that is a card-costing problem the price is correctly reporting.
    # Unlimited for now only because that is today's behaviour; the v2 shop
    # makes stock=1 the rule for every pack. Drop this line then.
    stock=None,
    slots=IN_CLASS.copy(weights=weights(rare=25, epic=50, mythic=18,
                                        legendary=7)) * 4,
)

# Local test matches only: free, unlimited, and always exactly one Rare, Epic,
# Mythic and Legendary from the placeholder "test" cards (which are tokens, so
# the filter has to say so) — for trying the pack animations without grinding
# for a lucky pull. Dealt in a shuffled order so the hover tells still matter.
TEST_PACK = Pack(
    id="test",
    name="Test Pack",
    description="Local test matches only. One Rare, Epic, Mythic and Legendary.",
    tier=FEATURE,
    art="test",
    price=0,
    stock=None,   # unlimited: it exists to be spammed while testing
    test_only=True,
    shuffle_order=True,
    slots=[
        Slot(rarity=RARE, tags_all=["test"], allow_tokens=True),
        Slot(rarity=EPIC, tags_all=["test"], allow_tokens=True),
        Slot(rarity=MYTHIC, tags_all=["test"], allow_tokens=True),
        Slot(rarity=LEGENDARY, tags_all=["test"], allow_tokens=True),
    ],
)
