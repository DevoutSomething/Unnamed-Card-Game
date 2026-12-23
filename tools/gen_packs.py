#!/usr/bin/env python3
"""
Turn tools/packs/catalog.py into C# the game compiles.

    python tools/gen_packs.py            # write the file
    python tools/gen_packs.py --check    # validate only, write nothing
    python tools/gen_packs.py --print    # dump the C# to stdout

Writes Assets/Scripts/Core/Packs/PackCatalog.Generated.cs. That file is
machine-written and is overwritten every run — never edit it. A pack that needs
hand-written C# goes in PackCatalog.Manual.cs, which this never touches.

Unity picks the change up and recompiles by itself. No Import All, no baking.
"""

from __future__ import annotations

import argparse
import sys
from dataclasses import MISSING
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))

from packs import catalog as _catalog  # noqa: E402,F401  (defining it registers it)
from packs import model  # noqa: E402

OUT_PATH = ROOT / "Assets/Scripts/Core/Packs/PackCatalog.Generated.cs"

# Python field name -> C# property name. Explicit rather than auto-cased so the
# C# side reads the way C# should, and so renaming one side is a visible change.
FILTER_MAP = {
    "rarity": "RarityExact",
    "rarity_at_least": "RarityAtLeast",
    "rarity_at_most": "RarityAtMost",
    "archetypes_any": "ArchetypesAny",
    "archetypes_all": "ArchetypesAll",
    "archetypes_none": "ArchetypesNone",
    "hero_pool": "HeroPool",
    "neutral_only": "NeutralOnly",
    "sharing_any": "SharingAny",
    "hero": "HeroId",
    "signed_to_me": "SignedToMe",
    "unsigned_only": "UnsignedOnly",
    "tribes_any": "TribesAny",
    "tribes_all": "TribesAll",
    "tribes_none": "TribesNone",
    "tags_any": "TagsAny",
    "tags_all": "TagsAll",
    "tags_none": "TagsNone",
    "card_ids": "CardIds",
    "exclude_card_ids": "ExcludeCardIds",
    "energy": "EnergyExact",
    "energy_min": "EnergyMin",
    "energy_max": "EnergyMax",
    "energy_at_most_my_max": "EnergyAtMostMyMax",
    "kind": "Kind",
    "has_ability": "HasAbilityId",
    "attack_min": "AttackMin",
    "health_min": "HealthMin",
    "total_stat_min": "TotalStatMin",
    "allow_in_deck": "AllowInDeck",
    "only_in_deck": "OnlyInDeck",
    "allow_tokens": "AllowTokens",
    "gold_min": "GoldMin",
    "gold_max": "GoldMax",
}

SLOT_MAP = {
    "mult": "Mult",
    "rerollable": "Rerollable",
    "link": "Link",
    "allow_duplicate": "AllowDuplicate",
    "gold": "GoldAmount",
    "augment": "AugmentId",
    "max_energy": "MaxEnergyAmount",
    "pack": "NestedPackId",
}

PACK_MAP = {
    "description": "Description",
    "tier": "Tier",
    "tags": "Tags",
    "art": "ArtId",
    "idle_anim": "IdleAnim",
    "hover_anim": "HoverAnim",
    "open_anim": "OpenAnim",
    "transmute_anim": "TransmuteAnim",
    "markup": "Markup",
    "price": "PriceOverride",
    "shop_weight": "ShopWeight",
    "stock": "Stock",
    "once_per_match": "OncePerMatch",
    "requires_tags_all": "RequiresTagsAll",
    "requires_tags_any": "RequiresTagsAny",
    "test_only": "TestOnly",
    "one_tribe": "OneTribe",
    "roll_left_to_right": "RollLeftToRight",
    "allow_duplicates": "AllowDuplicates",
    "shuffle_order": "ShuffleOrder",
}

