"""
Shared widgets for Pack Studio.

Kept apart from pack_editor.py so the fiddly bits — a section that folds away, a
dropdown you can type into, a tag box you search — can be read and fixed on
their own. Palette and fonts match Card Studio so the two tools look like one
program.
"""

from __future__ import annotations

import tkinter as tk
from tkinter import ttk
from typing import Callable, Iterable, Sequence

# Same look as tools/card_editor.py.
PALETTE = {
    "bg": "#f3f4f6", "panel": "#ffffff", "line": "#d8dbe0",
    "text": "#1f2328", "dim": "#6b7280",
    "ok": "#1a7f37", "warn": "#b45309", "bad": "#b42318", "accent": "#3b5bdb",
    "gold": "#8a6d1f", "chip": "#e7ebfb",
}

MONO = ("Consolas", 9)
H1 = ("Segoe UI Semibold", 15)
H2 = ("Segoe UI Semibold", 10)
BODY = ("Segoe UI", 9)
SMALL = ("Segoe UI", 8)


class Scroller(ttk.Frame):
    """A vertically scrolling frame. The pack form is taller than any screen.

    The wheel binds on enter/leave rather than globally, so scrolling one panel
    never moves another.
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


class Collapsible(ttk.Frame):
    """A titled block that folds away.

    The whole point of the pack form is that it has a LOT of fields; showing all
    of them at once is the thing that makes an editor feel unusable. So related
    fields live in one of these, and only the ones you normally touch start
    open. `summary` shows what's inside while it's shut, so folding something
    away never hides whether you set anything in it.
    """

    def __init__(self, parent, title: str, *, opened: bool = False,
                 summary: Callable[[], str] | None = None):
        super().__init__(parent)
        self._title = title
        self._summary = summary
        self._open = tk.BooleanVar(value=opened)

        header = ttk.Frame(self)
        header.pack(fill="x")
        self._button = tk.Label(header, text="", anchor="w", font=H2, cursor="hand2",
                                bg=PALETTE["bg"], fg=PALETTE["accent"])
        self._button.pack(side="left", fill="x", expand=True)
        self._button.bind("<Button-1>", lambda e: self.toggle())

        self._hint = tk.Label(header, text="", anchor="e", font=SMALL,
                              bg=PALETTE["bg"], fg=PALETTE["dim"], cursor="hand2")
        self._hint.pack(side="right")
        self._hint.bind("<Button-1>", lambda e: self.toggle())

        self.body = ttk.Frame(self, padding=(14, 4, 0, 8))
        self._redraw_header()
        if opened:
            self.body.pack(fill="x")

    def toggle(self):
        self._open.set(not self._open.get())
        if self._open.get():
            self.body.pack(fill="x")
        else:
            self.body.forget()
        self._redraw_header()

    def refresh(self):
        """Re-read the summary — call after the fields inside change."""
        self._redraw_header()

    def _redraw_header(self):
        arrow = "▾" if self._open.get() else "▸"
        self._button.configure(text=f"{arrow}  {self._title}")
        text = ""
        if self._summary and not self._open.get():
            try:
                text = self._summary() or ""
            except Exception:          # a half-filled form must never break the header
                text = ""
        self._hint.configure(text=text)


class SearchCombo(ttk.Frame):
    """A dropdown you can type into to narrow the list.

    A plain Combobox makes you scroll past everything; with rarities, tiers,
    archetypes, abilities and pack ids all being choice fields, typing two
    letters is much faster. Typing filters the list; the value is still
    restricted to the vocabulary unless `free_text`.
    """

    def __init__(self, parent, values: Sequence[str], *, on_change: Callable[[], None] | None = None,
                 allow_blank: bool = True, blank_label: str = "(none)",
                 free_text: bool = False, width: int = 22):
        super().__init__(parent)
        self._all = list(values)
        self._allow_blank = allow_blank
        self._blank = blank_label
        self._free_text = free_text
        self._on_change = on_change
        self._quiet = False

        self.var = tk.StringVar()
        self.combo = ttk.Combobox(self, textvariable=self.var, width=width,
                                  values=self._choices(), state="normal")
        self.combo.pack(fill="x")
        self.combo.bind("<KeyRelease>", self._filter)
        self.combo.bind("<<ComboboxSelected>>", lambda e: self._changed())
        self.combo.bind("<FocusOut>", lambda e: self._settle())
        if allow_blank:
            self.var.set(blank_label)

    def _choices(self) -> list[str]:
        # NB: not _options - tkinter's Widget._options(cnf) is internal and
        # overriding it breaks widget construction with a confusing TypeError.
        return ([self._blank] if self._allow_blank else []) + self._all

    def _filter(self, event):
        # Navigation keys must not re-filter, or the list jumps while you arrow.
        if event.keysym in ("Up", "Down", "Return", "Escape", "Tab"):
            if event.keysym == "Return":
                self._settle()
            return
        typed = self.var.get().strip().lower()
        if not typed:
            self.combo.configure(values=self._choices())
            return
        matches = [v for v in self._choices() if typed in v.lower()]
        self.combo.configure(values=matches or self._choices())

    def _settle(self):
        """Snap a half-typed value onto a real one, so the form can't hold junk."""
        if self._free_text:
            self._changed()
            return
        typed = self.var.get().strip()
        if typed in self._choices():
            self._changed()
            return
        matches = [v for v in self._choices() if typed.lower() in v.lower()]
        self._set_quiet(matches[0] if matches else
                        (self._blank if self._allow_blank else (self._all[0] if self._all else "")))
        self._changed()

    def _set_quiet(self, value: str):
        self._quiet = True
        self.var.set(value)
        self._quiet = False

    def _changed(self):
        self.combo.configure(values=self._choices())
        if self._on_change and not self._quiet:
            self._on_change()

    # --- value ---------------------------------------------------------

    def get(self) -> str | None:
        value = self.var.get().strip()
        if not value or (self._allow_blank and value == self._blank):
            return None
        return value

    def set(self, value):
        self._set_quiet(value if value else (self._blank if self._allow_blank else ""))
        self.combo.configure(values=self._choices())

    def set_values(self, values: Iterable[str]):
        self._all = list(values)
        self.combo.configure(values=self._choices())


