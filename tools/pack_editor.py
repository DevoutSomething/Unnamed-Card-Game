"""
Pack Studio — the GUI for making card packs.

    python tools/pack_editor.py

Left: every pack. Right: the one you picked, as a form that folds away the
parts you aren't using. Save writes tools/packs/catalog.py and runs
gen_packs.py, so the game has the change after Unity's next recompile — no
Import All, no baking.

Design notes, because a pack has a LOT of fields:
  - Related fields live in a Collapsible. Only Identity and Slots start open;
    everything else shows a one-line summary of what's inside while it's shut,
    so folding never hides that you set something.
  - Every choice box is searchable — type two letters instead of scrolling.
  - Lists of names (tags, tribes, archetypes, card ids) are tag boxes: search a
    known list, click to add a chip, x to remove. Free text is allowed, because
    a new tag has to be typeable the first time.
  - New packs start on sensible defaults and are immediately valid, so the form
    is never a wall of blanks.

Needs no extra packages — plain tkinter.
"""

from __future__ import annotations

import contextlib
import pathlib
import subprocess
import sys
import tkinter as tk
from tkinter import messagebox, ttk

ROOT = pathlib.Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))

from packs import cardmatch, model, writer  # noqa: E402
from packs import catalog as _catalog  # noqa: E402,F401  (importing registers the packs)
from packui import (BODY, Collapsible, H1, HoverCard, IntField, PALETTE,  # noqa: E402
                    SMALL, Scroller, SearchCombo, TagBox, labelled)

import gen_packs  # noqa: E402

WINDOW = "1480x940"


def _catalog_cards():
    """Every card and hero, for the "matches N cards" readout. Read once — the
    cards can't change while Pack Studio is open, and re-reading 53 files on
    every keystroke would be absurd.

    Degrades to an empty catalog rather than failing to launch, because
    authoring a pack must not require the card files to be readable — but it
    SAYS so, because a silently empty catalog blanks every "matches N cards"
    readout, which reads as the feature being broken rather than the cards
    being unreadable."""
    try:
        sys.path.insert(0, str(ROOT / "tools"))
        import carddata
        return carddata.all_cards(), carddata.load_heroes()
    except Exception as error:          # reported, never swallowed
        print(f"Pack Studio: couldn't read the cards, so slots can't say what they "
              f"match ({type(error).__name__}: {error})", file=sys.stderr)
        return [], []


CARDS, HEROES = _catalog_cards()

KEEP_LABELS = {
    "ANY (tick what you want)": model.ANY,
    "AUTO (goes straight in)": model.AUTO,
    "PICK 1 OF 2": model.PICK_1_OF(2),
    "PICK 1 OF 3": model.PICK_1_OF(3),
    "PICK 1 OF 4": model.PICK_1_OF(4),
    "AT MOST 1": model.AT_MOST(1),
    "AT MOST 2": model.AT_MOST(2),
    "EXACTLY 1": model.EXACTLY(1),
}


def keep_label(keep: model.Keep) -> str:
    for label, value in KEEP_LABELS.items():
        if value == keep:
            return label
    return "ANY (tick what you want)"


# ====================================================== field specifications
# (kind, attribute, label, hint, extra). Driving the form from data keeps the
# widget code to one builder instead of one block per field.

PACK_SECTIONS = [
    ("Identity", True, [
        ("str", "id", "Pack id", "lowercase_with_underscores; the game's name for it", None),
        ("str", "name", "Display name", "what the player reads", None),
        ("text", "description", "Description", "one line on the shop tile", None),
        ("choice", "tier", "Tier", "how good the PACK is, not its cards", model.TIERS),
        ("tags", "tags", "Tags", "for pack pools, e.g. tribe / comeback", ["tribe", "comeback", "winstreak", "starter", "feature"]),
        ("text", "note", "Design note", "saved as a comment above the pack", None),
    ]),
    ("Price and stock", False, [
        ("intn", "price", "Price", "blank = let the model price it (not wired yet)", None),
        ("float", "markup", "Markup", "1.0 = fair value", None),
        ("intn", "stock", "Stock per slot", "blank = unlimited; 1 = can't buy twice", None),
    ]),
    ("Availability", False, [
        ("int", "shop_weight", "Shop weight", "0 = never offered directly", None),
        ("bool", "once_per_match", "Once per match", "never offered twice in a match", None),
        ("bool", "test_only", "Test matches only", "local TestMode only", None),
        ("tags", "requires_tags_all", "Requires ALL tags", "player tags (not wired yet)", []),
        ("tags", "requires_tags_any", "Requires ANY tag", "player tags (not wired yet)", []),
    ]),
    ("Art and animation", False, [
        ("str", "art", "Art name", "Resources/UI/Packs/pack_<name>.png", None),
        ("str", "idle_anim", "Idle animation", "", None),
        ("str", "hover_anim", "Hover animation", "", None),
        ("str", "open_anim", "Open animation", "", None),
        ("str", "transmute_anim", "Transmute animation", "", None),
    ]),
    ("Rolling", False, [
        ("bool", "roll_left_to_right", "Roll left to right", "off = random slot order", None),
        ("bool", "allow_duplicates", "Allow duplicate cards", "off = a card fills one slot", None),
        ("bool", "shuffle_order", "Shuffle the dealt order", "so the order tells nothing", None),
    ]),
]