# One shop slot. `pool` and `weights_by_tier` are emitted by hand, so they are
# deliberately absent here.
SHOP_SLOT_MAP = {
    "pack": "PackId",
    "stock": "StockOverride",
    "free": "Free",
    "locked": "Locked",
    "rerollable": "Rerollable",
    "rerolls": "Rerolls",
}

PACK_FILTER_MAP = {
    "tier": "TierExact",
    "tier_at_least": "TierAtLeast",
    "tier_at_most": "TierAtMost",
    "tags_any": "TagsAny",
    "tags_all": "TagsAll",
    "tags_none": "TagsNone",
    "pack_ids": "PackIds",
    "exclude_pack_ids": "ExcludePackIds",
    "price_min": "PriceMin",
    "price_max": "PriceMax",
    "affordable": "Affordable",
}

# Fields whose value is a C# enum member rather than a literal.
ENUM_OF = {
    "rarity": "Rarity", "rarity_at_least": "Rarity", "rarity_at_most": "Rarity",
    "kind": "PackCardKind", "tier": "PackTier",
    "tier_at_least": "PackTier", "tier_at_most": "PackTier",
}
LIST_ENUM_OF = {"archetypes_any": "Archetype", "archetypes_all": "Archetype",
                "archetypes_none": "Archetype", "sharing_any": "CardSharing"}


# ---------------------------------------------------------------------------
# validation
# ---------------------------------------------------------------------------

class PackError(Exception):
    pass


def validate(packs) -> list[str]:
    """Every problem found, as human-readable lines. Empty = good."""
    problems: list[str] = []
    ids = {p.id for p in packs}

    def bad(pack, msg):
        problems.append(f"{pack.id}: {msg}")

    for pack in packs:
        if not pack.id or not pack.id.replace("_", "").isalnum():
            bad(pack, "id must be alphanumeric with underscores")
        if not pack.slots:
            bad(pack, "has no slots")
        if pack.markup <= 0:
            bad(pack, f"markup must be positive (got {pack.markup})")
        if pack.stock is not None and pack.stock < 1:
            bad(pack, f"stock must be 1 or more, or None for unlimited (got {pack.stock})")
        if pack.shop_weight < 0:
            bad(pack, f"shop_weight cannot be negative (got {pack.shop_weight})")
        if pack.tier not in model.TIERS:
            bad(pack, f"unknown tier '{pack.tier}' (expected one of {model.TIERS})")

        for tm in pack.transmute:
            if not isinstance(tm.into, str):
                bad(pack, "a pack-level transmute must name a pack id")
            elif tm.into not in ids:
                bad(pack, f"transmutes into unknown pack '{tm.into}'")
            problems += _check_chance(pack.id, tm.chance)

        for index, slot in enumerate(pack.slots):
            where = f"slot {index}"
            try:
                payload = slot.payload
            except ValueError as exc:
                bad(pack, f"{where}: {exc}")
                continue
            if payload == "Pack" and slot.pack not in ids:
                bad(pack, f"{where}: nests unknown pack '{slot.pack}'")
            if slot.keep.mode in ("AtMost", "PickOne", "Exactly") and slot.keep.count <= 0:
                bad(pack, f"{where}: keep mode {slot.keep.mode} needs a count above 0")
            if slot.mult <= 0:
                bad(pack, f"{where}: mult must be positive (got {slot.mult})")
            for rarity, weight in (slot.weights or {}).items():
                if rarity not in model.RARITIES:
                    bad(pack, f"{where}: '{rarity}' is not a rarity")
                if weight < 0:
                    bad(pack, f"{where}: weight for {rarity} is negative")
            if slot.weights is not None and not any((slot.weights or {}).values()):
                bad(pack, f"{where}: every weight is zero")
            for tm in slot.transmute:
                if not isinstance(tm.into, model.Slot):
                    bad(pack, f"{where}: a slot-level transmute must name a Slot")
                problems += _check_chance(f"{pack.id} {where}", tm.chance)
            problems += _check_filter(pack.id, where, slot.filter)

    return problems


