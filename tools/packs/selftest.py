"""
Self-test for the pack authoring layer.   python tools/packs/selftest.py

Checks the parts of the model that are easy to get subtly wrong — copy vs
derive, slot repetition, what the validator catches, and that generation is
deterministic — plus that the four ported packs still carry exactly the numbers
the pre-v2 catalog had.
"""

from __future__ import annotations

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent.parent
sys.path.insert(0, str(ROOT / "tools"))

import gen_packs  # noqa: E402
from packs import catalog, model  # noqa: E402

FAILURES: list[str] = []


def check(name: str, condition: bool, detail: str = "") -> None:
    if condition:
        print(f"  ok   {name}")
    else:
        print(f"  FAIL {name}" + (f" - {detail}" if detail else ""))
        FAILURES.append(name)


# ---------------------------------------------------------------------------
# copy vs derive
# ---------------------------------------------------------------------------

def test_copy_is_a_snapshot() -> None:
    with model.scratch_registry():
        parent = model.Pack(id="p", name="P",
                            slots=[model.Slot(rarity=model.COMMON)])
        child = parent.copy("c", "C")
        parent.slots[0].filter.rarity = model.LEGENDARY     # edit AFTER copying

        resolved = child.resolved()
        check("copy() ignores later parent edits",
              resolved.slots[0].filter.rarity == model.COMMON,
              f"got {resolved.slots[0].filter.rarity}")


def test_derive_is_live() -> None:
    with model.scratch_registry():
        parent = model.Pack(id="p", name="P",
                            slots=[model.Slot(rarity=model.COMMON)])
        child = parent.derive("c", "C")
        parent.slots[0].filter.rarity = model.LEGENDARY     # edit AFTER deriving

        resolved = child.resolved()
        check("derive() picks up later parent edits",
              resolved.slots[0].filter.rarity == model.LEGENDARY,
              f"got {resolved.slots[0].filter.rarity}")


def test_derive_replays_its_own_slot_edits() -> None:
    with model.scratch_registry():
        parent = model.Pack(id="p", name="P", slots=model.Slot(hero_pool=True) * 2)
        child = parent.derive("c", "C").every_slot(tribes_any=["dragon"])
        parent.add_slots(model.Slot(hero_pool=True))        # parent grows to 3

        resolved = child.resolved()
        check("derive() inherits new parent slots", len(resolved.slots) == 3,
              f"got {len(resolved.slots)}")
        check("derive() re-applies its own every_slot to all of them",
              all(s.filter.tribes_any == ["dragon"] for s in resolved.slots))


def test_derive_does_not_inherit_art() -> None:
    with model.scratch_registry():
        parent = model.Pack(id="p", name="P", art="parent_art",
                            slots=[model.Slot()])
        check("a derived pack gets its own art, not the parent's",
              parent.derive("c", "C").resolved().art == "c")


def test_slot_multiplication_is_independent() -> None:
    with model.scratch_registry():
        pack = model.Pack(id="p", name="P", slots=model.Slot(hero_pool=True) * 3)
        pack.slots[0].filter.hero_pool = False
        check("Slot * n makes independent copies",
              [s.filter.hero_pool for s in pack.slots] == [False, True, True])


def test_slots_flatten() -> None:
    with model.scratch_registry():
        pack = model.Pack(id="p", name="P",
                          slots=[model.Slot(), model.Slot() * 3, model.Slot()])
        check("nested slot lists flatten", len(pack.slots) == 5,
              f"got {len(pack.slots)}")


def test_duplicate_id_is_refused() -> None:
    with model.scratch_registry():
        model.Pack(id="p", name="P", slots=[model.Slot()])
        try:
            model.Pack(id="p", name="Other", slots=[model.Slot()])
        except ValueError:
            check("a duplicate pack id is refused", True)
        else:
            check("a duplicate pack id is refused", False, "no error raised")


