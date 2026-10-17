"""
The slot library — named slots you can drop into any pack.

Authoring-only. Nothing in the game reads this file: inserting a library slot
into a pack COPIES it (a snapshot, like `Pack.copy`), so the pack's slot in
catalog.py is complete on its own and editing a library entry later never
changes a pack that already used it.

Stored as Python in tools/packs/slot_library.py, written with the same
`writer.slot_expr` that writes catalog.py, so an entry reads exactly like the
slot it will become:

    LIBRARY = {
        'In-class Common': Slot(rarity=COMMON, hero_pool=True),
    }

Like the catalog writer, `save` re-reads what it produced and refuses to write
anything it cannot reproduce exactly, and keeps a .bak.
"""

from __future__ import annotations

import copy as _copy
import pathlib
from typing import Dict

from . import model, writer

LIBRARY_PATH = pathlib.Path(__file__).resolve().parent / "slot_library.py"

HEADER = '''"""
THE SLOT LIBRARY - named slots Pack Studio can insert into any pack.

Authoring only: the game never reads this. Inserting an entry COPIES it into
the pack, so editing an entry here never changes a pack that already used it.
Pack Studio rewrites this file; edit it there or by hand, either is fine.
"""

from .model import *  # noqa: F401,F403  (the authoring vocabulary)

'''


def source(entries: Dict[str, model.Slot]) -> str:
    indent = "    "
    body = "".join(f"{indent}{name!r}: {writer.slot_expr(slot, indent)},\n"
                   for name, slot in entries.items())
    return HEADER + "LIBRARY = {\n" + body + "}\n"


def _parse(text: str) -> Dict[str, model.Slot]:
    namespace: dict = {}
    exec(compile(text, str(LIBRARY_PATH), "exec"),
         {"__name__": "packs.slot_library", "__package__": "packs"}, namespace)
    entries = namespace.get("LIBRARY", {})
    if not isinstance(entries, dict) or not all(
            isinstance(k, str) and isinstance(v, model.Slot) for k, v in entries.items()):
        raise ValueError("LIBRARY must be a dict of name -> Slot")
    return entries


def load(path: pathlib.Path | None = None) -> Dict[str, model.Slot]:
    """Every saved entry, in file order. A missing file is an empty library."""
    path = path or LIBRARY_PATH
    if not path.exists():
        return {}
    return _parse(path.read_text(encoding="utf-8"))


def save(entries: Dict[str, model.Slot], path: pathlib.Path | None = None) -> str:
    path = path or LIBRARY_PATH
    text = source(entries)
    if source(_parse(text)) != text:
        raise ValueError("refusing to save the slot library - it would not round-trip")
    if path.exists():
        current = path.read_text(encoding="utf-8")
        if current == text:
            return f"no changes to {path.name}"
        path.with_suffix(".py.bak").write_text(current, encoding="utf-8")
    path.write_text(text, encoding="utf-8")
    return f"wrote {path.name} ({len(entries)} slot(s))"


def instance(slot: model.Slot) -> model.Slot:
    """A fresh, independent copy for a pack to own."""
    return _copy.deepcopy(slot)