def validate_shop(slots, packs) -> tuple[list[str], list[str]]:
    """(errors, warnings) for the authored shop lineup.

    An empty slot is a warning rather than an error: "tier_at_least=APEX" is a
    perfectly reasonable thing to write the day before you author the Apex pack,
    and the game copes (the slot simply isn't dealt). It is still worth saying
    out loud, because the shop quietly showing five tiles instead of six is
    exactly the kind of thing nobody notices for a week.
    """
    errors: list[str] = []
    warnings: list[str] = []

    if not slots:
        errors.append("shop: set_shop(...) was never called, so the shop would "
                      "offer no packs at all")
        return errors, warnings

    by_id = {pack.id: pack for pack in packs}
    ids = set(by_id)

    for index, slot in enumerate(slots):
        broken = len(errors)

        def bad(msg, _i=index):
            errors.append(f"shop slot {_i}: {msg}")

        pool_fields = [name for name in model._PACK_FILTER_FIELDS
                       if getattr(slot.pool, name) != default_of(slot.pool, name)]

        if slot.pack is not None:
            if slot.pack not in ids:
                bad(f"names unknown pack '{slot.pack}'")
            if pool_fields:
                bad(f"names pack '{slot.pack}' and also sets {sorted(pool_fields)} - "
                    "a named slot never rolls, so the pool would be silently ignored")
            if slot.weights_by_tier:
                bad(f"names pack '{slot.pack}' and also sets weights_by_tier - "
                    "a named slot never rolls")

        if slot.stock is not None and slot.stock < 1:
            bad(f"stock must be 1 or more, or None to use what the pack brings "
                f"(got {slot.stock})")

        if slot.rerolls < 0:
            bad(f"rerolls cannot be negative (got {slot.rerolls})")
        if slot.rerolls and (slot.locked or not slot.rerollable):
            bad(f"has rerolls={slot.rerolls} but cannot be rerolled "
                "(locked / rerollable=False), so the charges could never be spent")

        for name in ("tier", "tier_at_least", "tier_at_most"):
            value = getattr(slot.pool, name)
            if value is not None and value not in model.TIERS:
                bad(f"{name}={_short(value)} is not a tier {model.TIERS}")

        for pack_id in list(slot.pool.pack_ids) + list(slot.pool.exclude_pack_ids):
            if pack_id not in ids:
                bad(f"pool names unknown pack '{pack_id}'")

        for tier, weight in (slot.weights_by_tier or {}).items():
            if tier not in model.TIERS:
                bad(f"'{tier}' is not a tier")
            if weight < 0:
                bad(f"weight for {tier} is negative")
        if slot.weights_by_tier is not None and not any(slot.weights_by_tier.values()):
            bad("every tier weight is zero")

        low, high = slot.pool.price_min, slot.pool.price_max
        if low is not None and high is not None and low > high:
            bad(f"price_min {low} is above price_max {high}")

        # Only worth asking "can anything fill this?" once the slot makes
        # sense at all — a slot with a misspelled tier would otherwise crash
        # the check it has already failed.
        if slot.pack is None and len(errors) == broken and not _static_matches(slot, by_id):
            warnings.append(f"shop slot {index}: no pack can fill it today "
                            "(it will simply be left empty)")

    return errors, warnings


