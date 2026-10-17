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
    "roll_left_to_right": "RollLeftToRight",
    "allow_duplicates": "AllowDuplicates",
    "shuffle_order": "ShuffleOrder",
}

# Fields whose value is a C# enum member rather than a literal.
ENUM_OF = {
    "rarity": "Rarity", "rarity_at_least": "Rarity", "rarity_at_most": "Rarity",
    "kind": "PackCardKind", "tier": "PackTier",
}
LIST_ENUM_OF = {"archetypes_any": "Archetype", "archetypes_all": "Archetype",
                "archetypes_none": "Archetype"}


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


def emit_assignments(obj, mapping) -> list[str]:
    """`Name = value,` lines for every field that differs from its default."""
    lines = []
    for py_name, cs_name in mapping.items():
        value = getattr(obj, py_name)
        if py_name == "stock" and value is None:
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


def emit_pack(pack) -> str:
    lines = [f"Id = {cs_string(pack.id)},",
             f"DisplayName = {cs_string(pack.name)},"]
    lines += emit_assignments(pack, PACK_MAP)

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


def generate(packs) -> str:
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

    problems = validate(packs)
    if problems:
        print(f"{len(problems)} problem(s):", file=sys.stderr)
        for line in problems:
            print(f"  {line}", file=sys.stderr)
        return 1

    text = generate(packs)

    if args.to_stdout:
        print(text)
        return 0
    if args.check:
        print(f"ok: {len(packs)} pack(s), "
              f"{sum(len(p.slots) for p in packs)} slot(s)")
        return 0

    OUT_PATH.parent.mkdir(parents=True, exist_ok=True)
    previous = OUT_PATH.read_text(encoding="utf-8") if OUT_PATH.exists() else None
    if previous == text:
        print(f"unchanged: {OUT_PATH.relative_to(ROOT)}")
        return 0
    OUT_PATH.write_text(text, encoding="utf-8")
    print(f"wrote {OUT_PATH.relative_to(ROOT)} - {len(packs)} pack(s), "
          f"{sum(len(p.slots) for p in packs)} slot(s)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