SLOT_SECTIONS = [
    ("What it rolls", True, [
        ("choice", "rarity", "Rarity (exact)", "", model.RARITIES),
        ("choice", "rarity_at_least", "Rarity at least", "", model.RARITIES),
        ("choice", "rarity_at_most", "Rarity at most", "", model.RARITIES),
        ("choice", "kind", "Card type", "", [model.ANY_KIND, model.GUY, model.SPELL]),
        ("bool", "hero_pool", "Only my hero's pool", "the usual one", None),
    ]),
    ("Class, tribe and tags", False, [
        ("tags", "archetypes_any", "Archetypes (any of)", "", model.ARCHETYPES),
        ("tags", "archetypes_all", "Archetypes (all of)", "", model.ARCHETYPES),
        ("tags", "archetypes_none", "Archetypes (none of)", "", model.ARCHETYPES),
        ("bool", "neutral_only", "Classless only", "", None),
        ("tags", "sharing_any", "Shared how", "blank = any; pick several to combine",
         list(model.SHARINGS)),
        ("tags", "tribes_any", "Tribes (any of)", "", []),
        ("tags", "tribes_all", "Tribes (all of)", "", []),
        ("tags", "tribes_none", "Tribes (none of)", "", []),
        ("tags", "tags_any", "Card tags (any of)", "", []),
        ("tags", "tags_all", "Card tags (all of)", "", []),
        ("tags", "tags_none", "Card tags (none of)", "", []),
    ]),
    ("Hero signing", False, [
        ("choice", "hero", "Signed to hero", "", []),
        ("bool", "signed_to_me", "Signed to the opener", "", None),
        ("bool", "unsigned_only", "Unsigned only", "", None),
    ]),
    ("Named cards", False, [
        ("tags", "card_ids", "Only these cards", "", []),
        ("tags", "exclude_card_ids", "Never these cards", "", []),
    ]),
    ("Cost and body", False, [
        ("intn", "energy", "Energy (exact)", "", None),
        ("intn", "energy_min", "Energy min", "", None),
        ("intn", "energy_max", "Energy max", "", None),
        ("bool", "energy_at_most_my_max", "Playable right now", "", None),
        ("str", "has_ability", "Has ability", "e.g. lifesteal", None),
        ("intn", "attack_min", "Attack min", "", None),
        ("intn", "health_min", "Health min", "", None),
        ("intn", "total_stat_min", "Attack+health min", "", None),
        ("intn", "gold_min", "Gold min", "", None),
        ("intn", "gold_max", "Gold max", "", None),
    ]),
    ("What they already own", False, [
        ("bool", "allow_in_deck", "Allow cards in my deck", "on by default", None),
        ("bool", "only_in_deck", "ONLY cards in my deck", "", None),
        ("bool", "allow_tokens", "Allow tokens", "off everywhere by default", None),
    ]),
    ("Advanced", False, [
        ("float", "mult", "Price multiplier", "this slot only", None),
        ("bool", "rerollable", "Rerollable", "", None),
        ("str", "link", "Link name", "slots sharing a name roll once", None),
        ("bool", "allow_duplicate", "May repeat a card", "", None),
        ("intn", "gold", "Gold payload", "instead of a card", None),
        ("str", "augment", "Augment payload", "augment id", None),
        ("intn", "max_energy", "Max-energy payload", "", None),
        ("str", "pack", "Nested pack payload", "a pack id", None),
    ]),
]

# Which specs live on the slot itself rather than its filter.
SLOT_OWN_FIELDS = {"mult", "rerollable", "link", "allow_duplicate",
                   "gold", "augment", "max_energy", "pack"}


