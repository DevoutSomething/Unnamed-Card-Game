"""
Turn Pack objects back into tools/packs/catalog.py source.

This is how Pack Studio saves. It writes a CANONICAL file — same idea as
carddata.py for cards — so a pack written by the GUI and one written by hand
come out identically formatted and a diff only ever shows a real change.

Safety: `write_catalog` re-reads what it produced and refuses to overwrite
anything it cannot reproduce exactly, so a bug here can never quietly eat your
catalog. It also keeps a .bak of the previous file.

What is NOT preserved: loose comments in catalog.py, and variables like
IN_CLASS that several packs share. Per-pack reasoning belongs in the pack's
`note=` field, which IS written back out as a comment.
"""

from __future__ import annotations

import pathlib
from typing import Iterable, List

from . import model

CATALOG_PATH = pathlib.Path(__file__).resolve().parent / "catalog.py"

HEADER = '''"""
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

'''

# Python value -> the authoring constant that means it.
RARITY_CONST = {r: r.upper() for r in model.RARITIES}
TIER_CONST = {t: t.upper() for t in model.TIERS}
ARCHETYPE_CONST = {a: a.upper() for a in model.ARCHETYPES}
KIND_CONST = {model.ANY_KIND: "ANY_KIND", model.GUY: "GUY", model.SPELL: "SPELL"}


def var_name(pack_id: str) -> str:
    return pack_id.upper().replace("-", "_") + "_PACK"


def py(value) -> str:
    """A plain Python literal."""
    if isinstance(value, str):
        return repr(value)
    if isinstance(value, bool):
        return "True" if value else "False"
    return repr(value)


def str_list(values) -> str:
    return "[" + ", ".join(repr(v) for v in values) + "]"


def keep_expr(keep: model.Keep) -> str:
    if keep.mode == "Auto":
        return "AUTO"
    if keep.mode == "Any":
        return "ANY"
    if keep.mode == "AtMost":
        return f"AT_MOST({keep.count})"
    if keep.mode == "PickOne":
        return f"PICK_1_OF({keep.count})"
    return f"EXACTLY({keep.count})"


def weights_expr(weights: dict) -> str:
    parts = [f"{rarity.lower()}={amount}"
             for rarity, amount in weights.items() if amount]
    return "weights(" + ", ".join(parts) + ")"


def _default(obj, name):
    spec = obj.__dataclass_fields__[name]
    if spec.default is not model.field(default=None).default.__class__:  # pragma: no cover
        pass
    from dataclasses import MISSING
    if spec.default is not MISSING:
        return spec.default
    if spec.default_factory is not MISSING:  # type: ignore[attr-defined]
        return spec.default_factory()  # type: ignore[attr-defined]
    return MISSING


def filter_args(flt: model.Filter) -> List[str]:
    """Only the filter fields that differ from their defaults."""
    out = []
    for name in flt.__dataclass_fields__:
        value = getattr(flt, name)
        if value == _default(flt, name):
            continue
        if name in ("rarity", "rarity_at_least", "rarity_at_most"):
            out.append(f"{name}={RARITY_CONST.get(value, py(value))}")
        elif name in ("archetypes_any", "archetypes_all", "archetypes_none"):
            out.append(f"{name}=[" + ", ".join(
                ARCHETYPE_CONST.get(v, py(v)) for v in value) + "]")
        elif name == "kind":
            out.append(f"kind={KIND_CONST.get(value, py(value))}")
        elif isinstance(value, list):
            out.append(f"{name}={str_list(value)}")
        else:
            out.append(f"{name}={py(value)}")
    return out


def slot_expr(slot: model.Slot, indent: str) -> str:
    args = filter_args(slot.filter)

    if slot.weights:
        args.append("weights=" + weights_expr(slot.weights))
    if slot.keep != model.ANY:
        args.append("keep=" + keep_expr(slot.keep))
    for name in ("mult", "rerollable", "link", "allow_duplicate",
                 "gold", "augment", "max_energy", "pack"):
        value = getattr(slot, name)
        if value != _default(slot, name):
            args.append(f"{name}={py(value)}")
    if slot.transmute:
        parts = ", ".join(
            f"Transmute({t.chance}, {slot_expr(t.into, indent)})" for t in slot.transmute)
        args.append(f"transmute=[{parts}]")

    if not args:
        return "Slot()"
    one_line = "Slot(" + ", ".join(args) + ")"
    if len(indent) + len(one_line) <= 92:
        return one_line
    inner = indent + "    "
    return "Slot(\n" + "".join(f"{inner}{a},\n" for a in args) + indent + ")"


def slots_block(slots: Iterable[model.Slot], indent: str) -> str:
    """Identical consecutive slots collapse to `Slot(...) * n`, the way a
    person would have written them."""
    slots = list(slots)
    if not slots:
        return "[]"

    groups: List[tuple[str, int]] = []
    for slot in slots:
        text = slot_expr(slot, indent + "    ")
        if groups and groups[-1][0] == text:
            groups[-1] = (text, groups[-1][1] + 1)
        else:
            groups.append((text, 1))

    if len(groups) == 1 and groups[0][1] > 1:
        return f"{groups[0][0]} * {groups[0][1]}"

    inner = indent + "    "
    lines = [(f"{text} * {count}" if count > 1 else text) for text, count in groups]
    return "[\n" + "".join(f"{inner}{line},\n" for line in lines) + indent + "]"