def _static_matches(slot, by_id) -> list:
    """Packs a pool slot could roll, judging only what is knowable at build
    time. Price and affordability depend on who is shopping, so they are not
    considered here."""
    out = []
    for pack in by_id.values():
        if pack.shop_weight <= 0:
            continue
        pool = slot.pool
        if pool.tier is not None and pack.tier != pool.tier:
            continue
        rank = model.TIERS.index(pack.tier)
        if pool.tier_at_least is not None and rank < model.TIERS.index(pool.tier_at_least):
            continue
        if pool.tier_at_most is not None and rank > model.TIERS.index(pool.tier_at_most):
            continue
        if pool.pack_ids and pack.id not in pool.pack_ids:
            continue
        if pack.id in pool.exclude_pack_ids:
            continue
        if pool.tags_any and not any(tag in pack.tags for tag in pool.tags_any):
            continue
        if any(tag not in pack.tags for tag in pool.tags_all):
            continue
        if any(tag in pack.tags for tag in pool.tags_none):
            continue
        out.append(pack)
    return out


def _short(value) -> str:
    """A value for an error message. Objects print as their type and id rather
    than a screenful of repr — the usual cause is a variable name collision,
    e.g. a pack called RARE shadowing the rarity RARE."""
    if isinstance(value, str):
        return f"'{value}'"
    name = getattr(value, "id", None)
    return f"<{type(value).__name__} {name!r}>" if name else f"<{type(value).__name__}>"


def _check_chance(where: str, chance) -> list[str]:
    if not isinstance(chance, (int, float)) or not 0 < chance <= 1:
        return [f"{where}: transmute chance must be between 0 and 1 (got {chance})"]
    return []


def _check_filter(pack_id: str, where: str, flt) -> list[str]:
    out = []
    for name in ("rarity", "rarity_at_least", "rarity_at_most"):
        value = getattr(flt, name)
        if value is not None and value not in model.RARITIES:
            out.append(f"{pack_id}: {where}: {name}={_short(value)} is not a rarity "
                       f"{model.RARITIES}")
    for name in ("archetypes_any", "archetypes_all", "archetypes_none"):
        for value in getattr(flt, name):
            if value not in model.ARCHETYPES:
                out.append(f"{pack_id}: {where}: '{value}' is not an archetype")
    if flt.kind not in (model.ANY_KIND, model.GUY, model.SPELL):
        out.append(f"{pack_id}: {where}: kind='{flt.kind}' is not Any/Guy/Spell")
    for value in flt.sharing_any:
        if value not in model.SHARINGS:
            out.append(f"{pack_id}: {where}: sharing_any has {_short(value)}, which is not "
                       f"one of {model.SHARINGS}")
    if flt.sharing_any and flt.neutral_only and model.UNIVERSAL not in flt.sharing_any:
        out.append(f"{pack_id}: {where}: neutral_only only passes {model.UNIVERSAL} cards, "
                   f"which sharing_any={flt.sharing_any} then rejects - nothing can match")
    if flt.only_in_deck and not flt.allow_in_deck:
        out.append(f"{pack_id}: {where}: only_in_deck with allow_in_deck=False "
                   "can never match anything")
    lo, hi = flt.energy_min, flt.energy_max
    if lo is not None and hi is not None and lo > hi:
        out.append(f"{pack_id}: {where}: energy_min {lo} is above energy_max {hi}")
    return out


# ---------------------------------------------------------------------------
# emitting C#
# ---------------------------------------------------------------------------

def cs_string(value: str) -> str:
    escaped = value.replace("\\", "\\\\").replace('"', '\\"')
    return f'"{escaped}"'


def cs_value(value, enum: str | None = None) -> str:
    if enum:
        return f"{enum}.{value}"
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, float):
        return f"{value:g}f"
    if isinstance(value, int):
        return str(value)
    if isinstance(value, str):
        return cs_string(value)
    raise PackError(f"cannot emit {value!r}")


def default_of(obj, name):
    spec = obj.__dataclass_fields__[name]
    if spec.default is not MISSING:
        return spec.default
    if spec.default_factory is not MISSING:  # type: ignore[attr-defined]
        return spec.default_factory()  # type: ignore[attr-defined]
    return MISSING