class TagBox(ttk.Frame):
    """Tags as chips, added by searching a known list.

    Typing filters the suggestions; clicking one (or pressing Enter) adds it as
    a chip, and each chip has an x. Free text is allowed — the list is a
    convenience, not a vocabulary — because tags across cards and packs are
    free-form and a new one has to be typeable the first time.
    """

    def __init__(self, parent, suggestions: Sequence[str] = (), *,
                 on_change: Callable[[], None] | None = None, width: int = 24):
        super().__init__(parent)
        self._suggestions = sorted(set(suggestions))
        self._on_change = on_change
        self._tags: list[str] = []

        self._chips = ttk.Frame(self)
        self._chips.pack(fill="x", anchor="w")

        entry_row = ttk.Frame(self)
        entry_row.pack(fill="x", anchor="w", pady=(3, 0))
        self.var = tk.StringVar()
        self.entry = ttk.Entry(entry_row, textvariable=self.var, width=width)
        self.entry.pack(side="left")
        self.entry.bind("<KeyRelease>", self._on_key)
        self.entry.bind("<Return>", lambda e: self._add_typed())
        self.entry.bind("<FocusOut>", lambda e: self.after(150, self._hide_list))
        ttk.Button(entry_row, text="+", width=3, command=self._add_typed).pack(side="left", padx=(4, 0))

        # The suggestion list sits under the entry and only exists while typing,
        # so it never takes up room in a form that is already tall.
        self._list = tk.Listbox(self, height=5, font=BODY, exportselection=False,
                                bg=PALETTE["panel"], highlightthickness=1,
                                highlightbackground=PALETTE["line"])
        self._list.bind("<<ListboxSelect>>", lambda e: self._add_selected())
        self._list_shown = False

        self._redraw_chips()

    # --- suggestions ---------------------------------------------------

    def set_suggestions(self, suggestions: Iterable[str]):
        self._suggestions = sorted(set(suggestions))

    def _on_key(self, event):
        if event.keysym in ("Return", "Escape"):
            if event.keysym == "Escape":
                self._hide_list()
            return
        typed = self.var.get().strip().lower()
        matches = [s for s in self._suggestions
                   if typed in s.lower() and s not in self._tags]
        if not typed or not matches:
            self._hide_list()
            return
        self._list.delete(0, "end")
        for match in matches[:50]:
            self._list.insert("end", match)
        if not self._list_shown:
            self._list.pack(fill="x", anchor="w", pady=(2, 0))
            self._list_shown = True

    def _hide_list(self):
        if self._list_shown:
            self._list.forget()
            self._list_shown = False

    # --- adding / removing ---------------------------------------------

    def _add_selected(self):
        picks = self._list.curselection()
        if picks:
            self.add(self._list.get(picks[0]))

    def _add_typed(self):
        self.add(self.var.get())

    def add(self, tag: str):
        tag = (tag or "").strip()
        if not tag or tag in self._tags:
            return
        self._tags.append(tag)
        self.var.set("")
        self._hide_list()
        self._redraw_chips()
        if self._on_change:
            self._on_change()

    def remove(self, tag: str):
        if tag in self._tags:
            self._tags.remove(tag)
            self._redraw_chips()
            if self._on_change:
                self._on_change()

    def _redraw_chips(self):
        for child in self._chips.winfo_children():
            child.destroy()
        if not self._tags:
            tk.Label(self._chips, text="no tags", font=SMALL, bg=PALETTE["bg"],
                     fg=PALETTE["dim"]).pack(side="left")
            return
        for tag in self._tags:
            chip = tk.Frame(self._chips, bg=PALETTE["chip"], padx=5, pady=1)
            chip.pack(side="left", padx=(0, 4), pady=1)
            tk.Label(chip, text=tag, font=SMALL, bg=PALETTE["chip"],
                     fg=PALETTE["text"]).pack(side="left")
            close = tk.Label(chip, text="×", font=SMALL, bg=PALETTE["chip"],
                             fg=PALETTE["dim"], cursor="hand2")
            close.pack(side="left", padx=(4, 0))
            close.bind("<Button-1>", lambda e, t=tag: self.remove(t))

    # --- value ----------------------------------------------------------

    def get(self) -> list[str]:
        return list(self._tags)

    def set(self, tags: Iterable[str] | None):
        self._tags = [t for t in (tags or []) if t]
        self._redraw_chips()