class FieldBinder:
    """Builds widgets from a spec list and moves values to and from an object.

    One of these per section, so a section knows how to load and save itself
    and the form never has a hand-written getter per field.
    """

    def __init__(self, parent, specs, target_of, on_change):
        self.specs = specs
        self.target_of = target_of
        self.on_change = on_change
        self.widgets = {}
        self._loading = False

        row = 0
        for kind, attr, label, hint, extra in specs:
            widget = self._make(parent, kind, extra)
            self.widgets[attr] = (kind, widget)
            row = labelled(parent, row, label, widget, hint)

    def _make(self, parent, kind, extra):
        changed = self._changed
        if kind == "bool":
            var = tk.BooleanVar()
            box = ttk.Checkbutton(parent, variable=var)
            box.var = var
            var.trace_add("write", lambda *_: changed())
            return box
        if kind in ("int", "intn"):
            return IntField(parent, on_change=changed, blank_is_none=(kind == "intn"))
        if kind == "float":
            field = IntField(parent, on_change=changed, blank_is_none=True)
            return field
        if kind == "choice":
            return SearchCombo(parent, list(extra or []), on_change=changed)
        if kind == "tags":
            return TagBox(parent, list(extra or []), on_change=changed)
        if kind == "text":
            var = tk.StringVar()
            entry = ttk.Entry(parent, textvariable=var, width=52)
            entry.var = var
            var.trace_add("write", lambda *_: changed())
            return entry
        var = tk.StringVar()
        entry = ttk.Entry(parent, textvariable=var, width=26)
        entry.var = var
        var.trace_add("write", lambda *_: changed())
        return entry

    def _changed(self):
        if not self._loading:
            self.on_change()

    # --- moving values -------------------------------------------------

    def load(self, obj):
        self._loading = True
        try:
            for kind, attr, _l, _h, _e in self.specs:
                target = self.target_of(obj, attr)
                value = getattr(target, attr, None)
                _, widget = self.widgets[attr]
                if kind == "bool":
                    widget.var.set(bool(value))
                elif kind in ("int", "intn"):
                    widget.set(value)
                elif kind == "float":
                    widget.var.set("" if value is None else str(value))
                elif kind == "choice":
                    widget.set(value)
                elif kind == "tags":
                    widget.set(value)
                else:
                    widget.var.set("" if value is None else str(value))
        finally:
            self._loading = False

    def save(self, obj):
        for kind, attr, _l, _h, _e in self.specs:
            target = self.target_of(obj, attr)
            _, widget = self.widgets[attr]
            if kind == "bool":
                value = widget.var.get()
            elif kind in ("int", "intn"):
                value = widget.get()
            elif kind == "float":
                text = widget.var.get().strip()
                try:
                    value = float(text) if text else 1.0
                except ValueError:
                    value = 1.0
            elif kind == "choice":
                value = widget.get()
            elif kind == "tags":
                value = widget.get()
            else:
                value = widget.var.get().strip() or None
            if kind == "str" and value is None and attr in ("id", "name"):
                continue                      # never blank the identity fields
            setattr(target, attr, value)


class SlotEditor(ttk.Frame):
    """One slot, as a stack of folding sections."""

    def __init__(self, parent, studio, slot: model.Slot, index: int):
        super().__init__(parent)
        self.studio = studio
        self.slot = slot
        self.index = index

        self.outer = Collapsible(self, f"Slot {index + 1}", opened=(index == 0),
                                 summary=self._summary)
        self.outer.pack(fill="x")

        bar = ttk.Frame(self.outer.body)
        bar.pack(fill="x", pady=(0, 4))
        ttk.Button(bar, text="Duplicate", width=10,
                   command=lambda: studio.duplicate_slot(index)).pack(side="left")
        ttk.Button(bar, text="Delete", width=8,
                   command=lambda: studio.delete_slot(index)).pack(side="left", padx=(4, 0))
        ttk.Button(bar, text="Move up", width=9,
                   command=lambda: studio.move_slot(index, -1)).pack(side="left", padx=(4, 0))
        ttk.Button(bar, text="Move down", width=11,
                   command=lambda: studio.move_slot(index, 1)).pack(side="left", padx=(4, 0))

        keep_row = ttk.Frame(self.outer.body)
        keep_row.pack(fill="x", pady=(0, 4))
        ttk.Label(keep_row, text="Keep mode").pack(side="left", padx=(0, 8))
        self.keep = SearchCombo(keep_row, list(KEEP_LABELS), on_change=studio.form_changed,
                                allow_blank=False, width=26)
        self.keep.pack(side="left")

        weights_row = ttk.Frame(self.outer.body)
        weights_row.pack(fill="x", pady=(0, 6))
        ttk.Label(weights_row, text="Rarity weights").pack(side="left", padx=(0, 8))
        self.weights = {}
        for rarity in model.RARITIES:
            ttk.Label(weights_row, text=rarity[:3], font=SMALL).pack(side="left", padx=(6, 2))
            field = IntField(weights_row, on_change=studio.form_changed, width=5,
                             blank_is_none=True)
            field.pack(side="left")
            self.weights[rarity] = field
        ttk.Label(weights_row, text="blank = no bias", font=SMALL,
                  foreground=PALETTE["dim"]).pack(side="left", padx=(10, 0))

        self.binders = []
        for title, opened, specs in SLOT_SECTIONS:
            block = Collapsible(self.outer.body, title, opened=opened,
                                summary=lambda s=specs: self._section_summary(s))
            block.pack(fill="x", pady=(2, 0))
            grid = ttk.Frame(block.body)
            grid.pack(fill="x")
            binder = FieldBinder(grid, specs, self._target_of, studio.form_changed)
            self.binders.append((block, binder))

        # What this slot can actually roll. The roller does NOT substitute: a
        # filter matching nothing leaves the slot empty and raises a content
        # warning, so "0" is an error, not a style note.
        self.matches_label = ttk.Label(self.outer.body, text="", font=SMALL,
                                       wraplength=760, justify="left")
        self.matches_label.pack(fill="x", anchor="w", pady=(4, 0))

        self.load()

    def _target_of(self, slot, attr):
        return slot if attr in SLOT_OWN_FIELDS else slot.filter

    def _section_summary(self, specs) -> str:
        parts = []
        for kind, attr, label, _h, _e in specs:
            target = self._target_of(self.slot, attr)
            value = getattr(target, attr, None)
            default = model.Slot().filter if target is self.slot.filter else model.Slot()
            if value == getattr(default, attr, None):
                continue
            if kind == "bool" and value:
                parts.append(label.lower())
            elif kind == "tags" and value:
                parts.append(f"{label.lower()}: {', '.join(value)}")
            elif kind not in ("bool", "tags") and value not in (None, ""):
                parts.append(f"{label.lower()} {value}")
        text = " · ".join(parts)
        return text if len(text) <= 70 else text[:67] + "..."

    def _summary(self) -> str:
        flt = self.slot.filter
        bits = []
        if flt.rarity:
            bits.append(flt.rarity)
        elif flt.rarity_at_least:
            bits.append(f"{flt.rarity_at_least}+")
        if flt.hero_pool:
            bits.append("in class")
        if flt.sharing_any:
            bits.append("/".join(s.lower() for s in flt.sharing_any))
        if flt.tribes_any:
            bits.append("/".join(flt.tribes_any))
        if self.slot.weights:
            bits.append("weighted")
        if self.slot.keep != model.ANY:
            bits.append(keep_label(self.slot.keep).split(" (")[0].lower())
        return " · ".join(bits) or "any card"

    def load(self):
        self.keep.set(keep_label(self.slot.keep))
        for rarity, field in self.weights.items():
            field.set((self.slot.weights or {}).get(rarity))
        for _block, binder in self.binders:
            binder.load(self.slot)

    def save(self):
        self.slot.keep = KEEP_LABELS.get(self.keep.get() or "", model.ANY)
        weights = {r: f.get() for r, f in self.weights.items() if f.get()}
        self.slot.weights = weights or None
        for _block, binder in self.binders:
            binder.save(self.slot)

    def refresh_summaries(self):
        self.outer.refresh()
        for block, _binder in self.binders:
            block.refresh()
        self.refresh_matches()

    def refresh_matches(self):
        """Answer "what can this slot roll?" in the form, while you type."""
        if not CARDS:
            self.matches_label.configure(text="")
            return
        text, severity = cardmatch.describe(self.slot.filter, CARDS, HEROES)
        ignored = cardmatch.ignored_fields(self.slot.filter)
        if ignored:
            text += f"   (before {', '.join(ignored)}, which only a live player decides)"
        if self.slot.payload != "Card":
            text = f"this slot hands out {self.slot.payload}, not a card"
            severity = "ok"
        self.matches_label.configure(
            text=text,
            foreground={"ok": PALETTE["dim"], "warn": PALETTE["warn"],
                        "bad": PALETTE["bad"]}[severity])


