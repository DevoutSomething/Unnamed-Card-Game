"""
THE PACKS. This is the file you edit to add or change a pack.

After editing, run:   python tools/gen_packs.py
Unity then recompiles on its own. No Import All, no baking.

See docs/MAKING_PACKS.md for a guided tour, and model.py for every field a
pack or slot can set. Pack Studio (python tools/pack_editor.py) edits this file
and rewrites it in a canonical style, so keep per-pack reasoning in `note=`
rather than in loose comments, which a GUI save will not preserve.

Name pack variables with a _PACK suffix: RARE, EPIC and LEGENDARY are rarity
names from model.py, and a pack called RARE would shadow one.
"""

from .model import *  # noqa: F401,F403  (the authoring vocabulary)


FREE_PACK = Pack(
    id='free',
    name='Free Pack',
    description='4 cards, mostly Common. Free once per shop.',
    tier=BASIC,
    art='free',
    price=0,
    shop_weight=0,
    slots=Slot(
            hero_pool=True,
            weights=weights(common=650, rare=300, epic=40, mythic=8, legendary=2),
        ) * 4,
)

CHEAP_PACK = Pack(
    id='cheap',
    name='Cheap Pack',
    description='4 cards, a little better than the Free Pack, for pocket change.',
    tier=BASIC,
    price=50,
    slots=Slot(
            hero_pool=True,
            weights=weights(common=500, rare=400, epic=75, mythic=18, legendary=7),
        ) * 4,
)

RARE_PACK = Pack(
    id='rare',
    name='Rare Pack',
    description='4 cards, mostly Rare or better.',
    art='rare',
    slots=Slot(hero_pool=True, weights=weights(rare=75, epic=10, mythic=10, legendary=5)) * 4,
)

ALL_RARE_PACK = Pack(
    id='all_rare',
    name='All-Rare Pack',
    description='4 Rares. Never a Common, never anything above Rare.',
    slots=Slot(rarity=RARE, hero_pool=True) * 4,
)

SPELL_PACK = Pack(
    id='spell',
    name='Spell Pack',
    description='4 spells and nothing else.',
    slots=Slot(hero_pool=True, kind=SPELL, weights=weights(common=45, rare=45, mythic=10)) * 4,
)

TRIBAL_PACK = Pack(
    id='tribal',
    name='Tribal Pack',
    description='3 cards from one tribe, picked at random when you buy it.',
    one_tribe=True,
    tags=['tribe'],
    slots=Slot(hero_pool=True) * 3,
)

BIG_PACK = Pack(
    id='big',
    name='Big Cards Pack',
    description='3 cards that cost 5 energy or more.',
    tier=PREMIUM,
    allow_duplicates=True,
    slots=Slot(
            hero_pool=True,
            energy_min=5,
            weights=weights(rare=60, epic=25, mythic=10, legendary=5),
        ) * 3,
)

LEGENDARY_PACK = Pack(
    id='legendary',
    name='Legendary Pack',
    description='4 cards, Rare or better - Mythics and Legendaries live here.',
    tier=PREMIUM,
    art='legendary',
    slots=Slot(hero_pool=True, weights=weights(rare=25, epic=50, mythic=18, legendary=7)) * 4,
)

TEST_PACK = Pack(
    id='test',
    name='Test Pack',
    description='Local test matches only. One Rare, Epic, Mythic and Legendary.',
    tier=FEATURE,
    art='test',
    price=0,
    stock=None,
    shop_weight=0,
    test_only=True,
    shuffle_order=True,
    slots=[
        Slot(rarity=RARE, tags_all=['test'], allow_tokens=True),
        Slot(rarity=EPIC, tags_all=['test'], allow_tokens=True),
        Slot(rarity=MYTHIC, tags_all=['test'], allow_tokens=True),
        Slot(rarity=LEGENDARY, tags_all=['test'], allow_tokens=True),
    ],
)

# ---------------------------------------------------------------------------
# THE SHOP - the lineup, slot by slot, left to right. A slot either names one
# pack or describes a pool to roll from; stock is counted per SLOT, so the same
# pack in two slots is two purchases.
# ---------------------------------------------------------------------------

set_shop(
    ShopSlot(pack='free', free=True, locked=True, rerollable=False),
    ShopSlot() * 4,
)