def test_unknown_field_is_refused() -> None:
    try:
        model.Slot(rarety=model.RARE)          # deliberate typo
    except ValueError as exc:
        check("a misspelled slot field is refused", "unknown argument" in str(exc))
    else:
        check("a misspelled slot field is refused", False, "no error raised")



# ---------------------------------------------------------------------------
# Amount, PackFilter, ShopSlot
# ---------------------------------------------------------------------------

def test_amount_vocabulary() -> None:
    check("ALL is an Amount, not the pack registry",
          isinstance(model.ALL, model.Amount) and model.ALL.mode == "All")
    check("RANDOM(2) reads right", model.RANDOM(2).describe() == "2 at random")
    check("RANDOM_BETWEEN(1,3) reads right",
          model.RANDOM_BETWEEN(1, 3).describe() == "1-3 at random")
    check("EXACTLY_N(2) is ordered", model.EXACTLY_N(2).mode == "Exactly")
    check("ONE is one", model.ONE.low == 1)


def test_shop_slots_hold_pools() -> None:
    fixed = model.ShopSlot(pack="free", locked=True)
    check("a shop slot can name a fixed pack", fixed.pack == "free" and fixed.locked)

    pooled = model.ShopSlot(tier_at_least=model.PREMIUM, tags_any=["tribe"])
    check("a shop slot can hold a filtered pool of packs",
          pooled.pack is None
          and pooled.pool.tier_at_least == model.PREMIUM
          and pooled.pool.tags_any == ["tribe"])

    check("shop slots repeat with *", len(model.ShopSlot() * 3) == 3)

    try:
        model.ShopSlot(pool=model.PackFilter(), tier_at_least=model.PREMIUM)
    except ValueError:
        check("mixing pool= with inline pool fields is refused", True)
    else:
        check("mixing pool= with inline pool fields is refused", False, "no error")

    try:
        model.ShopSlot(tyre=model.PREMIUM)
    except ValueError:
        check("a misspelled shop-slot field is refused", True)
    else:
        check("a misspelled shop-slot field is refused", False, "no error")


def test_set_shop_flattens() -> None:
    lineup = model.set_shop(
        model.ShopSlot(pack="free", free=True, locked=True),
        model.ShopSlot(tier_at_most=model.STANDARD) * 3,
        model.ShopSlot(tier_at_least=model.FEATURE),
    )
    check("set_shop flattens repeated slots", len(lineup) == 5, f"got {len(lineup)}")
    check("the first slot is the free one", lineup[0].free and lineup[0].pack == "free")
    model.set_shop()   # leave the real lineup empty; nothing consumes it yet


def test_packs_can_carry_tags() -> None:
    with model.scratch_registry():
        pack = model.Pack(id="p", name="P", tags=["tribe", "comeback"],
                          slots=[model.Slot()])
        check("a pack can carry tags for PackFilter", pack.tags == ["tribe", "comeback"])


# ---------------------------------------------------------------------------
# validation
# ---------------------------------------------------------------------------

def test_validator_catches() -> None:
    cases = {
        "unknown transmute target": lambda: model.Pack(
            id="x", name="X", slots=[model.Slot()],
            transmute=[model.Transmute(0.05, "nope")]),
        "impossible chance": lambda: model.Pack(
            id="x", name="X", slots=[model.Slot()],
            transmute=[model.Transmute(5.0, "x")]),
        "no slots": lambda: model.Pack(id="x", name="X"),
        "all weights zero": lambda: model.Pack(
            id="x", name="X",
            slots=[model.Slot(weights={model.COMMON: 0})]),
        "keep count of zero": lambda: model.Pack(
            id="x", name="X", slots=[model.Slot(keep=model.PICK_1_OF(0))]),
        "two payloads on one slot": lambda: model.Pack(
            id="x", name="X", slots=[model.Slot(gold=10, max_energy=1)]),
        "contradictory deck filter": lambda: model.Pack(
            id="x", name="X",
            slots=[model.Slot(only_in_deck=True, allow_in_deck=False)]),
        "unknown tier": lambda: model.Pack(
            id="x", name="X", tier="Shiny", slots=[model.Slot()]),
    }
    for name, build in cases.items():
        with model.scratch_registry():
            build()
            problems = gen_packs.validate([p.resolved() for p in model.ALL_PACKS])
            check(f"validator catches {name}", bool(problems), "no problem reported")