class PackStudio(tk.Tk):
    def __init__(self):
        super().__init__()
        self.title("Pack Studio — Unnamed Card Game")
        self.geometry(WINDOW)
        self.configure(bg=PALETTE["bg"])

        style = ttk.Style(self)
        style.theme_use("clam")
        style.configure(".", background=PALETTE["bg"], foreground=PALETTE["text"], font=BODY)
        style.configure("TLabelframe", background=PALETTE["bg"])
        style.configure("TLabelframe.Label", font=H1, foreground=PALETTE["accent"])
        style.configure("Treeview", rowheight=22, fieldbackground=PALETTE["panel"])

        self.current: model.Pack | None = None
        self.slot_editors: list[SlotEditor] = []
        # Depth counter, not a bool: rebuilding slots happens inside loading a
        # pack, and a bool would be cleared by the inner one finishing.
        self._suspend = 0

        self._build_toolbar()
        panes = ttk.PanedWindow(self, orient="horizontal")
        panes.pack(fill="both", expand=True)
        panes.add(self._build_list(panes), weight=1)
        panes.add(self._build_form(panes), weight=3)

        self.status = tk.Label(self, text="", anchor="w", padx=10, pady=5, font=SMALL,
                               bg=PALETTE["panel"], fg=PALETTE["dim"])
        self.status.pack(side="bottom", fill="x")

        self.bind_all("<Control-s>", lambda e: self.save())
        self.refresh_list()
        if model.ALL_PACKS:
            self.select_pack(model.ALL_PACKS[0].id)
        self.say("Pack Studio ready. Ctrl+S saves and regenerates.")


    @contextlib.contextmanager
    def _quiet(self):
        """Suspend change handling.

        Building a widget sets its variable, which fires its trace. Without
        this, rebuilding the slot widgets calls form_changed, which refreshes
        the list, which re-selects the pack, which rebuilds the slots - an
        infinite loop that hangs the window on the first edit.
        """
        self._suspend += 1
        try:
            yield
        finally:
            self._suspend -= 1

    # --- chrome --------------------------------------------------------

    def _build_toolbar(self):
        bar = ttk.Frame(self, padding=(10, 8))
        bar.pack(fill="x")
        ttk.Label(bar, text="Pack Studio", font=H1,
                  foreground=PALETTE["accent"]).pack(side="left", padx=(0, 16))
        ttk.Button(bar, text="New pack", command=self.new_pack).pack(side="left")
        ttk.Button(bar, text="Duplicate — linked",
                   command=lambda: self.duplicate_pack(linked=True)).pack(side="left", padx=(6, 0))
        ttk.Button(bar, text="Duplicate — separate",
                   command=lambda: self.duplicate_pack(linked=False)).pack(side="left", padx=(6, 0))
        ttk.Button(bar, text="Delete", command=self.delete_pack).pack(side="left", padx=(6, 0))
        ttk.Button(bar, text="Validate", command=self.validate).pack(side="left", padx=(20, 0))
        ttk.Button(bar, text="Save + generate  (Ctrl+S)",
                   command=self.save).pack(side="left", padx=(6, 0))

    def _build_list(self, parent):
        frame = ttk.Frame(parent, padding=(8, 6))
        ttk.Label(frame, text="Packs", font=H1,
                  foreground=PALETTE["accent"]).pack(anchor="w", pady=(0, 4))
        columns = ("tier", "price", "slots", "link")
        holder = ttk.Frame(frame)
        holder.pack(fill="both", expand=True)
        self.tree = ttk.Treeview(holder, columns=columns, show="tree headings", height=28)
        bar = ttk.Scrollbar(holder, orient="vertical", command=self.tree.yview)
        self.tree.configure(yscrollcommand=bar.set)
        bar.pack(side="right", fill="y")
        self.tree.pack(side="left", fill="both", expand=True)

        self.tree.heading("#0", text="Pack")
        self.tree.column("#0", width=180)
        for key, width in zip(columns, (72, 56, 46, 64)):
            self.tree.heading(key, text=key.title())
            self.tree.column(key, width=width, anchor="w")
        self.tree.bind("<<TreeviewSelect>>", self._on_select)

        # Hovering a row explains what that pack actually is, so finding the one
        # you meant doesn't mean clicking through all of them.
        HoverCard(self.tree, self._hover_text)

        ttk.Label(frame, text="hover a pack for its details and links",
                  font=SMALL, foreground=PALETTE["dim"]).pack(anchor="w", pady=(4, 0))
        return frame

    # --- relationships --------------------------------------------------

    @staticmethod
    def children_of(pack: model.Pack) -> list[model.Pack]:
        """Packs LINKED to this one — they re-read it on every save."""
        return [p for p in model.ALL_PACKS if p._parent is pack]

    def _hover_text(self, event) -> str | None:
        row = self.tree.identify_row(event.y)
        pack = model.BY_ID.get(row)
        if pack is None:
            return None

        price = "free" if pack.price == 0 else (
            "priced by the model" if pack.price is None else f"{pack.price} gold")
        stock = "unlimited" if pack.stock is None else f"{pack.stock} per shop slot"
        lines = [f"{pack.name}  ({pack.id})",
                 f"{pack.tier} · {price} · stock {stock}"]
        if pack.description:
            lines.append(pack.description)
        if pack.tags:
            lines.append("tags: " + ", ".join(pack.tags))

        lines.append("")
        lines.append(f"{len(pack.slots)} slot(s):")
        for index, slot in enumerate(pack.slots[:8]):
            lines.append(f"  {index + 1}. " + self._slot_line(slot))
        if len(pack.slots) > 8:
            lines.append(f"  ... and {len(pack.slots) - 8} more")

        lines.append("")
        if pack._parent is not None:
            lines.append(f"LINKED to '{pack._parent.id}' — edits there reach here")
        kids = self.children_of(pack)
        if kids:
            lines.append("linked children: " + ", ".join(k.id for k in kids))
            lines.append("editing this pack changes them too")
        if pack._parent is None and not kids:
            lines.append("standalone — no linked parent or children")
        if pack.transmute:
            lines.append("transmutes: " + ", ".join(
                f"{int(t.chance * 100)}% → {t.into}" for t in pack.transmute))
        return "\n".join(lines)

    @staticmethod
    def _slot_line(slot: model.Slot) -> str:
        flt = slot.filter
        bits = []
        if flt.rarity:
            bits.append(flt.rarity)
        elif flt.rarity_at_least:
            bits.append(f"{flt.rarity_at_least}+")
        elif flt.rarity_at_most:
            bits.append(f"{flt.rarity_at_most} or worse")
        if flt.hero_pool:
            bits.append("in class")
        if flt.sharing_any:
            bits.append("shared: " + "/".join(s.lower() for s in flt.sharing_any))
        if flt.kind != model.ANY_KIND:
            bits.append(flt.kind.lower() + "s")
        for label, values in (("tribe", flt.tribes_any), ("tag", flt.tags_any)):
            if values:
                bits.append(f"{label} {'/'.join(values)}")
        if slot.weights:
            bits.append("weights " + "/".join(
                str(v) for v in slot.weights.values()))
        if slot.keep != model.ANY:
            bits.append(keep_label(slot.keep).split(" (")[0].lower())
        if slot.gold:
            bits.append(f"{slot.gold} gold")
        if slot.pack:
            bits.append(f"pack '{slot.pack}'")
        return " · ".join(bits) or "any card"

    def _build_form(self, parent):
        wrapper = ttk.Frame(parent)
        self.scroller = Scroller(wrapper)
        self.scroller.pack(fill="both", expand=True)
        body = self.scroller.body

        self.header = ttk.Label(body, text="", font=H1, foreground=PALETTE["accent"])
        self.header.pack(anchor="w", pady=(0, 2))

        # Links are stated up front: a field you change here may be changing
        # several packs at once, and that should never be a surprise.
        self.link_row = ttk.Frame(body)
        self.link_row.pack(fill="x", pady=(0, 8))
        self.link_label = tk.Label(self.link_row, text="", anchor="w", font=SMALL,
                                   bg=PALETTE["bg"], fg=PALETTE["dim"])
        self.link_label.pack(side="left")
        self.unlink_button = ttk.Button(self.link_row, text="Unlink from parent",
                                        command=self.unlink_pack)

        self.binders = []
        for title, opened, specs in PACK_SECTIONS:
            block = Collapsible(body, title, opened=opened,
                                summary=lambda s=specs: self._pack_section_summary(s))
            block.pack(fill="x", pady=(2, 0))
            grid = ttk.Frame(block.body)
            grid.pack(fill="x")
            binder = FieldBinder(grid, specs, lambda obj, attr: obj, self.form_changed)
            self.binders.append((block, binder))

        self.transmutes_block = Collapsible(body, "Transmutes", opened=False,
                                            summary=self._transmute_summary)
        self.transmutes_block.pack(fill="x", pady=(2, 0))
        self.transmute_body = ttk.Frame(self.transmutes_block.body)
        self.transmute_body.pack(fill="x")

        slots_header = ttk.Frame(body)
        slots_header.pack(fill="x", pady=(12, 2))
        ttk.Label(slots_header, text="Slots", font=H1,
                  foreground=PALETTE["accent"]).pack(side="left")
        ttk.Button(slots_header, text="Add slot",
                   command=self.add_slot).pack(side="left", padx=(12, 0))
        self.slots_note = ttk.Label(slots_header, text="", font=SMALL,
                                    foreground=PALETTE["dim"])
        self.slots_note.pack(side="left", padx=(12, 0))

        self.slots_body = ttk.Frame(body)
        self.slots_body.pack(fill="x")
        return wrapper

    def say(self, text, tone="dim"):
        self.status.configure(text=text, fg=PALETTE.get(tone, PALETTE["dim"]))

    # --- summaries -----------------------------------------------------

    def _pack_section_summary(self, specs) -> str:
        if not self.current:
            return ""
        blank = model.Pack.__dataclass_fields__
        parts = []
        for kind, attr, label, _h, _e in specs:
            value = getattr(self.current, attr, None)
            spec = blank[attr]
            from dataclasses import MISSING
            default = spec.default if spec.default is not MISSING else (
                spec.default_factory() if spec.default_factory is not MISSING else None)
            if value == default:
                continue
            if kind == "bool" and value:
                parts.append(label.lower())
            elif kind == "tags" and value:
                parts.append(f"{label.lower()}: {', '.join(value)}")
            elif kind not in ("bool", "tags") and value not in (None, ""):
                text = str(value)
                parts.append(f"{label.lower()} {text[:28]}")
        text = " · ".join(parts)
        return text if len(text) <= 80 else text[:77] + "..."

    def _transmute_summary(self) -> str:
        if not self.current or not self.current.transmute:
            return "none"
        return ", ".join(f"{int(t.chance * 100)}% → {t.into}"
                         for t in self.current.transmute)

    # --- list ----------------------------------------------------------

    def refresh_list(self):
        with self._quiet():
            self._refresh_list()

    def _refresh_list(self):
        selected = self.current.id if self.current else None
        self.tree.delete(*self.tree.get_children())
        for pack in model.ALL_PACKS:
            kids = len(self.children_of(pack))
            link = (f"→ {pack._parent.id}" if pack._parent is not None
                    else (f"{kids} linked" if kids else ""))
            self.tree.insert("", "end", iid=pack.id, text=f"{pack.name}  ({pack.id})",
                             values=(pack.tier,
                                     "free" if pack.price == 0 else
                                     ("model" if pack.price is None else pack.price),
                                     len(pack.slots), link))
        if selected and self.tree.exists(selected):
            self.tree.selection_set(selected)

    def _on_select(self, _event):
        if self._suspend:
            return
        picked = self.tree.selection()
        if picked and (self.current is None or picked[0] != self.current.id):
            self.select_pack(picked[0])

    def select_pack(self, pack_id: str):
        pack = model.BY_ID.get(pack_id)
        if pack is None:
            return
        self.current = pack
        with self._quiet():
            # Move the highlight too. Tk delivers <<TreeviewSelect>> on the next
            # update, so leaving the old row selected lets that late event snap
            # the form back to the pack we just navigated away from.
            if self.tree.exists(pack_id) and self.tree.selection() != (pack_id,):
                self.tree.selection_set(pack_id)
            self.header.configure(text=f"{pack.name}")
            for _block, binder in self.binders:
                binder.load(pack)
            self.rebuild_slots()
            self.rebuild_transmutes()
        self.refresh_summaries()

    # --- the form ------------------------------------------------------

    def form_changed(self):
        if self._suspend or not self.current:
            return
        for _block, binder in self.binders:
            binder.save(self.current)
        for editor in self.slot_editors:
            editor.save()
        self.header.configure(text=self.current.name)
        self.refresh_summaries()
        self.refresh_list()

    def refresh_links(self):
        if not self.current:
            return
        parts = []
        if self.current._parent is not None:
            parts.append(f"LINKED to '{self.current._parent.id}' — its values flow "
                         "into this pack")
            self.unlink_button.pack(side="left", padx=(10, 0))
        else:
            self.unlink_button.forget()
        kids = self.children_of(self.current)
        if kids:
            parts.append(f"{len(kids)} linked pack(s) follow this one: "
                         + ", ".join(k.id for k in kids))
        self.link_label.configure(
            text="  ·  ".join(parts) or "standalone — no linked parent or children",
            fg=PALETTE["accent"] if parts else PALETTE["dim"])

    def unlink_pack(self):
        """Bake a linked pack into a standalone one: it keeps what it has now
        and stops following its parent."""
        if not self.current or self.current._parent is None:
            return
        self.form_changed()
        resolved = self.current.resolved()
        was = self.current._parent.id
        self.current._parent = None
        self.current._overrides = {}
        self.current._slot_mods = []
        self.current.slots = resolved.slots
        for name in model.Pack.__dataclass_fields__:
            if not name.startswith("_") and name != "id":
                setattr(self.current, name, getattr(resolved, name))
        self.select_pack(self.current.id)
        self.refresh_list()
        self.say(f"unlinked from '{was}' — it keeps what it had and stops following", "ok")

    def refresh_summaries(self):
        self.refresh_links()
        for block, _binder in self.binders:
            block.refresh()
        self.transmutes_block.refresh()
        for editor in self.slot_editors:
            editor.refresh_summaries()
        if self.current:
            self.slots_note.configure(
                text=f"{len(self.current.slots)} slot(s) — the player sees "
                     f"{sum(s.keep.count if s.keep.mode == 'PickOne' else 1 for s in self.current.slots)} card(s)")

    def rebuild_slots(self):
        with self._quiet():
            self._rebuild_slots()

    def _rebuild_slots(self):
        for child in self.slots_body.winfo_children():
            child.destroy()
        self.slot_editors = []
        if not self.current:
            return
        for index, slot in enumerate(self.current.slots):
            editor = SlotEditor(self.slots_body, self, slot, index)
            editor.pack(fill="x", pady=(4, 0))
            self.slot_editors.append(editor)

    def rebuild_transmutes(self):
        with self._quiet():
            self._rebuild_transmutes()

    def _rebuild_transmutes(self):
        for child in self.transmute_body.winfo_children():
            child.destroy()
        if not self.current:
            return
        pack_ids = [p.id for p in model.ALL_PACKS if p.id != self.current.id]
        for index, transmute in enumerate(list(self.current.transmute)):
            row = ttk.Frame(self.transmute_body)
            row.pack(fill="x", pady=2)
            ttk.Label(row, text="chance").pack(side="left")
            chance = ttk.Entry(row, width=7)
            chance.insert(0, str(transmute.chance))
            chance.pack(side="left", padx=(4, 10))
            ttk.Label(row, text="becomes").pack(side="left")
            target = SearchCombo(row, pack_ids, allow_blank=False, width=20)
            target.set(transmute.into if isinstance(transmute.into, str) else "")
            target.pack(side="left", padx=(4, 10))
            ttk.Button(row, text="Remove", width=8,
                       command=lambda i=index: self.remove_transmute(i)).pack(side="left")
            row.chance, row.target = chance, target
        ttk.Button(self.transmute_body, text="Add transmute",
                   command=self.add_transmute).pack(anchor="w", pady=(4, 0))

    def _collect_transmutes(self):
        if not self.current:
            return
        collected = []
        for row in self.transmute_body.winfo_children():
            if not hasattr(row, "chance"):
                continue
            try:
                chance = float(row.chance.get().strip())
            except ValueError:
                continue
            target = row.target.get()
            if target:
                collected.append(model.Transmute(chance, target))
        self.current.transmute = collected

    def add_transmute(self):
        if not self.current:
            return
        self._collect_transmutes()
        others = [p.id for p in model.ALL_PACKS if p.id != self.current.id]
        if not others:
            self.say("there is no other pack to transmute into", "warn")
            return
        self.current.transmute.append(model.Transmute(0.05, others[0]))
        self.rebuild_transmutes()
        self.refresh_summaries()

    def remove_transmute(self, index: int):
        self._collect_transmutes()
        if self.current and 0 <= index < len(self.current.transmute):
            del self.current.transmute[index]
        self.rebuild_transmutes()
        self.refresh_summaries()

    # --- slots ---------------------------------------------------------

    def add_slot(self):
        if not self.current:
            return
        self.form_changed()
        self.current.slots.append(model.Slot(hero_pool=True))
        self.rebuild_slots()
        self.refresh_summaries()
        self.refresh_list()

    def duplicate_slot(self, index: int):
        import copy
        self.form_changed()
        self.current.slots.insert(index + 1, copy.deepcopy(self.current.slots[index]))
        self.rebuild_slots()
        self.refresh_summaries()
        self.refresh_list()

    def delete_slot(self, index: int):
        if len(self.current.slots) <= 1:
            self.say("a pack needs at least one slot", "warn")
            return
        self.form_changed()
        del self.current.slots[index]
        self.rebuild_slots()
        self.refresh_summaries()
        self.refresh_list()

    def move_slot(self, index: int, delta: int):
        target = index + delta
        if not (0 <= target < len(self.current.slots)):
            return
        self.form_changed()
        slots = self.current.slots
        slots[index], slots[target] = slots[target], slots[index]
        self.rebuild_slots()
        self.refresh_summaries()

    # --- packs ---------------------------------------------------------

    def _unique_id(self, base: str) -> str:
        if base not in model.BY_ID:
            return base
        n = 2
        while f"{base}_{n}" in model.BY_ID:
            n += 1
        return f"{base}_{n}"

    def new_pack(self):
        """A new pack starts valid and sensible — four in-class cards at a fair
        price — so the form is never a wall of blanks to fill before anything works."""
        pack_id = self._unique_id("new_pack")
        model.Pack(
            id=pack_id,
            name="New Pack",
            description="",
            tier=model.STANDARD,
            art=pack_id,
            price=100,
            slots=model.Slot(hero_pool=True) * 4,
        )
        self.refresh_list()
        self.select_pack(pack_id)
        self.say(f"created '{pack_id}' — 4 in-class cards, 100 gold. Edit and save.", "ok")

    def duplicate_pack(self, linked: bool = False):
        """Two kinds of duplicate, and the difference matters.

        LINKED (derive) keeps reading the original, so changing the original's
        defaults changes this one too - that is how a family of packs stays in
        step. SEPARATE (copy) is a snapshot taken now and never looks back.
        """
        if not self.current:
            return
        self.form_changed()
        suffix = "_linked" if linked else "_copy"
        new_id = self._unique_id(self.current.id + suffix)
        label = " (linked)" if linked else " (copy)"
        parent_id = self.current.id
        if linked:
            self.current.derive(new_id, self.current.name + label)
        else:
            self.current.copy(new_id, self.current.name + label)
        self.refresh_list()
        self.select_pack(new_id)
        self.say(
            f"'{new_id}' LINKED to '{parent_id}' - editing '{parent_id}' changes it too"
            if linked else
            f"'{new_id}' is a separate snapshot of '{parent_id}'", "ok")

    def delete_pack(self):
        if not self.current:
            return
        if not messagebox.askyesno("Delete pack",
                                   f"Delete '{self.current.id}'?\n\n"
                                   "Anything that names this pack — a transmute target, a "
                                   "nested pack — will fail validation until you fix it."):
            return
        gone = self.current.id
        model.ALL_PACKS.remove(self.current)
        model.BY_ID.pop(gone, None)
        self.current = None
        self.refresh_list()
        if model.ALL_PACKS:
            self.select_pack(model.ALL_PACKS[0].id)
        self.say(f"deleted '{gone}' — not saved until you save", "warn")

    # --- saving --------------------------------------------------------

    def _gather(self):
        self.form_changed()
        self._collect_transmutes()

    def validate(self) -> bool:
        self._gather()
        try:
            packs = [p.resolved() for p in model.ALL_PACKS]
        except Exception as exc:
            self.say(f"cannot resolve packs: {exc}", "bad")
            return False
        problems = gen_packs.validate(packs)
        if problems:
            self.say(f"{len(problems)} problem(s): " + "; ".join(problems[:3]), "bad")
            messagebox.showerror("Pack problems", "\n".join(problems))
            return False
        self.say(f"all good — {len(packs)} pack(s), "
                 f"{sum(len(p.slots) for p in packs)} slot(s)", "ok")
        return True

    def save(self):
        if not self.validate():
            return
        try:
            message = writer.write_catalog(model.ALL_PACKS)
        except ValueError as exc:
            self.say(str(exc), "bad")
            messagebox.showerror("Not saved", str(exc))
            return

        result = subprocess.run([sys.executable, str(ROOT / "tools" / "gen_packs.py")],
                                capture_output=True, text=True, cwd=str(ROOT))
        if result.returncode != 0:
            self.say("catalog saved but generation failed — see the dialog", "bad")
            messagebox.showerror("Generation failed",
                                 (result.stderr or result.stdout).strip())
            return
        self.say(f"{message} · {result.stdout.strip()} · "
                 "Unity will recompile on its own.", "ok")


def main():
    PackStudio().mainloop()


if __name__ == "__main__":
    main()
