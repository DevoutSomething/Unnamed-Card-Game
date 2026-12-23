"""
Self-test for the pack authoring layer.   python tools/packs/selftest.py

Checks the parts of the model that are easy to get subtly wrong — copy vs
derive, slot repetition, what the validator catches, and that generation is
deterministic — plus that the four ported packs still carry exactly the numbers
the pre-v2 catalog had, and that the shop lineup survives a GUI save.
"""

from __future__ import annotations

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent.parent
sys.path.insert(0, str(ROOT / "tools"))

import gen_packs  # noqa: E402
from packs import catalog, model, writer  # noqa: E402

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
    # In a scratch registry: set_shop replaces the REAL lineup, and the game
    # reads that now.
    with model.scratch_registry():
        lineup = model.set_shop(
            model.ShopSlot(pack="free", free=True, locked=True),
            model.ShopSlot(tier_at_most=model.STANDARD) * 3,
            model.ShopSlot(tier_at_least=model.FEATURE),
        )
        check("set_shop flattens repeated slots", len(lineup) == 5, f"got {len(lineup)}")
        check("the first slot is the free one", lineup[0].free and lineup[0].pack == "free")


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
    shop = list(model.SHOP)
    check("generating twice gives identical C#",
          gen_packs.generate(packs, shop) == gen_packs.generate(packs, shop))


def test_generated_file_is_current() -> None:
    packs = [p.resolved() for p in model.ALL_PACKS]
    on_disk = gen_packs.OUT_PATH.read_text(encoding="utf-8")
    check("PackCatalog.Generated.cs matches catalog.py",
          on_disk == gen_packs.generate(packs, list(model.SHOP)),
          "run: python tools/gen_packs.py")


# ---------------------------------------------------------------------------
# the cross-class filter
# ---------------------------------------------------------------------------

def test_a_slot_can_filter_on_how_widely_a_card_is_shared() -> None:
    """sharing_any is the one filter that WIDENS. Every other field ANDs, so
    "cross-class or universal or signed" is unsayable without it - no amount of
    narrowing adds the universal cards back in."""
    with model.scratch_registry():
        pack = model.Pack(id="x", name="X", slots=[model.Slot(
            hero_pool=True,
            sharing_any=[model.CROSS_CLASS, model.UNIVERSAL, model.SIGNED])])
        problems = gen_packs.validate([pack.resolved()])
        check("a union of shapes validates", not problems, "; ".join(problems))

        emitted = gen_packs.emit_filter(pack.resolved().slots[0].filter)
        check("it emits every shape as a C# enum",
              "SharingAny = { CardSharing.CrossClass, CardSharing.Universal, "
              "CardSharing.Signed }" in emitted, emitted)

        text = writer.catalog_source([pack])
        check("it saves as the authoring constants",
              "sharing_any=[CROSS_CLASS, UNIVERSAL, SIGNED]" in text,
              [l for l in text.splitlines() if "sharing_any" in l])
        ok, why = writer.round_trips([pack])
        check("and round-trips", ok, why)

    with model.scratch_registry():
        bad = model.Pack(id="y", name="Y", slots=[model.Slot(sharing_any=["Sideways"])])
        check("a bogus shape is caught", bool(gen_packs.validate([bad.resolved()])))

    with model.scratch_registry():
        clash = model.Pack(id="z", name="Z", slots=[
            model.Slot(neutral_only=True, sharing_any=[model.SIGNED])])
        check("classless-but-signed is caught as unsatisfiable",
              bool(gen_packs.validate([clash.resolved()])))

    with model.scratch_registry():
        fine = model.Pack(id="w", name="W", slots=[
            model.Slot(neutral_only=True, sharing_any=[model.UNIVERSAL])])
        check("...while the redundant-but-consistent pair is allowed",
              not gen_packs.validate([fine.resolved()]))


# ---------------------------------------------------------------------------
# one-tribe packs
# ---------------------------------------------------------------------------

def test_a_pack_can_hold_one_random_tribe() -> None:
    """The tribe is picked in the game when the pack is bought, so all the
    authoring layer has to do is carry the flag to C# and through a GUI save."""
    with model.scratch_registry():
        pack = model.Pack(id="x", name="X", one_tribe=True,
                          slots=model.Slot(hero_pool=True) * 3)
        check("one_tribe reaches the C#",
              "OneTribe = true" in gen_packs.generate([pack.resolved()], []))
        ok, why = writer.round_trips([pack])
        check("and round-trips through a GUI save", ok, why)
        check("a derived pack inherits it", pack.derive("c", "C").resolved().one_tribe)

    with model.scratch_registry():
        plain = model.Pack(id="y", name="Y", slots=[model.Slot()])
        check("an ordinary pack says nothing about it",
              "OneTribe" not in gen_packs.generate([plain.resolved()], []))