def emit_assignments(obj, mapping, unlimited_stock: bool = False) -> list[str]:
    """`Name = value,` lines for every field that differs from its default.

    `unlimited_stock` is for Pack.stock, where None means "never runs out".
    A ShopSlot's stock=None means the opposite kind of nothing — "use whatever
    the pack brings" — so it must fall through and emit no line at all."""
    lines = []
    for py_name, cs_name in mapping.items():
        value = getattr(obj, py_name)
        if unlimited_stock and py_name == "stock" and value is None:
            value = -1                      # PackStockEntry.Unlimited
        if value is None or value == default_of(obj, py_name):
            continue
        if py_name in LIST_ENUM_OF:
            enum = LIST_ENUM_OF[py_name]
            items = ", ".join(f"{enum}.{v}" for v in value)
            lines.append(f"{cs_name} = {{ {items} }},")
        elif isinstance(value, list):
            items = ", ".join(cs_string(v) for v in value)
            lines.append(f"{cs_name} = {{ {items} }},")
        else:
            lines.append(f"{cs_name} = {cs_value(value, ENUM_OF.get(py_name))},")
    return lines


def emit_filter(flt) -> str:
    lines = emit_assignments(flt, FILTER_MAP)
    if not lines:
        return ""
    return "new CardFilter { " + " ".join(lines).rstrip(",") + " }"


def emit_slot(slot, indent: str) -> str:
    inner = indent + "    "
    lines = []

    filter_text = emit_filter(slot.filter)
    if filter_text:
        lines.append(f"Filter = {filter_text},")

    if slot.weights:
        pairs = ", ".join(f"{{ Rarity.{r}, {w} }}"
                          for r, w in slot.weights.items() if w)
        lines.append(f"Weights = new Dictionary<Rarity, int> {{ {pairs} }},")

    if slot.keep != model.ANY:
        lines.append(f"Keep = KeepMode.{slot.keep.mode},")
        if slot.keep.count:
            lines.append(f"KeepCount = {slot.keep.count},")

    lines += emit_assignments(slot, SLOT_MAP)

    payload = slot.payload
    if payload != "Card":
        lines.append(f"Payload = SlotPayload.{payload},")

    if slot.transmute:
        parts = []
        for tm in slot.transmute:
            parts.append(f"new SlotTransmute {{ ChanceBp = {round(tm.chance * 10000)}, "
                         f"Into = {emit_slot(tm.into, inner)} }}")
        lines.append("Transmutes = { " + ", ".join(parts) + " },")

    if not lines:
        return "new PackSlot()"
    body = "".join(f"\n{inner}{line}" for line in lines)
    return "new PackSlot {" + body + f"\n{indent}}}"


def emit_pack_filter(flt) -> str:
    lines = emit_assignments(flt, PACK_FILTER_MAP)
    if not lines:
        return ""
    return "new PackFilter { " + " ".join(lines).rstrip(",") + " }"


def emit_shop_slot(slot, indent: str) -> str:
    inner = indent + "    "
    lines = []

    pool_text = emit_pack_filter(slot.pool)
    if pool_text:
        lines.append(f"Pool = {pool_text},")

    if slot.weights_by_tier:
        pairs = ", ".join(f"{{ PackTier.{tier}, {weight} }}"
                          for tier, weight in slot.weights_by_tier.items() if weight)
        lines.append(f"WeightsByTier = new Dictionary<PackTier, int> {{ {pairs} }},")

    lines += emit_assignments(slot, SHOP_SLOT_MAP)

    if not lines:
        return "new ShopSlot()"
    body = "".join(f"\n{inner}{line}" for line in lines)
    return "new ShopSlot {" + body + f"\n{indent}}}"