class HoverCard:
    """A borderless panel that follows the cursor over a widget.

    Used on the pack list: hovering a pack shows what it actually is —
    tier, price, stock, its slots, and how it relates to other packs — without
    having to click through every one of them to find the one you meant.
    """

    def __init__(self, widget, text_for, *, delay_ms: int = 350, width: int = 52):
        self.widget = widget
        self.text_for = text_for          # (event) -> str or None
        self.delay = delay_ms
        self.width = width
        self._window = None
        self._after = None
        self._key = None

        widget.bind("<Motion>", self._moved, add="+")
        widget.bind("<Leave>", lambda e: self.hide(), add="+")
        widget.bind("<Button-1>", lambda e: self.hide(), add="+")

    def _moved(self, event):
        key = self.widget.identify_row(event.y) if hasattr(self.widget, "identify_row") else None
        if key != self._key:
            self._key = key
            self.hide()
            if self._after:
                self.widget.after_cancel(self._after)
            self._after = self.widget.after(self.delay, lambda: self._show(event))

    def _show(self, event):
        text = None
        try:
            text = self.text_for(event)
        except Exception:
            text = None
        if not text:
            return
        self.hide()
        self._window = tk.Toplevel(self.widget)
        self._window.wm_overrideredirect(True)
        self._window.attributes("-topmost", True)
        frame = tk.Frame(self._window, bg=PALETTE["line"], padx=1, pady=1)
        frame.pack()
        tk.Label(frame, text=text, justify="left", anchor="w", font=SMALL,
                 bg=PALETTE["panel"], fg=PALETTE["text"], padx=9, pady=7,
                 wraplength=self.width * 7).pack()
        x = self.widget.winfo_rootx() + event.x + 24
        y = self.widget.winfo_rooty() + event.y + 18
        self._window.wm_geometry(f"+{x}+{y}")

    def hide(self):
        if self._window is not None:
            self._window.destroy()
            self._window = None


class IntField(ttk.Frame):
    """An integer entry that can also be empty, for fields where blank means
    'use the default' or 'unlimited'."""

    def __init__(self, parent, *, on_change=None, width: int = 8, blank_is_none: bool = False):
        super().__init__(parent)
        self._blank_is_none = blank_is_none
        self.var = tk.StringVar()
        entry = ttk.Entry(self, textvariable=self.var, width=width)
        entry.pack(side="left")
        if on_change:
            self.var.trace_add("write", lambda *_: on_change())

    def get(self):
        text = self.var.get().strip()
        if not text:
            return None if self._blank_is_none else 0
        try:
            return int(text)
        except ValueError:
            return None if self._blank_is_none else 0

    def set(self, value):
        self.var.set("" if value is None else str(value))


def labelled(parent, row: int, label: str, widget, hint: str = "") -> int:
    """label | widget | hint — the shape every field in the form uses."""
    ttk.Label(parent, text=label).grid(row=row, column=0, sticky="w", padx=(0, 8), pady=2)
    widget.grid(row=row, column=1, sticky="w", pady=2)
    if hint:
        tk.Label(parent, text=hint, font=SMALL, bg=PALETTE["bg"], fg=PALETTE["dim"]) \
            .grid(row=row, column=2, sticky="w", padx=(10, 0))
    return row + 1