def test_valid_catalog_has_no_problems() -> None:
    packs = [p.resolved() for p in model.ALL_PACKS]
    problems = gen_packs.validate(packs)
    check("the real catalog validates clean", not problems, "; ".join(problems))


# ---------------------------------------------------------------------------
# generation
# ---------------------------------------------------------------------------

def test_generation_is_deterministic() -> None:
    packs = [p.resolved() for p in model.ALL_PACKS]
    check("generating twice gives identical C#",
          gen_packs.generate(packs) == gen_packs.generate(packs))


def test_generated_file_is_current() -> None:
    packs = [p.resolved() for p in model.ALL_PACKS]
    on_disk = gen_packs.OUT_PATH.read_text(encoding="utf-8")
    check("PackCatalog.Generated.cs matches catalog.py",
          on_disk == gen_packs.generate(packs),
          "run: python tools/gen_packs.py")


# ---------------------------------------------------------------------------
# parity with the pre-v2 catalog
# ---------------------------------------------------------------------------

def test_ported_packs_match_the_old_numbers() -> None:
    """The four packs that existed before v2. Weights and slot counts are still
    the old ones; the PRICES are deliberately gone - rare and legendary are now
    model-priced per hero, so price=None is the thing to assert."""
    expected = {
        "free": dict(price=0, stock=1, slots=4,
                     weights={"Common": 650, "Rare": 300, "Epic": 40,
                              "Mythic": 8, "Legendary": 2}),
        "rare": dict(price=None, stock=None, slots=4,
                     weights={"Common": 10, "Rare": 75, "Epic": 10, "Legendary": 5}),
        "legendary": dict(price=None, stock=None, slots=4,
                          weights={"Rare": 25, "Epic": 50, "Mythic": 18, "Legendary": 7}),
    }
    for pack_id, want in expected.items():
        pack = model.BY_ID[pack_id].resolved()
        check(f"{pack_id}: price {want['price']}", pack.price == want["price"],
              f"got {pack.price}")
        check(f"{pack_id}: stock {want['stock']}",
              pack.stock == want["stock"], f"got {pack.stock}")
        check(f"{pack_id}: {want['slots']} slots", len(pack.slots) == want["slots"],
              f"got {len(pack.slots)}")
        check(f"{pack_id}: weights unchanged",
              all(s.weights == want["weights"] for s in pack.slots),
              f"got {pack.slots[0].weights}")
        check(f"{pack_id}: rolls from the hero's own pool",
              all(s.filter.hero_pool for s in pack.slots))

    test_pack = model.BY_ID["test"].resolved()
    check("test: local matches only", test_pack.test_only)
    check("test: free", test_pack.price == 0)
    check("test: unlimited buys", test_pack.stock is None)
    check("test: dealt in a shuffled order", test_pack.shuffle_order)
    check("test: one each of Rare/Epic/Mythic/Legendary",
          [s.filter.rarity for s in test_pack.slots] ==
          [model.RARE, model.EPIC, model.MYTHIC, model.LEGENDARY])
    check("test: rolls the token-tagged test cards",
          all(s.filter.tags_all == ["test"] and s.filter.allow_tokens
              for s in test_pack.slots))


# ---------------------------------------------------------------------------

def main() -> int:
    print(f"pack selftest - {len(model.ALL_PACKS)} pack(s) in {catalog.__name__}\n")
    for name, fn in sorted(globals().items()):
        if name.startswith("test_") and callable(fn):
            print(name[5:].replace("_", " ") + ":")
            fn()
    print()
    if FAILURES:
        print(f"{len(FAILURES)} FAILED: {', '.join(FAILURES)}")
        return 1
    print("all good")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