def emit_pack(pack) -> str:
    lines = [f"Id = {cs_string(pack.id)},",
             f"DisplayName = {cs_string(pack.name)},"]
    lines += emit_assignments(pack, PACK_MAP, unlimited_stock=True)

    slot_texts = [emit_slot(slot, " " * 20) for slot in pack.slots]
    lines.append("Slots = {\n" + "".join(
        f"{' ' * 20}{text},\n" for text in slot_texts) + f"{' ' * 16}}},")

    if pack.transmute:
        parts = ", ".join(
            f"new PackTransmute {{ ChanceBp = {round(tm.chance * 10000)}, "
            f"ToPackId = {cs_string(tm.into)} }}" for tm in pack.transmute)
        lines.append("Transmutes = { " + parts + " },")

    body = "".join(f"\n{' ' * 16}{line}" for line in lines)
    return "new PackDefinition {" + body + "\n            }"


def field_name(pack_id: str) -> str:
    return "".join(part.capitalize() for part in pack_id.split("_"))


def generate(packs, shop) -> str:
    out = [
        "// <auto-generated>",
        "//     DO NOT EDIT THIS FILE.",
        "//",
        "//     Generated from tools/packs/catalog.py by tools/gen_packs.py.",
        "//     Edit the Python and regenerate; anything written here is lost on",
        "//     the next run. A pack that needs hand-written C# belongs in",
        "//     PackCatalog.Manual.cs, which the generator never touches.",
        "// </auto-generated>",
        "",
        "using System.Collections.Generic;",
        "using Game.Cards;",
        "",
        "namespace Game.Core.Packs",
        "{",
        "    /// <summary>The authored packs. See docs/MAKING_PACKS.md.</summary>",
        "    public static class PackCatalogGenerated",
        "    {",
    ]
    for pack in packs:
        out.append(f"        public static readonly PackDefinition "
                   f"{field_name(pack.id)} = {emit_pack(pack)};")
        out.append("")
    names = ", ".join(field_name(p.id) for p in packs)
    out += [
        "        /// <summary>Every generated pack, in authoring order.</summary>",
        "        public static readonly IReadOnlyList<PackDefinition> Packs =",
        f"            new List<PackDefinition> {{ {names} }};",
        "",
        "        /// <summary>The shop lineup, left to right - one entry per pack",
        "        /// position. Authored with set_shop(...) in catalog.py.</summary>",
        "        public static readonly IReadOnlyList<ShopSlot> ShopSlots =",
        "            new List<ShopSlot>",
        "            {",
    ]
    for slot in shop:
        out.append(f"                {emit_shop_slot(slot, ' ' * 16)},")
    out += [
        "            };",
        "    }",
        "}",
        "",
    ]
    return "\n".join(out)


# ---------------------------------------------------------------------------

def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true",
                        help="validate only, write nothing")
    parser.add_argument("--print", dest="to_stdout", action="store_true",
                        help="print the C# instead of writing it")
    args = parser.parse_args()

    packs = [pack.resolved() for pack in model.ALL_PACKS]
    shop = list(model.SHOP)

    problems = validate(packs)
    shop_errors, shop_warnings = validate_shop(shop, packs)
    problems += shop_errors
    if problems:
        print(f"{len(problems)} problem(s):", file=sys.stderr)
        for line in problems:
            print(f"  {line}", file=sys.stderr)
        return 1
    for line in shop_warnings:
        print(f"warning: {line}", file=sys.stderr)

    text = generate(packs, shop)

    if args.to_stdout:
        print(text)
        return 0
    if args.check:
        print(f"ok: {len(packs)} pack(s), "
              f"{sum(len(p.slots) for p in packs)} slot(s), "
              f"{len(shop)} shop slot(s)")
        return 0

    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    previous = OUT_PATH.read_text(encoding="utf-8") if OUT_PATH.exists() else None
    if previous == text:
        print(f"unchanged: {OUT_PATH.relative_to(ROOT)}")
        return 0
    OUT_PATH.write_text(text, encoding="utf-8")
    print(f"wrote {OUT_PATH.relative_to(ROOT)} - {len(packs)} pack(s), "
          f"{sum(len(p.slots) for p in packs)} slot(s), "
          f"{len(shop)} shop slot(s)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
