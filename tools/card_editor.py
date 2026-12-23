#!/usr/bin/env python3
"""Card Studio — a GUI for authoring cards and abilities.

    python tools/card_editor.py

Three tabs:

  Cards       every field of a card in its own section, with the gold each one
              spends shown beside it and the running COST vs BUDGET in the
              header. Drop an image on the art box to set the card's artwork;
              the same box holds its alternate arts and hero skins (skins.json).
  Abilities   the same treatment for abilities.json, led by a picker of the
              behaviours the engine can actually run, plus the costBase /
              costPerX / costRamp dials that price them.
  To implement  abilities that are authored but dead, mirrored into
              tools/PENDING_ABILITIES.md.

WHY THE ABILITY TAB LEADS WITH A BEHAVIOUR PICKER
    The engine never looks at an ability's name. It has ~30 hand-written call
    sites that ask for one specific (trigger, effect, target) triple at the
    moment it matters, so the triple IS the behaviour, and a triple nobody asks
    for loads cleanly and then does nothing with no error. carddata.scan_wired()
    reads the C# for every triple that has a call site, so the picker only offers
    combinations that work. Inventing a new one is still possible (Advanced) —
    it just gets flagged and written to the checklist.

WHAT IT DOESN'T DO
    No cardId renaming and no deleting: both leave a stale baked .asset behind
    that keeps loading as a ghost card. displayName is a plain field and can be
    changed whenever you like.

NOTHING IS LIVE UNTIL IMPORT ALL. The game reads the baked copies under
Assets/Resources, not these files, so every save here ends with the same
reminder: Cards > Pipeline > Import All, in Unity.

Costing is not duplicated here — tools/cost_check.py is imported and asked, so
the header always matches what the CLI reports.
"""
from __future__ import annotations

import sys
import tkinter as tk
from pathlib import Path
from tkinter import filedialog, messagebox, ttk

sys.path.insert(0, str(Path(__file__).resolve().parent))

import carddata as cd           # noqa: E402  (path has to be set first)
from packui import SearchCombo  # noqa: E402  (the same widget Pack Studio uses)
import cards as cards_cli       # noqa: E402
import cost_check               # noqa: E402

try:
    from tkinterdnd2 import DND_FILES, TkinterDnD
except ImportError:                                           # pragma: no cover
    sys.exit("Card Studio needs tkinterdnd2 for the art drop box:\n"
             "    pip install tkinterdnd2")

# ------------------------------------------------------- easily changeable
WINDOW = "1520x960"
LIST_WIDTH = 430            # the card/ability list pane
ART_PREVIEW = 230           # px
ART_BACKING = (38, 38, 46)  # the card body, which shows through see-through art
ART_DIMMED = 0.35           # brightness of the part of a picture the card crops off
OVER_BUDGET_PCT = 25        # same default as cost_check's threshold

PALETTE = {
    "bg": "#f3f4f6", "panel": "#ffffff", "line": "#d8dbe0",
    "text": "#1f2328", "dim": "#6b7280",
    "ok": "#1a7f37", "warn": "#b45309", "bad": "#b42318", "accent": "#3b5bdb",
    "gold": "#8a6d1f", "drop": "#eef1fb",
}

NEEDS_ART = "needs art"
ANY_HERO = "(any hero)"
DEFAULT_LAYOUT = "default"

MONO = ("Consolas", 9)
H1 = ("Segoe UI Semibold", 15)
H2 = ("Segoe UI Semibold", 10)
SMALL = ("Segoe UI", 8)


# =========================================================== small helpers
def to_int(value, default=0) -> int:
    try:
        return int(str(value).strip() or default)
    except (TypeError, ValueError):
        return default


def csv_list(text: str) -> list[str]:
    return [p.strip() for p in str(text).split(",") if p.strip()]


def to_fraction(value) -> float:
    """0..1, and the middle for anything that isn't a number."""
    try:
        return round(min(max(float(value), 0.0), 1.0), 2)
    except (TypeError, ValueError):
        return 0.5


def gold_text(amount) -> str:
    """Gold beside a field. Blank for zero so the form isn't a wall of '0'."""
    if not amount:
        return ""
    return f"{amount:+.0f}g".replace("+-", "-")