# ---------------------------------------------------------------------------
# the shop lineup
# ---------------------------------------------------------------------------

def test_the_authored_shop_is_sane() -> None:
    shop = list(model.SHOP)
    check("set_shop() was called", bool(shop), "the game would have no shop")
    check("the first slot is the guaranteed freebie",
          shop[0].pack == "free" and shop[0].free and shop[0].locked)
    check("the freebie cannot be rerolled away", not shop[0].rerollable)

    named = [s.pack for s in shop if s.pack]
    for pack_id in named:
        check(f"slot naming '{pack_id}' names a real pack", pack_id in model.BY_ID)
    for pack_id in named:
        check(f"'{pack_id}' is pinned, so it has shop_weight 0",
              model.BY_ID[pack_id].shop_weight == 0,
              "a pinned pack that can also roll into a pool slot would double up")

    pool_slots = [s for s in shop if not s.pack]
    check("there are pool slots to roll", bool(pool_slots))
    errors, warnings = gen_packs.validate_shop(shop, [p.resolved() for p in model.ALL_PACKS])
    check("the real shop validates clean", not errors, "; ".join(errors))
    check("and every slot can be filled today", not warnings, "; ".join(warnings))


def test_the_shop_validator_catches_mistakes() -> None:
    packs = [p.resolved() for p in model.ALL_PACKS]
    cases = {
        "an empty shop": [],
        "a slot naming a pack that does not exist": [model.ShopSlot(pack="ghost")],
        "a named slot that also sets a pool": [
            model.ShopSlot(pack="free", tier_at_least=model.PREMIUM)],
        "stock below one": [model.ShopSlot(stock=0)],
        "a tier that is not a tier": [model.ShopSlot(tier_at_least="Shiny")],
        "a pool naming an unknown pack": [model.ShopSlot(pack_ids=["ghost"])],
        "all-zero tier weights": [
            model.ShopSlot(weights_by_tier={model.STANDARD: 0})],
        "negative rerolls": [model.ShopSlot(rerolls=-1)],
        "rerolls on a slot that cannot be rerolled": [
            model.ShopSlot(rerolls=2, locked=True)],
        "an impossible price range": [model.ShopSlot(price_min=500, price_max=100)],
    }
    for name, slots in cases.items():
        errors, _ = gen_packs.validate_shop(slots, packs)
        check(f"validator catches {name}", bool(errors), "no problem reported")

    # A slot nothing can fill is a warning, not an error: it is a reasonable
    # thing to write the day before authoring the pack that fills it.
    errors, warnings = gen_packs.validate_shop(
        [model.ShopSlot(tier_at_least=model.APEX)], packs)
    check("an unfillable slot warns rather than failing", not errors and bool(warnings))


def test_the_shop_survives_a_gui_save() -> None:
    """Pack Studio rewrites catalog.py wholesale. If the writer could not
    reproduce set_shop, a save would quietly leave the game with no shop."""
    ok, why = writer.round_trips(model.ALL_PACKS)
    check("the catalog round-trips, shop and all", ok, why)

    source = writer.catalog_source(model.ALL_PACKS)
    check("the emitted catalog contains the shop", "set_shop(" in source)

    # Captured BEFORE the scratch registry: SHOP is one shared list, so inside
    # it `catalog.SHOP` is the scratch lineup and would compare to itself.
    before = list(model.SHOP)
    namespace = {}
    with model.scratch_registry():
        exec(compile(source, "<catalog>", "exec"),
             {"__name__": "packs.catalog", "__package__": "packs"}, namespace)
        reread = list(model.SHOP)
    same = len(reread) == len(before) and all(
        a.pack == b.pack and a.free == b.free and a.locked == b.locked
        and a.rerollable == b.rerollable and a.stock == b.stock
        and a.rerolls == b.rerolls
        and a.weights_by_tier == b.weights_by_tier and a.pool == b.pool
        for a, b in zip(reread, before))
    check("every slot comes back identical", same,
          f"{len(reread)} slots back from {len(before)}")


# ---------------------------------------------------------------------------
# parity with the pre-v2 catalog
# ---------------------------------------------------------------------------

def test_ported_packs_match_the_old_numbers() -> None:
    """The four packs that existed before v2. Weights and slot counts are still
    the old ones; the PRICES are deliberately gone - rare and legendary are now
    model-priced per hero, so price=None is the thing to assert. Their stock is
    the universal 1: one slot, one purchase, and the shop may roll a pack into
    more than one slot."""
    expected = {
        "free": dict(price=0, stock=1, slots=4,
                     weights={"Common": 650, "Rare": 300, "Epic": 40,
                              "Mythic": 8, "Legendary": 2}),
        "rare": dict(price=None, stock=1, slots=4,
                     weights={"Rare": 75, "Epic": 10, "Mythic": 10, "Legendary": 5}),
        "legendary": dict(price=None, stock=1, slots=4,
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