# A chained call continues the statement on the next line, so each one needs a
# line continuation in the emitted source.
NEWLINE = " \\\n"


def _mod_calls(pack: model.Pack, indent: str) -> str:
    """The every_slot / slot_at / replace_slot / add_slots calls a derived pack
    recorded, so live inheritance survives a save."""
    out = ""
    for mod in pack._slot_mods:
        kind = mod[0]
        if kind == "every":
            args = ", ".join(f"{k}={py(v)}" if not isinstance(v, list) else f"{k}={str_list(v)}"
                             for k, v in mod[1].items())
            out += NEWLINE + indent + f".every_slot({args})"
        elif kind == "at":
            args = ", ".join(f"{k}={py(v)}" if not isinstance(v, list) else f"{k}={str_list(v)}"
                             for k, v in mod[2].items())
            out += NEWLINE + indent + f".slot_at({mod[1]}, {args})"
        elif kind == "replace":
            out += NEWLINE + indent + f".replace_slot({mod[1]}, {slot_expr(mod[2], indent)})"
        elif kind == "add":
            slots = ", ".join(slot_expr(s, indent) for s in mod[1])
            out += NEWLINE + indent + f".add_slots({slots})"
    return out


def derived_source(pack: model.Pack) -> str:
    """A pack that stays LINKED to its parent: parent edits reach it."""
    indent = "    "
    args = [f"id={py(pack.id)}"]
    for key, value in pack._overrides.items():
        if key == "slots":
            args.append("slots=" + slots_block(value, indent))
        elif key == "tier":
            args.append("tier=" + TIER_CONST.get(value, py(value)))
        elif isinstance(value, list):
            args.append(f"{key}={str_list(value)}")
        else:
            args.append(f"{key}={py(value)}")

    out = ""
    if pack.note:
        for line in pack.note.strip().splitlines():
            out += f"# {line}".rstrip() + "\n"
    out += f"{var_name(pack.id)} = {var_name(pack._parent.id)}.derive(\n"
    out += "".join(f"{indent}{a},\n" for a in args)
    out += ")"
    out += _mod_calls(pack, indent)
    return out + "\n"


def pack_source(pack: model.Pack) -> str:
    if pack._parent is not None:
        return derived_source(pack)

    indent = "    "
    args: List[str] = [f"id={py(pack.id)}", f"name={py(pack.name)}"]

    for name in ("description",):
        if getattr(pack, name):
            args.append(f"{name}={py(getattr(pack, name))}")
    if pack.tier != model.STANDARD:
        args.append("tier=" + TIER_CONST.get(pack.tier, py(pack.tier)))
    for name in ("art", "idle_anim", "hover_anim", "open_anim", "transmute_anim",
                 "price", "markup", "stock", "shop_weight", "once_per_match",
                 "test_only", "roll_left_to_right", "allow_duplicates", "shuffle_order"):
        value = getattr(pack, name)
        if value != _default(pack, name):
            args.append(f"{name}={py(value)}")
    for name in ("tags", "requires_tags_all", "requires_tags_any"):
        value = getattr(pack, name)
        if value:
            args.append(f"{name}={str_list(value)}")

    args.append("slots=" + slots_block(pack.slots, indent))

    if pack.transmute:
        parts = ", ".join(f"Transmute({t.chance}, {py(t.into)})" for t in pack.transmute)
        args.append(f"transmute=[{parts}]")

    out = ""
    if pack.note:
        for line in pack.note.strip().splitlines():
            out += f"# {line}".rstrip() + "\n"
    out += f"{var_name(pack.id)} = Pack(\n"
    out += "".join(f"{indent}{a},\n" for a in args)
    out += ")\n"
    return out


def catalog_source(packs: Iterable[model.Pack]) -> str:
    body = "\n".join(pack_source(p) for p in packs)
    return HEADER + "\n" + body


def round_trips(packs: Iterable[model.Pack]) -> tuple[bool, str]:
    """Emit, re-read what we emitted, emit again, and compare.

    If the two disagree, this writer cannot faithfully represent one of these
    packs and must not touch the file.
    """
    packs = list(packs)
    first = catalog_source(packs)
    namespace = {}
    with model.scratch_registry():
        try:
            exec(compile(first, "<catalog>", "exec"),
                 {"__name__": "packs.catalog", "__package__": "packs"}, namespace)
        except Exception as exc:
            return False, f"the generated catalog does not run: {exc}"
        second = catalog_source(list(model.ALL_PACKS))
    if first != second:
        for a, b in zip(first.splitlines(), second.splitlines()):
            if a != b:
                return False, f"round-trip differs:\n  wrote: {a}\n  reread: {b}"
        return False, "round-trip differs in length"
    return True, ""


def write_catalog(packs: Iterable[model.Pack], path: pathlib.Path | None = None) -> str:
    """Write catalog.py, refusing if it would not round-trip. Returns a message."""
    packs = list(packs)
    ok, why = round_trips(packs)
    if not ok:
        raise ValueError("refusing to save - " + why)

    path = path or CATALOG_PATH
    text = catalog_source(packs)
    if path.exists():
        current = path.read_text(encoding="utf-8")
        if current == text:
            return f"no changes to {path.name}"
        path.with_suffix(".py.bak").write_text(current, encoding="utf-8")
    path.write_text(text, encoding="utf-8")
    return f"wrote {path.name} ({len(packs)} packs; previous kept as {path.name}.bak)"