class Scroller(ttk.Frame):
    """A vertically scrolling frame — the card form is taller than any screen.

    The wheel is bound on enter/leave rather than globally, so scrolling over one
    tab never moves another.
    """

    def __init__(self, parent):
        super().__init__(parent)
        self.canvas = tk.Canvas(self, highlightthickness=0, bg=PALETTE["bg"])
        bar = ttk.Scrollbar(self, orient="vertical", command=self.canvas.yview)
        self.canvas.configure(yscrollcommand=bar.set)
        bar.pack(side="right", fill="y")
        self.canvas.pack(side="left", fill="both", expand=True)

        self.body = ttk.Frame(self.canvas, padding=(10, 8))
        self._window = self.canvas.create_window((0, 0), window=self.body, anchor="nw")
        self.body.bind("<Configure>",
                       lambda e: self.canvas.configure(scrollregion=self.canvas.bbox("all")))
        self.canvas.bind("<Configure>",
                         lambda e: self.canvas.itemconfigure(self._window, width=e.width))
        self.canvas.bind("<Enter>", lambda e: self.canvas.bind_all("<MouseWheel>", self._wheel))
        self.canvas.bind("<Leave>", lambda e: self.canvas.unbind_all("<MouseWheel>"))

    def _wheel(self, event):
        self.canvas.yview_scroll(-event.delta // 120, "units")


def section(parent, title) -> ttk.Frame:
    """One titled block of the form."""
    frame = ttk.LabelFrame(parent, text=title, padding=(10, 8))
    frame.pack(fill="x", pady=(0, 10))
    return frame


def grid_row(parent, row, label, widget, gold_label=None, hint=None):
    """label | widget | gold | hint — the shape every field in the form uses."""
    ttk.Label(parent, text=label).grid(row=row, column=0, sticky="w", padx=(0, 8), pady=2)
    widget.grid(row=row, column=1, sticky="w", pady=2)
    if gold_label is not None:
        gold_label.grid(row=row, column=2, sticky="w", padx=(10, 0))
    if hint:
        ttk.Label(parent, text=hint, foreground=PALETTE["dim"], font=SMALL) \
            .grid(row=row, column=3, sticky="w", padx=(10, 0))
    return row + 1


class CheckGroup(ttk.Frame):
    """A row of checkboxes over a fixed vocabulary (archetypes, heroes).

    Order-preserving on purpose: cards on disk list their archetypes in the order
    someone typed them (["Mage", "Colorless"]), and returning them in checkbox
    order instead would rewrite 22 card files for no reason the first time each
    was opened. Values already on the card keep their place; newly ticked ones
    are appended in vocabulary order.
    """

    def __init__(self, parent, values, on_change, columns=6):
        super().__init__(parent)
        self.vocabulary = list(values)
        self._loaded_order: list[str] = []
        self.vars = {}
        for i, value in enumerate(values):
            var = tk.BooleanVar(value=False)
            var.trace_add("write", lambda *_: on_change())
            ttk.Checkbutton(self, text=value, variable=var) \
                .grid(row=i // columns, column=i % columns, sticky="w", padx=(0, 10))
            self.vars[value] = var

    def get(self) -> list[str]:
        ticked = {k for k, v in self.vars.items() if v.get()}
        ordered = [v for v in self._loaded_order if v in ticked]
        ordered += [v for v in self.vocabulary if v in ticked and v not in ordered]
        return ordered

    def set(self, values):
        self._loaded_order = list(values or [])
        selected = set(self._loaded_order)
        for key, var in self.vars.items():
            var.set(key in selected)


# ============================================================== the Cards tab
class CardsTab(ttk.Frame):
    """Left: every card, with its cost/budget. Right: the one you picked."""

    def __init__(self, parent, app):
        super().__init__(parent)
        self.app = app
        self.card: dict | None = None
        self.loading = False          # suppress change events while populating
        self.dirty = False
        self.ability_rows: list[dict] = []
        self.skins: dict[str, dict] = {}   # this card's arts: art id -> its skins.json fields
        self.art_id = cd.BASE_ART     # the one on the form
        self.art_state = "missing"    # its picture: missing / placeholder / real
        self._art_source = None       # that picture, shrunk to the box
        self._art_image = None        # PhotoImage must outlive the function

        panes = ttk.PanedWindow(self, orient="horizontal")
        panes.pack(fill="both", expand=True)
        left = ttk.Frame(panes, padding=(8, 8))
        right = ttk.Frame(panes, padding=(0, 0))
        panes.add(left, weight=0)
        panes.add(right, weight=1)

        self._build_list(left)
        self._build_form(right)
        self.refresh_list()

    # ------------------------------------------------------------- the list
    def _build_list(self, parent):
        bar = ttk.Frame(parent)
        bar.pack(fill="x")
        ttk.Label(bar, text="Search").pack(side="left")
        self.search = tk.StringVar()
        self.search.trace_add("write", lambda *_: self.refresh_list())
        ttk.Entry(bar, textvariable=self.search, width=18).pack(side="left", padx=4)

        self.filter_type = tk.StringVar(value="all")
        SearchCombo(bar, ["all", "guy", "spell"], textvariable=self.filter_type,
                    allow_blank=False, width=7,
                    on_change=self.refresh_list).pack(side="left", padx=2)

        self.filter_rarity = tk.StringVar(value="all")
        SearchCombo(bar, ["all", *cd.RARITIES], textvariable=self.filter_rarity,
                    allow_blank=False, width=10,
                    on_change=self.refresh_list).pack(side="left", padx=2)

        self.filter_art = tk.StringVar(value="all")
        SearchCombo(bar, ["all", NEEDS_ART], textvariable=self.filter_art,
                    allow_blank=False, width=9,
                    on_change=self.refresh_list).pack(side="left", padx=2)

        columns = ("type", "energy", "rarity", "cost", "budget", "pct")
        self.tree = ttk.Treeview(parent, columns=columns, show="tree headings", height=28)
        self.tree.heading("#0", text="card")
        self.tree.column("#0", width=160, stretch=True)
        for key, title, width in (("type", "t", 42), ("energy", "E", 28),
                                  ("rarity", "rarity", 68), ("cost", "cost", 48),
                                  ("budget", "bud", 48), ("pct", "%", 48)):
            self.tree.heading(key, text=title)
            self.tree.column(key, width=width, anchor="e", stretch=False)
        self.tree.column("type", anchor="w")
        self.tree.column("rarity", anchor="w")
        self.tree.pack(fill="both", expand=True, pady=(6, 6))
        self.tree.bind("<<TreeviewSelect>>", self._on_select)
        self.tree.tag_configure("over", foreground=PALETTE["bad"])
        self.tree.tag_configure("under", foreground=PALETTE["accent"])
        self.tree.tag_configure("token", foreground=PALETTE["dim"])

        buttons = ttk.Frame(parent)
        buttons.pack(fill="x")
        ttk.Button(buttons, text="New guy", command=lambda: self._new("guy")).pack(side="left")
        ttk.Button(buttons, text="New spell", command=lambda: self._new("spell")).pack(side="left", padx=4)
        ttk.Button(buttons, text="Duplicate", command=self._duplicate).pack(side="left")
        self.count_label = ttk.Label(parent, text="", foreground=PALETTE["dim"], font=SMALL)
        self.count_label.pack(fill="x", pady=(4, 0))

    def refresh_list(self, select: str | None = None):
        keep = select or self.selected_id()
        self.tree.delete(*self.tree.get_children())
        needle = self.search.get().strip().lower()
        shown = 0
        for card in cd.all_cards():
            if self.filter_type.get() != "all" and card.get("type") != self.filter_type.get():
                continue
            if self.filter_rarity.get() != "all" and card.get("rarity") != self.filter_rarity.get():
                continue
            if needle and needle not in card["cardId"].lower() \
                    and needle not in card.get("displayName", "").lower():
                continue
            if self.filter_art.get() == NEEDS_ART and cd.art_status(card["cardId"]) == "real":
                continue
            result = self.app.evaluate(card)
            tags = []
            if cd.TOKEN_TAG in (card.get("tags") or []):
                tags.append("token")
            elif result.pct > OVER_BUDGET_PCT:
                tags.append("over")
            elif result.pct < -OVER_BUDGET_PCT:
                tags.append("under")
            self.tree.insert("", "end", iid=card["cardId"], text=card["cardId"],
                             values=(card.get("type", "?")[0], card.get("energyCost", 0),
                                     card.get("rarity", ""), result.cost, result.budget,
                                     f"{result.pct:+.0f}%"),
                             tags=tags)
            shown += 1
        self.count_label.config(text=f"{shown} card(s)")
        if keep and self.tree.exists(keep):
            self.tree.selection_set(keep)
            self.tree.see(keep)

    def selected_id(self) -> str | None:
        picked = self.tree.selection()
        return picked[0] if picked else None

    def _on_select(self, _event=None):
        card_id = self.selected_id()
        if not card_id or (self.card and card_id == self.card.get("cardId")):
            return
        if not self._confirm_discard():
            self.tree.selection_set(self.card["cardId"])
            return
        self.load(cd.load_card(card_id))

    def _confirm_discard(self) -> bool:
        if not self.dirty:
            return True
        return messagebox.askyesno(
            "Unsaved changes",
            f"{self.card.get('displayName')} has unsaved changes. Discard them?",
            parent=self)

    # ------------------------------------------------------------- the form
    def _build_form(self, parent):
        header = ttk.Frame(parent, padding=(12, 10, 12, 6))
        header.pack(fill="x")
        self.title_label = ttk.Label(header, text="No card selected", font=H1)
        self.title_label.pack(side="left")
        ttk.Button(header, text="Revert", command=self._revert).pack(side="right")
        self.save_button = ttk.Button(header, text="Save  (Ctrl+S)", command=self.save)
        self.save_button.pack(side="right", padx=6)

        # The costing readout — the thing you watch while editing.
        self.cost_bar = tk.Frame(parent, bg=PALETTE["panel"],
                                 highlightbackground=PALETTE["line"], highlightthickness=1)
        self.cost_bar.pack(fill="x", padx=12)
        self.cost_label = tk.Label(self.cost_bar, text="", font=("Segoe UI Semibold", 13),
                                   bg=PALETTE["panel"], anchor="w")
        self.cost_label.pack(side="left", padx=10, pady=6)
        self.verdict_label = tk.Label(self.cost_bar, text="", font=H2, bg=PALETTE["panel"])
        self.verdict_label.pack(side="left", padx=6)
        self.budget_note = tk.Label(self.cost_bar, text="", font=SMALL, bg=PALETTE["panel"],
                                    fg=PALETTE["dim"])
        self.budget_note.pack(side="right", padx=10)

        self.scroll = Scroller(parent)
        self.scroll.pack(fill="both", expand=True, padx=4, pady=(8, 4))
        body = self.scroll.body

        self.vars: dict[str, tk.Variable] = {}
        self.gold: dict[str, ttk.Label] = {}
        self._build_identity(body)
        self._build_costs(body)
        self._build_classes(body)
        self._build_stats(body)
        self._build_abilities(body)
        self._build_spell(body)
        self._build_conjure(body)
        self._build_art(body)
        self._build_problems(body)

    def _var(self, name, value="", kind=tk.StringVar):
        var = kind(value=value)
        var.trace_add("write", lambda *_: self.changed())
        self.vars[name] = var
        return var

    def _gold(self, parent, name):
        label = ttk.Label(parent, text="", foreground=PALETTE["gold"], font=MONO, width=8)
        self.gold[name] = label
        return label

    def _spin(self, parent, name, to=99, from_=0, width=5):
        var = self._var(name, "0")
        return ttk.Spinbox(parent, textvariable=var, from_=from_, to=to, width=width)

    def _build_identity(self, body):
        frame = section(body, "Identity")
        row = 0
        self.id_label = ttk.Label(frame, text="", font=MONO)
        row = grid_row(frame, row, "Card id", self.id_label,
                       hint="fixed once created — it names the file and the baked asset")
        row = grid_row(frame, row, "Name",
                       ttk.Entry(frame, textvariable=self._var("displayName"), width=34))
        self.type_box = SearchCombo(frame, cd.CARD_TYPES, textvariable=self._var("type"),
                                    allow_blank=False, width=10,
                                    on_change=self._on_type_change)
        row = grid_row(frame, row, "Type", self.type_box)
        row = grid_row(frame, row, "Rarity",
                       SearchCombo(frame, cd.RARITIES, textvariable=self._var("rarity"),
                                   allow_blank=False, width=12),
                       hint="multiplies the budget: 1.0 / 1.5 / 2.0 / 2.5 / 3.0")
        ttk.Label(frame, text="Description").grid(row=row, column=0, sticky="nw", pady=2)
        self.description = tk.Text(frame, height=3, width=60, wrap="word", font=("Segoe UI", 9))
        self.description.grid(row=row, column=1, columnspan=3, sticky="we", pady=2)
        self.description.bind("<KeyRelease>", lambda e: self.changed())
        ttk.Label(frame, text="Abilities print themselves on the card. Only write what they don't say; "
                              "flavor text goes in the Artwork section.",
                  foreground=PALETTE["dim"], font=SMALL) \
            .grid(row=row + 1, column=1, columnspan=3, sticky="w")

    def _build_costs(self, body):
        frame = section(body, "Costs")
        row = 0
        row = grid_row(frame, row, "Energy", self._spin(frame, "energyCost", to=12),
                       hint="drives the budget: value(energy+1)")

        gold_row = ttk.Frame(frame)
        self.vars["goldCost"] = tk.StringVar(value="0")
        self.vars["goldCost"].trace_add("write", lambda *_: self.changed())
        ttk.Spinbox(gold_row, textvariable=self.vars["goldCost"], from_=0, to=9999,
                    width=7, increment=5).pack(side="left")
        self.sync_gold = tk.BooleanVar(value=True)
        self.sync_gold.trace_add("write", lambda *_: self.changed())
        ttk.Checkbutton(gold_row, text="keep equal to cost", variable=self.sync_gold) \
            .pack(side="left", padx=8)
        row = grid_row(frame, row, "Shop price", gold_row,
                       hint="the shop charges a card's COST, not its budget")

        self.bounty_row = ttk.Frame(frame)
        self.vars["killRewardGold"] = tk.StringVar(value="0")
        self.vars["killRewardGold"].trace_add("write", lambda *_: self.changed())
        ttk.Spinbox(self.bounty_row, textvariable=self.vars["killRewardGold"], from_=0,
                    to=9999, width=7, increment=5).pack(side="left")
        self.sync_bounty = tk.BooleanVar(value=True)
        self.sync_bounty.trace_add("write", lambda *_: self.changed())
        ttk.Checkbutton(self.bounty_row, text="keep at suggested", variable=self.sync_bounty) \
            .pack(side="left", padx=8)
        self.bounty_hint = ttk.Label(self.bounty_row, text="", foreground=PALETTE["dim"],
                                     font=SMALL)
        self.bounty_hint.pack(side="left", padx=4)
        self.bounty_label = ttk.Label(frame, text="Kill bounty")
        self.bounty_label.grid(row=row, column=0, sticky="w", pady=2)
        self.bounty_row.grid(row=row, column=1, columnspan=3, sticky="w", pady=2)

    def _build_classes(self, body):
        frame = section(body, "Who can get it")
        self.archetypes = CheckGroup(frame, cd.ARCHETYPES, self.changed)
        row = grid_row(frame, 0, "Archetypes", self.archetypes,
                       hint="no real class (or Colorless only) = offered to every hero")

        # Two classes mean two completely different things depending on this, and
        # the difference is invisible until you play — so it sits right under the
        # ticks, with the answer spelled out below it.
        match = ttk.Frame(frame)
        self.vars["archetypeMatch"] = tk.StringVar(value="All")
        self.vars["archetypeMatch"].trace_add("write", lambda *_: self.changed())
        for value, text in (("All", "needs ALL of them"), ("Any", "needs ANY one")):
            ttk.Radiobutton(match, text=text, value=value,
                            variable=self.vars["archetypeMatch"]).pack(side="left", padx=(0, 10))
        row = grid_row(frame, row, "A hero", match,
                       hint="only matters with 2+ classes ticked")
        self.pool_preview = ttk.Label(frame, text="", wraplength=760, justify="left",
                                      font=SMALL)
        self.pool_preview.grid(row=row, column=0, columnspan=4, sticky="w", pady=(0, 6))
        row += 1

        hero_ids = [h["heroId"] for h in cd.load_heroes()]
        self.heroes = CheckGroup(frame, hero_ids, self.changed)
        row = grid_row(frame, row, "Signed to", self.heroes,
                       hint="EXCLUSIVE and it wins: tick several to share one card between "
                            "those heroes, with or without any class above")
        row = grid_row(frame, row, "Tribes",
                       ttk.Entry(frame, textvariable=self._var("tribes"), width=34),
                       hint="comma separated, e.g. aquatic, dragon")
        tag_row = ttk.Frame(frame)
        ttk.Entry(tag_row, textvariable=self._var("tags"), width=28).pack(side="left")
        self.token_var = tk.BooleanVar(value=False)
        self.token_var.trace_add("write", lambda *_: self._toggle_token())
        ttk.Checkbutton(tag_row, text="token", variable=self.token_var).pack(side="left", padx=8)
        grid_row(frame, row, "Tags", tag_row,
                 hint="token = never offered, drafted, conjured or dealt")

    def _build_stats(self, body):
        self.stats_frame = section(body, "Stats")
        frame = self.stats_frame
        row = grid_row(frame, 0, "Attack", self._spin(frame, "baseAttack", to=40),
                       self._gold(frame, "baseAttack"),
                       hint="worth double health: combat is simultaneous, so attack always pays out once")
        row = grid_row(frame, row, "Health", self._spin(frame, "baseHealth", to=40),
                       self._gold(frame, "baseHealth"))
        self.surcharge_label = ttk.Label(frame, text="", foreground=PALETTE["dim"], font=SMALL)
        self.surcharge_label.grid(row=row, column=0, columnspan=4, sticky="w", pady=(4, 0))

    def _build_abilities(self, body):
        self.abilities_frame = section(body, "Abilities")
        self.ability_host = ttk.Frame(self.abilities_frame)
        self.ability_host.pack(fill="x")
        bar = ttk.Frame(self.abilities_frame)
        bar.pack(fill="x", pady=(6, 0))
        ttk.Button(bar, text="+ Add ability", command=self._add_ability_row).pack(side="left")
        ttk.Label(bar, text="X is the magnitude the engine multiplies by",
                  foreground=PALETTE["dim"], font=SMALL).pack(side="left", padx=10)

    def _build_spell(self, body):
        self.spell_frame = section(body, "Spell effects")
        frame = self.spell_frame
        row = grid_row(frame, 0, "Target",
                       SearchCombo(frame, cd.SPELL_TARGETS,
                                   textvariable=self._var("spellTarget"),
                                   allow_blank=False, width=14),
                       hint="KNOWN GAP: targeting isn't priced, so face damage costs the same")
        for name, label in (("damageAmount", "Damage"), ("healAmount", "Heal"),
                            ("buffAttack", "Buff attack"), ("buffHealth", "Buff health"),
                            ("drawCount", "Draw"), ("tutorCount", "Tutor"),
                            ("lifeCost", "Life cost")):
            hint = "paid on cast, like Blood Price — a drawback, so it's subtracted" \
                if name == "lifeCost" else None
            row = grid_row(frame, row, label, self._spin(frame, name, to=20),
                           self._gold(frame, name), hint=hint)
        row = grid_row(frame, row, "Sacrifice", self._spin(frame, "sacrifice", to=1),
                       self._gold(frame, "sacrifice"),
                       hint="1 = the caster also kills one of their own guys — a drawback, "
                            "so it's subtracted")
        row = grid_row(frame, row, "Destroy", self._spin(frame, "destroy", to=1),
                       self._gold(frame, "destroy"),
                       hint="1 = destroy the target guy outright (ignores armour, dodge, health)")
        row = grid_row(frame, row, "…if stats below", self._spin(frame, "destroyStatLimit", to=20),
                       self._gold(frame, "destroyStatLimit"),
                       hint="0 = any guy; N = only a guy whose attack + health is below N")

        grant = ttk.Frame(frame)
        self.grant_box = SearchCombo(grant, [""], textvariable=self._var("grantAbilityId"),
                                     allow_blank=False, width=22)
        self.grant_box.pack(side="left")
        ttk.Label(grant, text=" X ").pack(side="left")
        ttk.Spinbox(grant, textvariable=self._var("grantAbilityX"), from_=0, to=20,
                    width=4).pack(side="left")
        row = grid_row(frame, row, "Grants", grant, self._gold(frame, "grantAbilityId"),
                       hint="gives the target guy a keyword")

        self.summon_box = SearchCombo(frame, [""],
                                      textvariable=self._var("summonEachLaneCardId"),
                                      allow_blank=False, width=22)
        row = grid_row(frame, row, "Into each lane", self.summon_box,
                       self._gold(frame, "summonEachLaneCardId"),
                       hint="puts one copy into each of your lanes with an empty slot — "
                            "one flat price, whichever guy it is")

        enemy = ttk.Frame(frame)
        self.enemy_deck_box = SearchCombo(enemy, [""],
                                          textvariable=self._var("enemyDeckCardId"),
                                          allow_blank=False, width=22)
        self.enemy_deck_box.pack(side="left")
        ttk.Label(enemy, text=" x ").pack(side="left")
        ttk.Spinbox(enemy, textvariable=self._var("enemyDeckCardCount"), from_=0, to=20,
                    width=4).pack(side="left")
        grid_row(frame, row, "Into enemy deck", enemy,
                 hint="shuffles copies into the opponent's deck (Overfill)")

    def _build_conjure(self, body):
        """Conjure = spawn cards INTO YOUR HAND out of the card catalog.

        The filters are the confusing part, so the section is built to answer the
        only question that matters — "what would this actually pull?" — with a
        live count and examples. Everything below the count is hidden until the
        count is non-zero, because for 49 of 51 cards this section is noise.
        """
        frame = self.conjure_frame = section(
            body, "Conjure — spawn brand-new cards into your hand when this is played")
        row = grid_row(frame, 0, "How many", self._spin(frame, "conjure.count", to=10),
                       self._gold(frame, "conjure"),
                       hint="0 = this card doesn't conjure at all")

        self.conjure_body = ttk.Frame(frame)
        self.conjure_body.grid(row=row, column=0, columnspan=4, sticky="we", pady=(6, 0))
        inner = self.conjure_body
        ttk.Label(inner, text="Conjured cards are created fresh from the catalog — never drawn "
                              "from your deck and never returned to it. The filters below narrow "
                              "WHICH cards it can pull; leave them alone and it can pull anything.",
                  foreground=PALETTE["dim"], font=SMALL, wraplength=800, justify="left") \
            .grid(row=0, column=0, columnspan=4, sticky="w", pady=(0, 6))

        row = grid_row(inner, 1, "Pull only",
                       SearchCombo(inner, cd.CONJURE_KINDS,
                                   textvariable=self._var("conjure.kind"),
                                   allow_blank=False, width=10),
                       hint="Any = guys and spells both")
        rarity = ttk.Frame(inner)
        SearchCombo(rarity, cd.CONJURE_RARITY_FILTERS,
                    textvariable=self._var("conjure.rarityFilter"),
                    allow_blank=False, width=10).pack(side="left")
        self.conjure_rarity_box = SearchCombo(rarity, cd.RARITIES,
                                              textvariable=self._var("conjure.rarity"),
                                              allow_blank=False, width=11)
        self.conjure_rarity_box.pack(side="left", padx=4)
        row = grid_row(inner, row, "Rarity", rarity,
                       hint="the rarity on the right is ignored while this says Any")
        self.conjure_archetypes = CheckGroup(inner, cd.ARCHETYPES, self.changed)
        row = grid_row(inner, row, "Any of these classes", self.conjure_archetypes,
                       hint="none ticked = any class")
        self.conjure_any_hero = tk.BooleanVar(value=False)
        self.conjure_any_hero.trace_add("write", lambda *_: self.changed())
        row = grid_row(inner, row, "Whose cards",
                       ttk.Checkbutton(inner, text="anyone's — ignore the opener's hero pool",
                                       variable=self.conjure_any_hero),
                       hint="off (the usual) = only cards that player could be offered anyway")
        row = grid_row(inner, row, "All of these tags",
                       ttk.Entry(inner, textvariable=self._var("conjure.requiredTags"), width=28),
                       hint="matched against the card's tribes AND tags")
        energy = ttk.Frame(inner)
        self.conjure_energy_filter = tk.BooleanVar(value=False)
        self.conjure_energy_filter.trace_add("write", lambda *_: self.changed())
        ttk.Checkbutton(energy, text="only between", variable=self.conjure_energy_filter) \
            .pack(side="left")
        ttk.Spinbox(energy, textvariable=self._var("conjure.minEnergyCost"), from_=0, to=12,
                    width=4).pack(side="left", padx=4)
        ttk.Label(energy, text="and").pack(side="left")
        ttk.Spinbox(energy, textvariable=self._var("conjure.maxEnergyCost"), from_=0, to=12,
                    width=4).pack(side="left", padx=4)
        ttk.Label(energy, text="energy").pack(side="left")
        row = grid_row(inner, row, "Energy cost", energy)

        bonus = ttk.Frame(inner)
        for name, suffix in (("conjure.costReduction", "less energy    "),
                             ("conjure.attackBonus", "attack    "),
                             ("conjure.healthBonus", "health")):
            ttk.Spinbox(bonus, textvariable=self._var(name), from_=0, to=20,
                        width=4).pack(side="left", padx=(0, 3))
            ttk.Label(bonus, text=suffix).pack(side="left")
        row = grid_row(inner, row, "Then give each", bonus,
                       hint="KNOWN GAP: these aren't priced, so a buffed conjure reads cheap")

        self.conjure_preview = ttk.Label(inner, text="", wraplength=800, justify="left",
                                         font=SMALL)
        self.conjure_preview.grid(row=row, column=0, columnspan=4, sticky="w", pady=(8, 0))

    def _build_art(self, body):
        """One art at a time: pick it at the top, everything under it is about that
        one. "base" is the normal art; every other one is an alternate or a hero's."""
        frame = self.art_frame = section(body, "Artwork")
        self.art_box = tk.Canvas(frame, width=ART_PREVIEW, height=ART_PREVIEW, bg=PALETTE["drop"],
                                 highlightthickness=1, highlightbackground=PALETTE["line"],
                                 cursor="crosshair")
        self.art_box.grid(row=0, column=0, sticky="n", padx=(0, 14))
        self.art_box.drop_target_register(DND_FILES)
        self.art_box.dnd_bind("<<Drop>>", self._on_drop_art)
        self.art_box.bind("<Button-1>", self._on_art_click)
        self.art_box.bind("<B1-Motion>", self._on_art_click)

        side = ttk.Frame(frame)
        side.grid(row=0, column=1, sticky="nw")
        self.layouts = cd.layout_windows()

        which = ttk.Frame(side)
        self.art_picker_var = tk.StringVar(value=cd.BASE_ART)   # picking an art isn't an edit
        self.art_picker = SearchCombo(which, [cd.BASE_ART], textvariable=self.art_picker_var,
                                      allow_blank=False, width=18, on_change=self._on_pick_art)
        self.art_picker.pack(side="left")
        ttk.Button(which, text="New art…", command=self._new_art).pack(side="left", padx=6)
        row = grid_row(side, 0, "Art", which,
                       hint="base = the normal one")

        source = ttk.Frame(side)
        for text, command in (("Choose image…", self._choose_art), ("Paste", self._paste_art),
                              ("Generate placeholder", self._placeholder_art)):
            ttk.Button(source, text=text, command=command).pack(side="left", padx=(0, 6))
        row = grid_row(side, row, "Picture", source)

        hero = SearchCombo(side, [ANY_HERO, *(h["heroId"] for h in cd.load_heroes())],
                           textvariable=self._var("skin.hero"), allow_blank=False, width=18)
        row = grid_row(side, row, "Hero", hero,
                       hint="that hero ALWAYS sees this version of the card")
        row = grid_row(side, row, "Name",
                       ttk.Entry(side, textvariable=self._var("skin.name"), width=30),
                       hint="blank = the card's own name")
        row = grid_row(side, row, "Flavor text",
                       ttk.Entry(side, textvariable=self._var("skin.flavor"), width=42),
                       hint="in italics under the card's rules")
        layout = SearchCombo(side, list(self.layouts), textvariable=self._var("skin.layout"),
                             allow_blank=False, width=18)
        row = grid_row(side, row, "Layout", layout, hint="how much of the card the picture covers")
        self.hidden_parts = CheckGroup(side, cd.HIDEABLE, self.changed)
        row = grid_row(side, row, "Don't print", self.hidden_parts,
                       hint="painted into the picture, or not wanted")

        focus = ttk.Frame(side)
        for axis in ("focusX", "focusY"):
            ttk.Spinbox(focus, textvariable=self._var(f"skin.{axis}"), from_=0, to=1,
                        increment=0.05, width=5).pack(side="left", padx=(0, 6))
        ttk.Button(focus, text="Centre", command=lambda: self._set_focus(0.5, 0.5)).pack(side="left")
        row = grid_row(side, row, "Keep in view", focus,
                       hint="across, down — or just click the picture")

        self.art_note = ttk.Label(side, text="", foreground=PALETTE["dim"], font=SMALL,
                                  wraplength=620, justify="left")
        self.art_note.grid(row=row, column=0, columnspan=4, sticky="w", pady=(6, 0))

    def _build_problems(self, body):
        self.problems_frame = section(body, "Checks")
        self.problems_label = ttk.Label(self.problems_frame, text="", justify="left",
                                        wraplength=760)
        self.problems_label.pack(fill="x", anchor="w")

    # ------------------------------------------------------- load / collect
    def load(self, card: dict, fresh: bool = False):
        """`fresh` = this card was just created, so start it priced off the model.

        An existing card is only auto-priced if its numbers already match what the
        model says — otherwise a hand-set price is yours to keep. That matters:
        Clutter and the test cards are deliberately worth 0 gold and 0 bounty, and
        a "0 means unpriced" shortcut would quietly reprice them on first open.
        """
        self.loading = True
        self.card = card
        card_id = card["cardId"]
        self.title_label.config(text=card.get("displayName") or card_id)
        self.id_label.config(text=card_id)
        self.vars["displayName"].set(card.get("displayName", ""))
        self.vars["type"].set(card.get("type", "guy"))
        self.vars["rarity"].set(card.get("rarity", "Common"))
        self.description.delete("1.0", "end")
        self.description.insert("1.0", card.get("description", ""))
        self.vars["energyCost"].set(str(card.get("energyCost", 0)))
        self.vars["goldCost"].set(str(card.get("goldCost", 0)))
        self.vars["killRewardGold"].set(str(card.get("killRewardGold", 0)))
        self.archetypes.set(card.get("archetypes"))
        self.vars["archetypeMatch"].set(card.get("archetypeMatch", "All"))
        self.heroes.set(card.get("heroes"))
        self.vars["tribes"].set(", ".join(card.get("tribes") or []))
        self.vars["tags"].set(", ".join(card.get("tags") or []))
        self.token_var.set(cd.TOKEN_TAG in (card.get("tags") or []))
        self.vars["baseAttack"].set(str(card.get("baseAttack", 0)))
        self.vars["baseHealth"].set(str(card.get("baseHealth", 1)))
        self.vars["spellTarget"].set(card.get("spellTarget", "None"))
        for name in ("damageAmount", "healAmount", "buffAttack", "buffHealth",
                     "drawCount", "tutorCount", "lifeCost", "sacrifice", "destroy",
                     "destroyStatLimit", "enemyDeckCardCount", "grantAbilityX"):
            self.vars[name].set(str(card.get(name, 0)))
        self.vars["grantAbilityId"].set(card.get("grantAbilityId", ""))
        self.vars["summonEachLaneCardId"].set(card.get("summonEachLaneCardId", ""))
        self.vars["enemyDeckCardId"].set(card.get("enemyDeckCardId", ""))

        conjure = card.get("conjure") or {}
        for key, default in cd.CONJURE_DEFAULTS.items():
            if key in ("archetypes", "requiredTags", "filterByEnergyCost", "anyHero"):
                continue
            self.vars[f"conjure.{key}"].set(str(conjure.get(key, default)))
        self.conjure_archetypes.set(conjure.get("archetypes"))
        self.vars["conjure.requiredTags"].set(", ".join(conjure.get("requiredTags") or []))
        self.conjure_energy_filter.set(bool(conjure.get("filterByEnergyCost")))
        self.conjure_any_hero.set(bool(conjure.get("anyHero")))

        self._load_ability_rows(card.get("abilities") or [])
        self._refresh_pickers()

        self.skins = cd.skins_of(card_id)
        self._list_arts()
        self._show_art(cd.BASE_ART)

        # A card already priced off the model stays synced; one priced by hand
        # keeps its hand-set number until you tick the box.
        result = self.app.evaluate(card)
        self.sync_gold.set(fresh or card.get("goldCost", 0) == result.cost)
        self.sync_bounty.set(card.get("type") == "guy" and
                             (fresh or card.get("killRewardGold", 0) == self.app.bounty(result)))

        self.loading = False
        self.dirty = False
        self._apply_type_visibility()
        self.recost()

    def collect(self) -> dict:
        """The form, read back as a card dict."""
        card_type = self.vars["type"].get()
        card = {
            "cardId": self.id_label.cget("text"),
            "type": card_type,
            "displayName": self.vars["displayName"].get().strip(),
            "energyCost": to_int(self.vars["energyCost"].get()),
            "goldCost": to_int(self.vars["goldCost"].get()),
            "description": self.description.get("1.0", "end").strip(),
            "rarity": self.vars["rarity"].get(),
            "heroes": self.heroes.get(),
            "archetypes": self.archetypes.get(),
            "archetypeMatch": self.vars["archetypeMatch"].get(),
            "tribes": csv_list(self.vars["tribes"].get()),
            "tags": csv_list(self.vars["tags"].get()),
        }
        if card_type == "guy":
            card.update({
                "baseAttack": to_int(self.vars["baseAttack"].get()),
                "baseHealth": to_int(self.vars["baseHealth"].get()),
                "abilities": self._collect_abilities(),
                "killRewardGold": to_int(self.vars["killRewardGold"].get()),
            })
        else:
            card["spellTarget"] = self.vars["spellTarget"].get()
            for name in ("damageAmount", "healAmount", "buffAttack", "buffHealth",
                         "drawCount", "tutorCount", "lifeCost", "sacrifice", "destroy",
                         "destroyStatLimit", "enemyDeckCardCount"):
                card[name] = to_int(self.vars[name].get())
            card["grantAbilityId"] = self.vars["grantAbilityId"].get()
            card["grantAbilityX"] = to_int(self.vars["grantAbilityX"].get(), 1)
            card["summonEachLaneCardId"] = self.vars["summonEachLaneCardId"].get()
            card["enemyDeckCardId"] = self.vars["enemyDeckCardId"].get()

        conjure = {"count": to_int(self.vars["conjure.count"].get())}
        if conjure["count"]:
            conjure.update({
                "kind": self.vars["conjure.kind"].get(),
                "rarityFilter": self.vars["conjure.rarityFilter"].get(),
                "rarity": self.vars["conjure.rarity"].get(),
                "archetypes": self.conjure_archetypes.get(),
                "requiredTags": csv_list(self.vars["conjure.requiredTags"].get()),
                "anyHero": bool(self.conjure_any_hero.get()),
                "filterByEnergyCost": bool(self.conjure_energy_filter.get()),
                "minEnergyCost": to_int(self.vars["conjure.minEnergyCost"].get()),
                "maxEnergyCost": to_int(self.vars["conjure.maxEnergyCost"].get()),
                "costReduction": to_int(self.vars["conjure.costReduction"].get()),
                "attackBonus": to_int(self.vars["conjure.attackBonus"].get()),
                "healthBonus": to_int(self.vars["conjure.healthBonus"].get()),
            })
        card["conjure"] = conjure
        return card

    # --------------------------------------------------------- ability rows
    def _load_ability_rows(self, refs):
        for row in self.ability_rows:
            row["frame"].destroy()
        self.ability_rows = []
        for ref in refs:
            self._add_ability_row(ref.get("id"), ref.get("x", 1), silent=True)

    def _add_ability_row(self, ability_id=None, x=1, silent=False):
        frame = ttk.Frame(self.ability_host)
        frame.pack(fill="x", pady=2)
        row = {"frame": frame}

        id_var = tk.StringVar(value=ability_id or "")
        box = SearchCombo(frame, self.app.ability_ids(), textvariable=id_var,
                          allow_blank=False, width=22)
        row["box"] = box
        box.pack(side="left")
        ttk.Label(frame, text=" X ").pack(side="left")
        x_var = tk.StringVar(value=str(x))
        ttk.Spinbox(frame, textvariable=x_var, from_=0, to=99, width=4).pack(side="left")
        gold = ttk.Label(frame, text="", foreground=PALETTE["gold"], font=MONO, width=8)
        gold.pack(side="left", padx=6)
        ttk.Button(frame, text="✕", width=3,
                   command=lambda: self._remove_ability_row(row)).pack(side="right")
        detail = ttk.Label(frame, text="", foreground=PALETTE["dim"], font=SMALL,
                           wraplength=430, justify="left")
        detail.pack(side="left", fill="x", expand=True, padx=(6, 0))

        row.update({"id": id_var, "x": x_var, "gold": gold, "detail": detail})
        id_var.trace_add("write", lambda *_: self.changed())
        x_var.trace_add("write", lambda *_: self.changed())
        self.ability_rows.append(row)
        if not silent:
            self.changed()

    def _remove_ability_row(self, row):
        row["frame"].destroy()
        self.ability_rows.remove(row)
        self.changed()

    def _collect_abilities(self):
        out = []
        for row in self.ability_rows:
            ability_id = row["id"].get().strip()
            if ability_id:
                out.append({"id": ability_id, "x": to_int(row["x"].get(), 1)})
        return out

    # ------------------------------------------------------------- reacting
    def changed(self, *_):
        if self.loading:
            return
        self.dirty = True
        if self.card and self._read_skin():
            self._draw_art()
        self.recost()

    def _on_type_change(self, _event=None):
        if self.loading or not self.card:
            return
        new_type = self.vars["type"].get()
        if new_type == self.card.get("type"):
            return
        lost = "its stats and abilities" if new_type == "spell" else "its spell effects"
        if not messagebox.askyesno("Change card type",
                                   f"Turning this into a {new_type} drops {lost} when saved.\n"
                                   "Continue?", parent=self):
            self.vars["type"].set(self.card.get("type"))
            return
        self._apply_type_visibility()
        self.changed()

    def _apply_type_visibility(self):
        """Show the sections this card type has, in the intended order.

        Everything from Stats down is re-packed rather than just hidden: `before=`
        can only reference a widget that is currently packed, and the frame a
        section should sit before is exactly the one that might be hidden.
        """
        is_guy = self.vars["type"].get() == "guy"
        tail = [self.stats_frame, self.abilities_frame] if is_guy else [self.spell_frame]
        tail += [self.conjure_frame, self.art_frame, self.problems_frame]
        for frame in (self.stats_frame, self.abilities_frame, self.spell_frame,
                      self.conjure_frame, self.art_frame, self.problems_frame):
            frame.pack_forget()
        for frame in tail:
            frame.pack(fill="x", pady=(0, 10))
        state = "normal" if is_guy else "disabled"
        for child in self.bounty_row.winfo_children():
            try:
                child.configure(state=state)
            except tk.TclError:
                pass
        self.bounty_label.config(foreground=PALETTE["text"] if is_guy else PALETTE["dim"])

    def _toggle_token(self):
        tags = csv_list(self.vars["tags"].get())
        has = cd.TOKEN_TAG in tags
        want = self.token_var.get()
        if has == want:
            return
        if want:
            tags.append(cd.TOKEN_TAG)
        else:
            tags = [t for t in tags if t != cd.TOKEN_TAG]
        self.vars["tags"].set(", ".join(tags))

    def _refresh_pickers(self):
        """Dropdowns whose contents come from other files."""
        self.grant_box.set_values(["", *self.app.ability_ids()])
        self.summon_box.set_values(["", *(c["cardId"] for c in cd.all_cards()
                                          if c.get("type") == "guy")])
        self.enemy_deck_box.set_values(["", *cd.card_ids()])
        for row in self.ability_rows:
            row["box"].set_values(self.app.ability_ids())

    # --------------------------------------------------------------- costing
    def recost(self):
        if not self.card:
            return
        card = self.collect()
        result = self.app.evaluate(card)

        if self.sync_gold.get() and to_int(self.vars["goldCost"].get()) != result.cost:
            self.vars["goldCost"].set(str(result.cost))
        if card["type"] == "guy" and self.sync_bounty.get():
            bounty = self.app.bounty(result)
            if to_int(self.vars["killRewardGold"].get()) != bounty:
                self.vars["killRewardGold"].set(str(bounty))

        verdict = result.verdict(OVER_BUDGET_PCT)
        colour = {"ok": PALETTE["ok"], "OVER": PALETTE["bad"], "under": PALETTE["accent"]}[verdict]
        self.cost_label.config(
            text=f"COST {result.cost}     BUDGET {result.budget}     "
                 f"{result.delta:+}  ({result.pct:+.0f}%)")
        self.verdict_label.config(text=verdict.upper(), fg=colour)
        dials = self.app.cfg["budget"].get(card["type"], self.app.cfg["budget"]["guy"])
        raw = cost_check.value(card["energyCost"] + 1, dials["base"], dials["per"], dials["ramp"])
        multiplier = self.app.cfg["rarityMultiplier"].get(card["rarity"], 1.0)
        self.budget_note.config(
            text=f"budget = {raw:.0f} ({card['type']} E{card['energyCost']}) × {multiplier} {card['rarity']}")
        self.title_label.config(text=(card["displayName"] or card["cardId"])
                                + ("  •" if self.dirty else ""))

        self._update_field_gold(card, result)
        self._update_pool(card)
        self._update_problems(card, result)

    def _update_pool(self, card):
        """Say, in names, which heroes can actually be dealt this card.

        The archetype ticks alone don't answer it — signing overrides them, a
        Colorless-only card is neutral, and two classes mean opposite things
        under All and Any. Getting this wrong is silent in game: the card simply
        never shows up, or shows up for someone it shouldn't.
        """
        heroes = cd.load_heroes()
        if not heroes:
            self.pool_preview.config(text="")
            return
        if cd.TOKEN_TAG in (card.get("tags") or []):
            self.pool_preview.config(
                text="token — never offered, drafted, conjured or dealt to anyone.",
                foreground=PALETTE["dim"])
            return

        reach = cd.heroes_offered(card, heroes)
        if not reach:
            self.pool_preview.config(
                text="⚠  NO hero can be offered this card, so it will never appear. "
                     "Either a class combination no hero has (with 'needs ALL'), or it is "
                     "signed to a hero id that isn't in heroes.json.",
                foreground=PALETTE["bad"])
            return

        names = {h["heroId"]: h.get("displayName") or h["heroId"] for h in heroes}
        listed = ", ".join(names[h] for h in reach)
        if card.get("heroes"):
            why = "signed, so archetypes are ignored"
        elif not cd.real_archetypes(card):
            why = "no real class, so it is neutral"
        elif len(cd.real_archetypes(card)) == 1:
            why = "one class, so All and Any mean the same here"
        else:
            why = ("a hero needs ALL of these classes"
                   if card.get("archetypeMatch", "All") == "All"
                   else "a hero needs any one of these classes")
        self.pool_preview.config(
            text=f"offered to {len(reach)} of {len(heroes)} heroes — {listed}   ({why})",
            foreground=PALETTE["ok"] if len(reach) < len(heroes) else PALETTE["dim"])

    def _update_field_gold(self, card, result):
        for label in self.gold.values():
            label.config(text="")

        if card["type"] == "guy":
            stats = self.app.cfg["stats"]
            attack, health = card["baseAttack"], card["baseHealth"]
            self.gold["baseAttack"].config(text=gold_text(stats["attack"] * attack))
            self.gold["baseHealth"].config(text=gold_text(stats["health"] * health))
            over = max(0, attack + health - stats["totalFree"])
            surcharge = stats["totalRamp"] * over * (over + 1) / 2
            self.surcharge_label.config(
                text=(f"total-stat surcharge: {attack + health} stats, "
                      f"{stats['totalFree']} free → +{surcharge:.0f}g"
                      if surcharge else
                      f"{attack + health} of {stats['totalFree']} free stat points used — "
                      f"no surcharge yet"))
            self.bounty_hint.config(text=f"suggested {self.app.bounty(result)}g "
                                         f"({self.app.cfg['bountyPercent'].get(card['rarity'], 50)}% "
                                         f"of budget, combat kills only)")
            for row in self.ability_rows:
                ability_id, x = row["id"].get().strip(), to_int(row["x"].get(), 1)
                row["gold"].config(text=gold_text(self.app.ability_gold(ability_id, x)))
                row["detail"].config(text=self.app.ability_detail(ability_id, x),
                                     foreground=self.app.ability_colour(ability_id))
        else:
            for name in ("damageAmount", "healAmount", "buffAttack", "buffHealth",
                         "drawCount", "tutorCount", "lifeCost", "sacrifice"):
                self.gold[name].config(text=gold_text(self.app.field_gold(name, card.get(name, 0))))
            # Same rule as cost_check: a stat limit REPLACES destroy's flat price
            # (capped at it), so the price shows once, on the Destroy row.
            destroy, limit = card.get("destroy", 0), card.get("destroyStatLimit", 0)
            full = self.app.field_gold("destroy", 1) if destroy else 0
            price = min(self.app.field_gold("destroyStatLimit", limit), full) if destroy and limit else full
            self.gold["destroy"].config(text=gold_text(price))
            self.gold["destroyStatLimit"].config(text="")
            if card.get("summonEachLaneCardId"):
                self.gold["summonEachLaneCardId"].config(
                    text=gold_text(self.app.field_gold("summonEachLane", 1)))
            if card.get("grantAbilityId"):
                self.gold["grantAbilityId"].config(
                    text=gold_text(self.app.ability_gold(card["grantAbilityId"],
                                                         card.get("grantAbilityX", 1))))

        conjure = card.get("conjure") or {}
        count = conjure.get("count", 0)
        self.gold["conjure"].config(text=gold_text(self.app.field_gold("conjure", count)))
        self._update_conjure(conjure, count)

    def _update_conjure(self, conjure, count):
        """Hide the filters when the card doesn't conjure, and otherwise answer
        the only question they raise: what would this actually pull?"""
        if not count:
            self.conjure_body.grid_remove()
            return
        self.conjure_body.grid()

        matches = cd.conjure_matches(conjure)
        pool = [c for c in cd.all_cards() if cd.TOKEN_TAG not in (c.get("tags") or [])]
        if not matches:
            self.conjure_preview.config(
                text="⚠  nothing in the catalog matches these filters, so this card would "
                     "conjure NOTHING. The resolver returns early rather than falling back "
                     "to a random card.", foreground=PALETTE["bad"])
            return

        examples = ", ".join(c.get("displayName") or c["cardId"] for c in matches[:6])
        more = f", +{len(matches) - 6} more" if len(matches) > 6 else ""

        # Unless it opts out, a conjure is cut down again to the opener's own
        # pool — so the catalog-wide count above is the ceiling, not the number
        # any player actually rolls against.
        scope = ""
        if not conjure.get("anyHero"):
            heroes = cd.load_heroes()
            per = [len(cd.conjure_matches(conjure, hero=h)) for h in heroes] if heroes else []
            if per:
                low, high = min(per), max(per)
                span = f"{low}" if low == high else f"{low}-{high}"
                scope = (f"  Limited to the opener's own pool, so a given hero rolls "
                         f"against {span} of them.")
                if low == 0:
                    scope += "  ⚠ at least one hero gets NOTHING from it."
        # Each card is picked independently (Rng.Pick per iteration), so a small
        # pool repeats — worth saying, because it looks like a bug in play.
        note = ""
        if count > 1 and len(matches) == 1:
            note = f"  ⚠ only one card matches, so all {count} copies will be the same card."
        elif count > 1 and len(matches) < count * 2:
            note = "  ⚠ small pool — each pick is independent, so duplicates are likely."
        self.conjure_preview.config(
            text=f"picks {count} at random from {len(matches)} matching card(s) "
                 f"of {len(pool)} non-token:  {examples}{more}.{note}{scope}",
            foreground=PALETTE["warn"] if note or "⚠" in scope else PALETTE["ok"])

    def _update_problems(self, card, result):
        problems = cards_cli.card_problems(card, set(self.app.ability_index))
        problems += self.app.extra_card_problems(card)
        problems += cards_cli.text_warnings(card, self.app.ability_index)
        if result.unknown:
            problems.append(f"unpriced, counted as 0: {', '.join(sorted(set(result.unknown)))}")
        problems += cards_cli.skin_problems(
            set(cd.card_ids()), cd.load_heroes(),
            [{"cardId": card["cardId"], "artId": art_id, **skin} for art_id, skin in self.skins.items()])
        if self.art_state != "real" and self.art_id == cd.BASE_ART:
            problems.append("no artwork yet — the picture window is empty" if self.art_state == "missing"
                            else "still on placeholder artwork")
        if problems:
            self.problems_label.config(text="\n".join(f"•  {p}" for p in problems),
                                       foreground=PALETTE["warn"])
        else:
            self.problems_label.config(text="✓  nothing to flag", foreground=PALETTE["ok"])

    # ------------------------------------------------------- which art is shown
    def _list_arts(self):
        """The picker's choices: every art with a picture or an entry, plus any
        just added here that has neither yet."""
        ids = cd.art_ids(self.card["cardId"])
        self.art_picker.set_values(ids + [a for a in self.skins if a not in ids])

    def _show_art(self, art_id):
        """Put one art on the form."""
        skin = self.skins.setdefault(art_id, {**cd.SKIN_DEFAULTS, "hide": []})
        was_loading, self.loading = self.loading, True
        self.art_id = art_id
        self.art_picker_var.set(art_id)
        self.vars["skin.hero"].set(skin["hero"] or ANY_HERO)
        self.vars["skin.name"].set(skin["name"])
        self.vars["skin.flavor"].set(skin["flavor"])
        self.vars["skin.layout"].set(skin["layout"] or DEFAULT_LAYOUT)
        self.hidden_parts.set(skin["hide"])
        self.vars["skin.focusX"].set(f"{skin['focusX']:g}")
        self.vars["skin.focusY"].set(f"{skin['focusY']:g}")
        self.loading = was_loading
        self._refresh_art()

    def _read_skin(self) -> bool:
        """The art's fields, back into self.skins — on every edit, so switching to
        another art loses nothing. Returns whether anything changed."""
        hero, layout = self.vars["skin.hero"].get().strip(), self.vars["skin.layout"].get().strip()
        skin = {
            "hero": "" if hero == ANY_HERO else hero,
            "name": self.vars["skin.name"].get().strip(),
            "flavor": self.vars["skin.flavor"].get().strip(),
            "layout": "" if layout == DEFAULT_LAYOUT else layout,
            "hide": self.hidden_parts.get(),
            "focusX": to_fraction(self.vars["skin.focusX"].get()),
            "focusY": to_fraction(self.vars["skin.focusY"].get()),
        }
        if skin == self.skins.get(self.art_id):
            return False
        self.skins[self.art_id] = skin
        return True

    def _on_pick_art(self):
        # The dropdown also reports losing focus, so "picked" can be the same one.
        picked = self.art_picker_var.get()
        if self.card and picked != self.art_id:
            self._show_art(picked)
            self.recost()

    def _new_art(self):
        if not self.card:
            return
        value = self.app.ask_text("New art", "Art id (lowercase, digits, underscores).\n"
                                             "For a hero's own version, the hero's id is a good one:")
        art_id = (value or "").strip().lower()
        if not art_id:
            return
        # Two underscores separate the card from the art in the picture's filename.
        if not cd.CARD_ID_RE.match(art_id) or "__" in art_id:
            messagebox.showerror("New art", "Use lowercase letters, digits and single underscores "
                                            "(e.g. winter).", parent=self)
            return
        self._show_art(art_id)
        self._list_arts()
        self.recost()

    # ------------------------------------------------------------ the picture
    def _refresh_art(self):
        """Re-read this art's picture from disk, and draw it."""
        card_id = self.card["cardId"]
        path = cd.art_path(card_id, self.art_id)
        self.art_state = cd.art_status(card_id, self.art_id)
        self._art_source = None
        note = {"real": f"{path.name}: real artwork.",
                "placeholder": f"{path.name}: placeholder artwork.",
                "missing": f"No picture yet; it will be saved as {path.name}."}[self.art_state]
        if self.art_state == "missing" and self.art_id != cd.BASE_ART:
            note += " Until then the game draws the normal art, which is what you see here."
            path = cd.art_path(card_id)
        if path.exists():
            try:
                from PIL import Image
                with Image.open(path) as img:
                    if self.art_state != "missing":
                        note += f" {img.width}×{img.height}."
                    img = img.convert("RGBA")
                    img.thumbnail((ART_PREVIEW, ART_PREVIEW))
                    self._art_source = Image.new("RGB", img.size, ART_BACKING)
                    self._art_source.paste(img, mask=img)
            except Exception as error:                      # a corrupt png shouldn't kill the tab
                note = f"couldn't preview {path.name}: {error}"
        self.art_note.config(text=note + " Drop an image on the box to set it. The whole picture is kept, "
                                         "whatever its shape; the bright part is what shows on the card.")
        self._draw_art()

    def _draw_art(self):
        """The whole picture, dimmed outside the part the chosen layout shows."""
        self.art_box.delete("all")
        self._art_at = None
        if self._art_source is None:
            self.art_box.create_text(ART_PREVIEW // 2, ART_PREVIEW // 2, text="drop an image here",
                                     fill=PALETTE["dim"], font=("Segoe UI", 9))
            return
        from PIL import ImageEnhance, ImageTk
        picture = self._art_source
        # An art with no picture yet is drawn exactly like the normal one.
        skin = self.skins.get(cd.BASE_ART if self.art_state == "missing" else self.art_id, cd.SKIN_DEFAULTS)
        window = self.layouts.get(skin["layout"], self.layouts[DEFAULT_LAYOUT])
        crop = tuple(round(v) for v in cd.crop_box(picture.size, window, (skin["focusX"], skin["focusY"])))
        shown = ImageEnhance.Brightness(picture).enhance(ART_DIMMED)
        shown.paste(picture.crop(crop), crop)
        self._art_image = ImageTk.PhotoImage(shown)
        left, top = (ART_PREVIEW - shown.width) // 2, (ART_PREVIEW - shown.height) // 2
        self._art_at = (left, top, shown.width, shown.height)
        self.art_box.create_image(left, top, image=self._art_image, anchor="nw")
        self.art_box.create_rectangle(left + crop[0], top + crop[1], left + crop[2] - 1, top + crop[3] - 1,
                                      outline=PALETTE["accent"], width=2)

    def _on_art_click(self, event):
        if self._art_at and self.art_state != "missing":
            left, top, width, height = self._art_at
            self._set_focus((event.x - left) / width, (event.y - top) / height)

    def _set_focus(self, x, y):
        was_loading, self.loading = self.loading, True      # two fields, one edit
        self.vars["skin.focusX"].set(f"{to_fraction(x):g}")
        self.vars["skin.focusY"].set(f"{to_fraction(y):g}")
        self.loading = was_loading
        self.changed()

    # ------------------------------------------------------------ setting it
    def _may_replace_art(self) -> bool:
        """Overwriting has no undo, so real art asks first. Filler and empty slots
        don't, or the question would stop being read."""
        if cd.art_status(self.card["cardId"], self.art_id) != "real":
            return True
        name = cd.art_path(self.card["cardId"], self.art_id).name
        return messagebox.askyesno(
            "Replace this artwork?",
            f"{name} is real artwork, not a placeholder, and Card Studio can't bring it back "
            f"once it's replaced.\n\nReplace it?",
            icon="warning", default="no", parent=self)

    def _art_written(self):
        self.app.note_write(f"wrote {cd.art_path(self.card['cardId'], self.art_id).name}")
        self._refresh_art()
        self.recost()
        if self.filter_art.get() == NEEDS_ART:
            self.refresh_list()

    def _on_drop_art(self, event):
        paths = self.winfo_toplevel().tk.splitlist(event.data)
        if paths:
            self._import_art(Path(paths[0]))

    def _choose_art(self):
        chosen = filedialog.askopenfilename(
            parent=self, title="Card artwork",
            filetypes=[("Images", "*.png *.jpg *.jpeg *.webp *.bmp *.gif"), ("All files", "*.*")])
        if chosen:
            self._import_art(Path(chosen))

    def _paste_art(self):
        try:
            from PIL import ImageGrab
            image = ImageGrab.grabclipboard()
        except Exception as error:
            messagebox.showerror("Paste", f"Couldn't read the clipboard: {error}", parent=self)
            return
        if image is None:
            messagebox.showinfo("Paste", "There's no image on the clipboard.", parent=self)
            return
        if isinstance(image, list):                       # a copied FILE, not pixels
            self._import_art(Path(image[0]))
            return
        scratch = cd.TOOLS_DIR / "__clipboard.png"
        image.save(scratch)
        try:
            self._import_art(scratch)
        finally:
            scratch.unlink(missing_ok=True)

    def _import_art(self, source: Path):
        if not self.card or not self._may_replace_art():
            return
        try:
            cd.import_art(self.card["cardId"], source, self.art_id)
        except Exception as error:
            messagebox.showerror("Artwork", f"Couldn't import that image:\n{error}", parent=self)
            return
        self._art_written()

    def _placeholder_art(self):
        if not self.card or not self._may_replace_art():
            return
        try:
            import gen_placeholder_art as placeholder
            placeholder.write_placeholder(cd.art_path(self.card["cardId"], self.art_id),
                                          self.vars["type"].get())
        except Exception as error:
            messagebox.showerror("Artwork", f"Couldn't generate placeholder art:\n{error}",
                                 parent=self)
            return
        self._art_written()

    # ---------------------------------------------------------- new / save
    def _new(self, card_type):
        if not self._confirm_discard():
            return
        card_id = self.app.ask_card_id(f"New {card_type}")
        if not card_id:
            return
        card = cd.new_card(card_id, card_type)
        cd.save_card(card)
        self.app.note_write(f"created {card_id}.json")
        self.refresh_list(select=card_id)
        self.load(cd.load_card(card_id), fresh=True)

    def _duplicate(self):
        if not self.card or not self._confirm_discard():
            return
        card_id = self.app.ask_card_id(f"Duplicate {self.card['cardId']}")
        if not card_id:
            return
        clone = cd.duplicate_card(cd.load_card(self.card["cardId"]), card_id)
        cd.save_card(clone)
        self.app.note_write(f"created {card_id}.json")
        self.refresh_list(select=card_id)
        self.load(cd.load_card(card_id))

    def _revert(self):
        if self.card and self._confirm_discard():
            self.load(cd.load_card(self.card["cardId"]))

    def save(self):
        if not self.card:
            return
        card = self.collect()
        if not card["displayName"]:
            messagebox.showwarning("Save", "Give the card a name first.", parent=self)
            return
        cd.save_card(card)
        wrote_skins = cd.save_skins_of(card["cardId"], self.skins)
        self.card = card
        self.dirty = False
        self.app.note_write(f"saved {card['cardId']}.json" + (" and skins.json" if wrote_skins else ""))
        self.refresh_list(select=card["cardId"])
        self.recost()


# ========================================================== the Abilities tab
class AbilitiesTab(ttk.Frame):
    """Abilities are (trigger, effect, target) + dials. The picker at the top is
    the whole point: it only offers combinations the engine really performs."""

    def __init__(self, parent, app):
        super().__init__(parent)
        self.app = app
        self.ability: dict | None = None
        self.loading = False
        self.dirty = False

        panes = ttk.PanedWindow(self, orient="horizontal")
        panes.pack(fill="both", expand=True)
        left = ttk.Frame(panes, padding=(8, 8))
        right = ttk.Frame(panes, padding=(0, 0))
        panes.add(left, weight=0)
        panes.add(right, weight=1)
        self._build_list(left)
        self._build_form(right)
        self.refresh_list()

    def _build_list(self, parent):
        ttk.Label(parent, text="Abilities", font=H2).pack(anchor="w")
        self.tree = ttk.Treeview(parent, columns=("used",), show="tree headings", height=30)
        self.tree.heading("#0", text="ability")
        self.tree.heading("used", text="cards")
        self.tree.column("#0", width=300, stretch=True)
        self.tree.column("used", width=50, anchor="e", stretch=False)
        self.tree.pack(fill="both", expand=True, pady=6)
        self.tree.bind("<<TreeviewSelect>>", self._on_select)
        self.tree.tag_configure("bad", foreground=PALETTE["bad"])
        self.tree.tag_configure("warn", foreground=PALETTE["warn"])

        buttons = ttk.Frame(parent)
        buttons.pack(fill="x")
        ttk.Button(buttons, text="New ability", command=self._new).pack(side="left")
        ttk.Button(buttons, text="Reload", command=self.app.reload_config).pack(side="left", padx=4)

    def refresh_list(self, select=None):
        keep = select or (self.tree.selection()[0] if self.tree.selection() else None)
        self.tree.delete(*self.tree.get_children())
        users = cd.ability_users()
        for ability in self.app.abilities:
            ability_id = ability["abilityId"]
            status, _ = cd.ability_status(ability, self.app.wired, self.app.enums)
            mark = {cd.OK: "", cd.AUGMENT_ONLY: "◆ ", cd.UNWIRED: "▲ ",
                    cd.UNKNOWN_EFFECT: "■ "}[status]
            tags = []
            if status == cd.UNKNOWN_EFFECT:
                tags.append("bad")
            elif status != cd.OK:
                tags.append("warn")
            self.tree.insert("", "end", iid=ability_id,
                             text=f"{mark}{ability_id}  ·  {ability.get('displayName', '')}",
                             values=(len(users.get(ability_id, [])),), tags=tags)
        if keep and self.tree.exists(keep):
            self.tree.selection_set(keep)

    def _build_form(self, parent):
        header = ttk.Frame(parent, padding=(12, 10, 12, 6))
        header.pack(fill="x")
        self.title_label = ttk.Label(header, text="No ability selected", font=H1)
        self.title_label.pack(side="left")
        ttk.Button(header, text="Revert", command=self._revert).pack(side="right")
        ttk.Button(header, text="Save", command=self.save).pack(side="right", padx=6)

        self.status_banner = tk.Label(parent, text="", font=H2, anchor="w", justify="left",
                                      wraplength=900, padx=10, pady=6)
        self.status_banner.pack(fill="x", padx=12)

        self.scroll = Scroller(parent)
        self.scroll.pack(fill="both", expand=True, padx=4, pady=(8, 4))
        body = self.scroll.body
        self.vars = {}

        frame = section(body, "Identity")
        self.id_label = ttk.Label(frame, text="", font=MONO)
        row = grid_row(frame, 0, "Ability id", self.id_label,
                       hint="cards reference this; changing it would orphan them")
        row = grid_row(frame, row, "Name",
                       ttk.Entry(frame, textvariable=self._var("displayName"), width=30))
        ttk.Label(frame, text="Description").grid(row=row, column=0, sticky="nw", pady=2)
        self.description = tk.Text(frame, height=2, width=64, wrap="word", font=("Segoe UI", 9))
        self.description.grid(row=row, column=1, columnspan=3, sticky="we", pady=2)
        self.description.bind("<KeyRelease>", lambda e: self.changed())
        row += 1
        self.description_preview = ttk.Label(frame, text="", foreground=PALETTE["dim"],
                                             font=SMALL, justify="left")
        self.description_preview.grid(row=row, column=1, columnspan=3, sticky="w")

        frame = section(body, "Behaviour — what the engine will actually do")
        ttk.Label(frame, text="An ability is a trigger + effect + target. The engine performs "
                              "a combination only where some line of C# asks for that exact "
                              "one, so the verdict above says which of these you're in.",
                  foreground=PALETTE["dim"], font=SMALL, wraplength=820,
                  justify="left").grid(row=0, column=0, columnspan=4, sticky="w", pady=(0, 6))

        # All three are editable: a brand-new trigger is as legitimate a thing to
        # invent as a brand-new effect, and the verdict tells you what each costs.
        # free_text: inventing a trigger/effect/target is legitimate here, and
        # the verdict below grades whatever you type.
        self.trigger_box = SearchCombo(frame, self.app.triggers,
                                       textvariable=self._var("trigger"),
                                       allow_blank=False, free_text=True, width=24)
        row = grid_row(frame, 1, "Trigger", self.trigger_box, hint="when it fires")
        self.effect_box = SearchCombo(frame, sorted(self.app.enums['effect']),
                                      textvariable=self._var("effect"),
                                      allow_blank=False, free_text=True, width=28)
        row = grid_row(frame, row, "Effect", self.effect_box, hint="what it does")
        self.target_box = SearchCombo(frame, self.app.targets,
                                      textvariable=self._var("target"),
                                      allow_blank=False, free_text=True, width=24)
        row = grid_row(frame, row, "Target", self.target_box, hint="who it lands on")
        ttk.Label(frame, text="type a name that isn't in the list to invent one",
                  foreground=PALETTE["dim"], font=SMALL) \
            .grid(row=row, column=1, columnspan=3, sticky="w")
        row += 1

        self.related_label = ttk.Label(frame, text="", foreground=PALETTE["dim"], font=SMALL,
                                       wraplength=820, justify="left")
        self.related_label.grid(row=row, column=0, columnspan=4, sticky="w", pady=(8, 0))
        row += 1

        row = grid_row(frame, row, "Status id",
                       ttk.Entry(frame, textvariable=self._var("statusId"), width=20),
                       hint="only read when the effect is ApplyStatus")
        self.card_box = SearchCombo(frame, ["", *cd.card_ids()],
                                    textvariable=self._var("cardId"),
                                    allow_blank=False, width=22)
        grid_row(frame, row, "Creates card", self.card_box,
                 hint="only read by AddCardToDeck / PlaceCardOnEnemyBoard")

        frame = section(body, "Price — what carrying this ability costs a card")
        row = 0
        for name, label, hint in (
                ("costBase", "Base (x=1)", "what the ability costs at magnitude 1"),
                ("costPerX", "Per step", "what the first step up adds"),
                ("costRamp", "Ramp", "how much BIGGER each later step is than the last")):
            row = grid_row(frame, row, label,
                           ttk.Spinbox(frame, textvariable=self._var(name), from_=-200, to=500,
                                       width=7, increment=5), hint=hint)
        self.curve_label = ttk.Label(frame, text="", font=MONO, foreground=PALETTE["gold"])
        self.curve_label.grid(row=row, column=0, columnspan=4, sticky="w", pady=(6, 0))
        row += 1
        grid_row(frame, row, "Note",
                 ttk.Entry(frame, textvariable=self._var("costNote"), width=74),
                 hint="why these numbers")

        frame = section(body, "Used by")
        self.users_label = ttk.Label(frame, text="", wraplength=820, justify="left")
        self.users_label.pack(anchor="w")

    def _var(self, name, value=""):
        var = tk.StringVar(value=value)
        var.trace_add("write", lambda *_: self.changed())
        self.vars[name] = var
        return var

    # -------------------------------------------------------------- loading
    def _on_select(self, _event=None):
        picked = self.tree.selection()
        if not picked:
            return
        ability_id = picked[0]
        if self.ability and ability_id == self.ability.get("abilityId"):
            return
        if self.dirty and not messagebox.askyesno(
                "Unsaved changes", "Discard the changes to this ability?", parent=self):
            self.tree.selection_set(self.ability["abilityId"])
            return
        self.load(self.app.ability_index[ability_id])

    def load(self, ability: dict):
        self.loading = True
        self.ability = dict(ability)
        self.id_label.config(text=ability["abilityId"])
        self.title_label.config(text=ability.get("displayName") or ability["abilityId"])
        self.vars["displayName"].set(ability.get("displayName", ""))
        self.description.delete("1.0", "end")
        self.description.insert("1.0", ability.get("description", ""))
        for name, default in (("trigger", "Passive"), ("effect", ""), ("target", "Self"),
                              ("statusId", ""), ("cardId", ""), ("costNote", "")):
            self.vars[name].set(ability.get(name, default) or default)
        for name in ("costBase", "costPerX", "costRamp"):
            self.vars[name].set(str(ability.get(name, 0)))
        self.loading = False
        self.dirty = False
        self.refresh()

    # ------------------------------------------------------------- reacting
    def changed(self, *_):
        if self.loading:
            return
        self.dirty = True
        self.refresh()

    def collect(self) -> dict:
        ability = {
            "abilityId": self.id_label.cget("text"),
            "displayName": self.vars["displayName"].get().strip(),
            "description": self.description.get("1.0", "end").strip(),
            "trigger": self.vars["trigger"].get(),
            "effect": self.vars["effect"].get().strip(),
            "target": self.vars["target"].get(),
            "costBase": to_int(self.vars["costBase"].get()),
            "costPerX": to_int(self.vars["costPerX"].get()),
            "costRamp": to_int(self.vars["costRamp"].get()),
        }
        for name in ("statusId", "cardId", "costNote"):
            value = self.vars[name].get().strip()
            if value:
                ability[name] = value
        return ability

    def refresh(self):
        if not self.ability:
            return
        ability = self.collect()
        self.title_label.config(text=(ability["displayName"] or ability["abilityId"])
                                + ("  •" if self.dirty else ""))

        status, why = cd.ability_status(ability, self.app.wired, self.app.enums)
        # Two tiers of "needs code", because they are very different jobs: a
        # missing call site is four lines, a missing enum value is a design call.
        headline = {
            cd.OK: ("THIS COMBO EXISTS — works with no code", "#e6f4ea", PALETTE["ok"]),
            cd.AUGMENT_ONLY: ("AUGMENTS ONLY — does nothing on a card", "#fff4e5", PALETTE["warn"]),
            cd.UNWIRED: ("NEEDS CODE — one call site", "#fff4e5", PALETTE["warn"]),
            cd.UNKNOWN_TRIGGER: ("NEEDS CODE — new trigger", "#fdeceb", PALETTE["bad"]),
            cd.UNKNOWN_EFFECT: ("NEEDS CODE — new effect", "#fdeceb", PALETTE["bad"]),
            cd.UNKNOWN_TARGET: ("NEEDS CODE — new target", "#fdeceb", PALETTE["bad"]),
        }[status]
        self.status_banner.config(text=f"{headline[0]}   ·   {why}",
                                  bg=headline[1], fg=headline[2])
        self._refresh_related(ability, status)

        template = ability["description"] or ability["displayName"]
        self.description_preview.config(
            text="  ·  ".join(f"x={x}: {template.replace('{X}', str(x))}" for x in (1, 2))
            if "{X}" in template else "add {X} to show the magnitude in the card's tooltip")

        values = [int(cost_check.value(x, ability["costBase"], ability["costPerX"],
                                       ability["costRamp"])) for x in (1, 2, 3, 4)]
        self.curve_label.config(text="   ".join(f"x={i + 1} → {v}g" for i, v in enumerate(values)))

        users = cd.ability_users().get(ability["abilityId"], [])
        self.users_label.config(
            text=(f"{len(users)} card(s): " + ", ".join(users)) if users
            else "no card carries this yet",
            foreground=PALETTE["text"] if users else PALETTE["dim"])

    def _refresh_related(self, ability, status):
        """When a combination doesn't work, show what DOES work nearby — it
        answers "so what can I use instead?" without becoming a picker again."""
        if status == cd.OK:
            self.related_label.config(text="")
            return
        by_triple = {}
        for other in self.app.abilities:
            key = (other.get("trigger"), other.get("effect"), other.get("target"))
            by_triple.setdefault(key, []).append(other["abilityId"])

        def render(behaviours, vary, limit=6):
            """`vary` = the field that differs, so the shared one isn't repeated."""
            parts = []
            for behaviour in behaviours[:limit]:
                names = by_triple.get(behaviour.key)
                head = behaviour.effect if vary == "effect" else behaviour.trigger
                parts.append(f"{head} → {behaviour.target}"
                             + (f" ({names[0]})" if names else ""))
            if len(behaviours) > limit:
                parts.append(f"+{len(behaviours) - limit} more")
            return ", ".join(parts) if parts else "none"

        same_trigger, same_effect = cd.related_behaviours(
            self.app.wired, ability["trigger"], ability["effect"])
        self.related_label.config(
            text=f"already wired with {ability['trigger']}:  "
                 f"{render(same_trigger, 'effect')}\n"
                 f"already wired with {ability['effect']}:  "
                 f"{render(same_effect, 'trigger')}")

    # ----------------------------------------------------------- new / save
    def _new(self):
        ability_id = self.app.ask_text("New ability", "Ability id (lowercase, underscores):")
        if not ability_id:
            return
        ability_id = ability_id.strip().lower()
        if not cd.CARD_ID_RE.match(ability_id):
            messagebox.showerror("New ability", "Use lowercase letters, digits and underscores.",
                                 parent=self)
            return
        if ability_id in self.app.ability_index:
            messagebox.showerror("New ability", f"'{ability_id}' already exists.", parent=self)
            return
        # Seed it with a behaviour that definitely works, so a half-finished new
        # ability is never a dead one by accident.
        seed = self.app.default_triple()
        ability = cd.new_ability(ability_id, *seed)
        self.app.abilities.append(ability)
        self.app.save_abilities()
        self.refresh_list(select=ability_id)
        self.load(ability)

    def _revert(self):
        if self.ability:
            self.load(self.app.ability_index[self.ability["abilityId"]])

    def save(self):
        if not self.ability:
            return
        ability = self.collect()
        if not ability["effect"]:
            messagebox.showwarning("Save", "Pick a behaviour first.", parent=self)
            return

        before = self.app.ability_index.get(ability["abilityId"], {})
        triple_changed = any(before.get(k) != ability[k] for k in ("trigger", "effect", "target"))
        users = cd.ability_users().get(ability["abilityId"], [])
        if triple_changed and users and not messagebox.askyesno(
                "Change behaviour",
                f"{len(users)} card(s) carry this ability: {', '.join(users)}.\n\n"
                "Changing its trigger/effect/target changes what every one of them does. "
                "Continue?", parent=self):
            return

        status, why = cd.ability_status(ability, self.app.wired, self.app.enums)
        if status in (cd.UNWIRED, cd.UNKNOWN_EFFECT) and not messagebox.askyesno(
                "This ability won't do anything yet",
                f"{why}\n\nIt will still be written to abilities.json and added to "
                f"PENDING_ABILITIES.md so it doesn't get forgotten.\n\nSave it?", parent=self):
            return

        for i, existing in enumerate(self.app.abilities):
            if existing["abilityId"] == ability["abilityId"]:
                self.app.abilities[i] = ability
                break
        else:
            self.app.abilities.append(ability)
        self.app.save_abilities()
        self.ability = ability
        self.dirty = False
        self.refresh_list(select=ability["abilityId"])
        self.refresh()


# ============================================================ To implement tab
class PendingTab(ttk.Frame):
    """Everything authored that the engine can't run, plus the drift check."""

    def __init__(self, parent, app):
        super().__init__(parent, padding=(12, 10))
        self.app = app

        head = ttk.Frame(self)
        head.pack(fill="x")
        ttk.Label(head, text="Abilities waiting on code", font=H1).pack(side="left")
        ttk.Button(head, text="Re-check", command=self.refresh).pack(side="right")

        ttk.Label(self, wraplength=1000, justify="left", foreground=PALETTE["dim"],
                  text="An ability is a (trigger, effect, target) triple. The resolver only "
                       "performs triples some line of C# explicitly asks for, so one nobody asks "
                       "for loads cleanly and then does nothing, with no error. These are those. "
                       f"Mirrored to {cd.PENDING_PATH.name}.") \
            .pack(fill="x", pady=(4, 10))

        columns = ("behaviour", "why")
        self.tree = ttk.Treeview(self, columns=columns, show="tree headings", height=12)
        self.tree.heading("#0", text="ability")
        self.tree.heading("behaviour", text="behaviour")
        self.tree.heading("why", text="why it can't run")
        self.tree.column("#0", width=200, stretch=False)
        self.tree.column("behaviour", width=380, stretch=False)
        self.tree.column("why", width=640)
        self.tree.pack(fill="both", expand=True)

        ttk.Label(self, text="Source-of-truth drift", font=H1).pack(anchor="w", pady=(16, 4))
        ttk.Label(self, wraplength=1000, justify="left", foreground=PALETTE["dim"],
                  text="The game reads the baked copies under Assets/Resources, never these "
                       "files. Anything listed here means the two disagree — most importantly, "
                       "something that still works only because the stale copy remembers it.") \
            .pack(fill="x")
        self.drift_label = ttk.Label(self, text="", justify="left", wraplength=1000)
        self.drift_label.pack(fill="x", pady=6)

        self.refresh()

    def refresh(self):
        self.app.reload_config()
        entries = cd.refresh_pending()
        self.tree.delete(*self.tree.get_children())
        for entry in entries:
            self.tree.insert("", "end", iid=entry["id"],
                             text=f"{entry['id']}  ·  {entry['name']}",
                             values=(entry["behaviour"], entry["why"]))
        if not entries:
            self.tree.insert("", "end", text="nothing pending",
                             values=("", "every authored ability is wired"))

        drift = cd.resources_drift()
        self.drift_label.config(
            text="\n".join(f"•  {d}" for d in drift) if drift
            else "✓  the game's copies match these files",
            foreground=PALETTE["warn"] if drift else PALETTE["ok"])


# ==================================================================== the app
class CardStudio(TkinterDnD.Tk):
    def __init__(self):
        super().__init__()
        self.title("Card Studio — Unnamed Card Game")
        self.geometry(WINDOW)
        self.configure(bg=PALETTE["bg"])

        style = ttk.Style(self)
        style.theme_use("clam")
        style.configure(".", background=PALETTE["bg"], foreground=PALETTE["text"])
        style.configure("TLabelframe", background=PALETTE["bg"])
        style.configure("TLabelframe.Label", font=H2, foreground=PALETTE["accent"])
        style.configure("Treeview", rowheight=21, fieldbackground=PALETTE["panel"])

        self.writes = 0
        self.reload_config()

        self.banner = tk.Label(self, text="", anchor="w", padx=10, pady=5, font=SMALL)
        self.notebook = ttk.Notebook(self)
        self.notebook.pack(fill="both", expand=True)
        self.cards_tab = CardsTab(self.notebook, self)
        self.abilities_tab = AbilitiesTab(self.notebook, self)
        self.pending_tab = PendingTab(self.notebook, self)
        self.notebook.add(self.cards_tab, text="  Cards  ")
        self.notebook.add(self.abilities_tab, text="  Abilities  ")
        self.notebook.add(self.pending_tab, text="  To implement  ")

        self.status = tk.Label(self, text="", anchor="w", padx=10, pady=5, font=SMALL,
                               bg=PALETTE["panel"], fg=PALETTE["dim"])
        self.status.pack(side="bottom", fill="x")
        self.bind_all("<Control-s>", lambda e: self._save_current())
        # Re-check on arrival. Saving an ability rewrites PENDING_ABILITIES.md,
        # but the tree on screen is a snapshot — without this it keeps showing
        # the state from whenever it was last built, which reads as "my new
        # ability didn't save" when in fact it did.
        self.notebook.bind("<<NotebookTabChanged>>", self._on_tab_changed)
        self._show_startup_warnings()
        self._update_status("ready")

    # ------------------------------------------------------------- shared
    def reload_config(self):
        """Re-read every dial and every scan. Cheap, and it means an ability edit
        is reflected in the cards tab immediately."""
        self.cfg, self.ability_dials, self.field_dials = cost_check.load_config()
        self.drawbacks = set(self.cfg["drawbacks"]["ids"])
        self.wired = cd.scan_wired()
        self.enums = cd.load_enums()
        self.triggers = cd.parse_cs_enum("AbilityTrigger")
        self.targets = cd.parse_cs_enum("AbilityTarget")
        self.abilities = cd.load_abilities()
        self.ability_index = {a["abilityId"]: a for a in self.abilities}

    def save_abilities(self):
        cd.save_abilities(self.abilities)
        cd.refresh_pending()
        self.note_write("saved abilities.json  (rules changed — BOTH players must re-import)")
        self.reload_config()
        if hasattr(self, "cards_tab"):
            self.cards_tab._refresh_pickers()
            self.cards_tab.recost()
            self.cards_tab.refresh_list()
        if hasattr(self, "pending_tab"):
            self.pending_tab.refresh()

    def evaluate(self, card):
        return cost_check.evaluate(card, self.cfg, self.ability_dials, self.field_dials)

    def bounty(self, result):
        return cost_check.suggested_bounty(self.cfg, result)

    def ability_ids(self):
        return [a["abilityId"] for a in self.abilities]

    def ability_gold(self, ability_id, x):
        dials = self.ability_dials.get(ability_id)
        if not dials or not x:
            return 0
        amount = cost_check.value(x, dials[0], dials[1], dials[2])
        return -amount if ability_id in self.drawbacks else amount

    def field_gold(self, field, n):
        dials = self.field_dials.get(field)
        if not dials or not n:
            return 0
        amount = cost_check.value(n, dials[0], dials[1], dials[2])
        return -amount if field in self.drawbacks else amount

    def ability_detail(self, ability_id, x):
        ability = self.ability_index.get(ability_id)
        if not ability:
            return "unknown ability — not in abilities.json" if ability_id else ""
        status, why = cd.ability_status(ability, self.wired, self.enums)
        text = (ability.get("description") or ability.get("displayName", "")).replace("{X}", str(x)) \
            .replace("(s)", "" if str(x) == "1" else "s")      # as the game does (AbilityDefinition.Describe)
        return text if status == cd.OK else f"{text}   ⚠ {why}"

    def ability_colour(self, ability_id):
        ability = self.ability_index.get(ability_id)
        if not ability:
            return PALETTE["bad"]
        status, _ = cd.ability_status(ability, self.wired, self.enums)
        return PALETTE["dim"] if status == cd.OK else PALETTE["warn"]

    def extra_card_problems(self, card) -> list[str]:
        """Cross-file checks cards.py can't make on a single card."""
        problems = []
        known = set(cd.card_ids())
        reference = card.get("enemyDeckCardId")
        if reference and card.get("enemyDeckCardCount"):
            if reference not in known:
                problems.append(f"enemyDeckCardId '{reference}' is not a card")
        if card.get("summonEachLaneCardId"):
            types_by_id = {c["cardId"]: c.get("type") for c in cd.all_cards()}
            problem = cards_cli.summon_problem(card, types_by_id)
            if problem:
                problems.append(problem)
        for ref in card.get("abilities") or []:
            ability = self.ability_index.get(ref.get("id"))
            if not ability:
                continue
            status, why = cd.ability_status(ability, self.wired, self.enums)
            if status != cd.OK:
                problems.append(f"'{ref['id']}' does nothing on a card — {why}")
        granted = card.get("grantAbilityId")
        if granted and granted not in self.ability_index:
            problems.append(f"grantAbilityId '{granted}' is not an ability")
        return problems

    # ------------------------------------------------- behaviour vocabulary
    def default_triple(self):
        """A new ability starts on a behaviour that definitely works."""
        preferred = ("OnPlay", "DrawCard", "Owner")
        if cd.find_behaviour(self.wired, *preferred):
            return preferred
        for behaviour in self.wired.values():
            if behaviour.on_cards and behaviour.target != cd.ANY_TARGET:
                return behaviour.key
        return ("Passive", "ReduceDamage", "Self")

    # ---------------------------------------------------------------- chrome
    def ask_text(self, title, prompt, initial=""):
        from tkinter import simpledialog
        return simpledialog.askstring(title, prompt, initialvalue=initial, parent=self)

    def ask_card_id(self, title) -> str | None:
        value = self.ask_text(title, "Card id (lowercase, digits, underscores):")
        if not value:
            return None
        card_id = value.strip().lower()
        if not cd.CARD_ID_RE.match(card_id):
            messagebox.showerror(title, "Use lowercase letters, digits and underscores "
                                        "(e.g. goblin_01).", parent=self)
            return None
        if cd.card_path(card_id).exists():
            messagebox.showerror(title, f"'{card_id}' already exists.", parent=self)
            return None
        return card_id

    def note_write(self, what):
        self.writes += 1
        self._update_status(what)

    def _update_status(self, what):
        if self.writes:
            self.status.config(
                text=f"{what}   ·   {self.writes} file write(s) this session — run "
                     f"Cards ▸ Pipeline ▸ Import All in Unity to make them live",
                fg=PALETTE["warn"])
        else:
            self.status.config(text=what, fg=PALETTE["dim"])

    def _show_startup_warnings(self):
        problems = cd.self_check() + cd.resources_drift()
        if not problems:
            return
        self.banner.config(
            text="⚠  " + "     ".join(problems[:2])
                 + ("     (see the To implement tab)" if len(problems) > 2 else ""),
            bg="#fff4e5", fg=PALETTE["warn"])
        self.banner.pack(side="top", fill="x", before=self.notebook)

    def _on_tab_changed(self, _event=None):
        if self.notebook.select() == str(self.pending_tab):
            self.pending_tab.refresh()

    def _save_current(self):
        tab = self.notebook.nametowidget(self.notebook.select())
        if hasattr(tab, "save"):
            tab.save()


def main():
    missing = [p for p in (cd.CARDS_DIR, cd.ABILITIES_PATH) if not p.exists()]
    if missing:
        sys.exit(f"Can't find the game data: {missing[0]}\n"
                 f"Run this from inside the project: python tools/card_editor.py")
    CardStudio().mainloop()


if __name__ == "__main__":
    main()
