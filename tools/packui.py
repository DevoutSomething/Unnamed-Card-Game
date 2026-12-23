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

    def set_title(self, title: str):
        self._title = title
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


class DropdownList:
    """A scrollable list that floats under a widget.

    Shared by SearchCombo and TagBox. It is a borderless Toplevel rather than a
    frame in the form, because the form is a tall scrolling column — an inline
    list either gets clipped or shoves everything below it around as you type.

    Focus deliberately stays in the entry that owns it: the list is driven by
    the entry's Up/Down/Return bindings, so typing never stops going where the
    user is looking.
    """

    def __init__(self, owner: tk.Widget, on_pick: Callable[[str], None], rows: int = 10):
        self._owner = owner
        self._on_pick = on_pick
        self._rows = rows
        self._win: tk.Toplevel | None = None
        self.listbox: tk.Listbox | None = None
        self._items: list[str] = []

    @property
    def visible(self) -> bool:
        return self._win is not None

    @property
    def items(self) -> list[str]:
        return list(self._items)

    def show(self, items: Sequence[str], current: str | None = None):
        """Show exactly these items, or hide if there are none. `current` starts
        highlighted (the first one does otherwise)."""
        items = list(items)
        self._items = items
        if not items:
            self.hide()
            return
        if self._win is None:
            self._build()
        self.listbox.delete(0, "end")
        for item in items:
            self.listbox.insert("end", item)
        at = items.index(current) if current in items else 0
        self.listbox.selection_clear(0, "end")
        self.listbox.selection_set(at)
        self.listbox.activate(at)
        self.listbox.see(at)
        self._place()

    def _build(self):
        self._win = tk.Toplevel(self._owner)
        self._win.wm_overrideredirect(True)
        self._win.attributes("-topmost", True)
        frame = tk.Frame(self._win, bg=PALETTE["line"], bd=0)
        frame.pack(fill="both", expand=True)
        self.listbox = tk.Listbox(frame, font=BODY, exportselection=False,
                                  activestyle="none", bd=0, highlightthickness=0,
                                  bg=PALETTE["panel"], fg=PALETTE["text"],
                                  selectbackground=PALETTE["chip"],
                                  selectforeground=PALETTE["text"])
        bar = ttk.Scrollbar(frame, orient="vertical", command=self.listbox.yview)
        self.listbox.configure(yscrollcommand=bar.set)
        self.listbox.pack(side="left", fill="both", expand=True, padx=1, pady=1)
        bar.pack(side="right", fill="y", padx=(0, 1), pady=1)
        self.listbox.bind("<ButtonRelease-1>", lambda e: self._pick_clicked())
        self.listbox.bind("<Motion>", self._hover)

    def _hover(self, event):
        index = self.listbox.nearest(event.y)
        self.listbox.selection_clear(0, "end")
        self.listbox.selection_set(index)

    def _place(self):
        owner = self._owner
        height = min(len(self._items), self._rows)
        self.listbox.configure(height=height)
        self._win.update_idletasks()
        x = owner.winfo_rootx()
        y = owner.winfo_rooty() + owner.winfo_height()
        width = max(owner.winfo_width(), 160)
        self._win.wm_geometry(f"{width}x{self._win.winfo_reqheight()}+{x}+{y}")
        self._win.deiconify()
        self._win.lift()

    def hide(self):
        if self._win is not None:
            self._win.destroy()
            self._win = None
            self.listbox = None

    # --- keyboard, driven from the entry that owns us -------------------

    def move(self, delta: int):
        if not self.visible:
            return
        current = self.current_index() or 0
        index = max(0, min(len(self._items) - 1, current + delta))
        self.listbox.selection_clear(0, "end")
        self.listbox.selection_set(index)
        self.listbox.activate(index)
        self.listbox.see(index)

    def current_index(self) -> int | None:
        if not self.visible:
            return None
        picks = self.listbox.curselection()
        return picks[0] if picks else None

    def current(self) -> str | None:
        index = self.current_index()
        return self._items[index] if index is not None else None

    def pick_current(self) -> bool:
        """Accept the highlighted row. False when there was nothing to accept."""
        value = self.current()
        if value is None:
            return False
        self.hide()
        self._on_pick(value)
        return True

    def _pick_clicked(self):
        value = self.current()
        if value is not None:
            self.hide()
            self._on_pick(value)


class SearchCombo(ttk.Frame):
    """A dropdown you can type into to narrow the list.

    An entry, a ▾ to browse, and a scrollable list under it. Typing filters the
    list in place — searching narrows what you scroll, it does not replace it —
    so a long vocabulary (every card id, every ability) stays usable without
    knowing what you are looking for.

    The value is restricted to the vocabulary unless `free_text`; a half-typed
    value snaps to the best match when focus leaves, so the form can never hold
    junk. Pass `textvariable` to drive a StringVar the caller already owns.
    """

    def __init__(self, parent, values: Sequence[str], *, on_change: Callable[[], None] | None = None,
                 allow_blank: bool = True, blank_label: str = "(none)",
                 free_text: bool = False, width: int = 22,
                 textvariable: tk.StringVar | None = None, rows: int = 10):
        super().__init__(parent)
        self._all = list(values)
        self._allow_blank = allow_blank
        self._blank = blank_label
        self._free_text = free_text
        self._on_change = on_change
        self._quiet = False

        self.var = textvariable if textvariable is not None else tk.StringVar()
        self.entry = ttk.Entry(self, textvariable=self.var, width=width)
        self.entry.pack(side="left", fill="x", expand=True)
        self._arrow = ttk.Button(self, text="▾", width=2, command=self.toggle)
        self._arrow.pack(side="left")

        self.drop = DropdownList(self.entry, self._picked, rows=rows)

        self.entry.bind("<KeyRelease>", self._on_key)
        self.entry.bind("<Down>", lambda e: (self._open_all() if not self.drop.visible
                                             else self.drop.move(1), "break")[1])
        self.entry.bind("<Up>", lambda e: (self.drop.move(-1), "break")[1])
        self.entry.bind("<Return>", self._on_return)
        self.entry.bind("<Escape>", lambda e: (self.drop.hide(), "break")[1])
        self.entry.bind("<Button-1>", lambda e: self._open_all())
        self.entry.bind("<FocusOut>", lambda e: self.after(140, self._focus_left))
        self.bind("<Destroy>", lambda e: self.drop.hide())

        if allow_blank and textvariable is None:
            self.var.set(blank_label)

    # --- the list ------------------------------------------------------

    def _choices(self) -> list[str]:
        # NB: not _options - tkinter's Widget._options(cnf) is internal and
        # overriding it breaks widget construction with a confusing TypeError.
        return ([self._blank] if self._allow_blank else []) + self._all

    def matching(self, typed: str) -> list[str]:
        """What the list shows for this search text. Blank shows everything, so
        the dropdown is browsable as well as searchable."""
        typed = (typed or "").strip().lower()
        if not typed or typed == self._blank.lower():
            return self._choices()
        return [v for v in self._choices() if typed in v.lower()]

    def toggle(self):
        if self.drop.visible:
            self.drop.hide()
        else:
            self._open_all()
            self.entry.focus_set()

    def _open_all(self):
        """Every choice, not just the ones matching what's already picked:
        opening the list is browsing, and typing is what narrows it."""
        self.drop.show(self._choices(), current=self.var.get().strip())

    def _on_key(self, event):
        # Navigation is handled by its own bindings; re-filtering here would
        # make the list jump out from under the arrow keys.
        if event.keysym in ("Up", "Down", "Return", "Escape", "Tab"):
            return
        self.drop.show(self.matching(self.var.get()))

    def _on_return(self, _event):
        if not self.drop.pick_current():
            self._settle()
        return "break"

    def _picked(self, value: str):
        self._set_quiet(value)
        self._changed()

    def _focus_left(self):
        self.drop.hide()
        self._settle()

    # --- value ---------------------------------------------------------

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
        if self._on_change and not self._quiet:
            self._on_change()

    def get(self) -> str | None:
        value = self.var.get().strip()
        if not value or (self._allow_blank and value == self._blank):
            return None
        return value

    def set(self, value):
        self._set_quiet(value if value else (self._blank if self._allow_blank else ""))

    def set_values(self, values: Iterable[str]):
        self._all = list(values)
        if self.drop.visible:
            self.drop.show(self.matching(self.var.get()))


class TagBox(ttk.Frame):
    """Tags as chips, added by searching a known list.

    Typing filters the suggestions; clicking one (or pressing Enter) adds it as
    a chip, and each chip has an x. The ▾ browses the whole vocabulary, because
    searching is no help when you don't know what is in there. Free text is
    allowed — the list is a convenience, not a vocabulary — because tags across
    cards and packs are free-form and a new one has to be typeable the first
    time.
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
        self.entry.bind("<Return>", self._on_return)
        self.entry.bind("<Down>", lambda e: (self._browse() if not self.drop.visible
                                             else self.drop.move(1), "break")[1])
        self.entry.bind("<Up>", lambda e: (self.drop.move(-1), "break")[1])
        self.entry.bind("<Escape>", lambda e: (self.drop.hide(), "break")[1])
        self.entry.bind("<FocusOut>", lambda e: self.after(150, self._hide_list))
        ttk.Button(entry_row, text="▾", width=2, command=self._toggle).pack(side="left", padx=(4, 0))
        ttk.Button(entry_row, text="+", width=3, command=self._add_typed).pack(side="left", padx=(4, 0))

        # Floats under the entry rather than sitting in the form: the pack form
        # is a tall scrolling column, and an inline list either gets clipped or
        # shoves everything below it around as you type.
        self.drop = DropdownList(self.entry, self.add)
        self.bind("<Destroy>", lambda e: self.drop.hide())

        self._redraw_chips()

    # --- suggestions ---------------------------------------------------

    def set_suggestions(self, suggestions: Iterable[str]):
        self._suggestions = sorted(set(suggestions))

    def matching(self, typed: str) -> list[str]:
        """Suggestions this search text leaves, minus the ones already added.
        Blank text shows everything, so the ▾ is a real browse."""
        typed = (typed or "").strip().lower()
        return [s for s in self._suggestions
                if typed in s.lower() and s not in self._tags]

    def _on_key(self, event):
        if event.keysym in ("Return", "Escape", "Up", "Down", "Tab"):
            return
        typed = self.var.get().strip()
        # Nothing typed = nothing suggested, as before: an always-open list over
        # every tag in the game would be in the way while you type a new one.
        self.drop.show(self.matching(typed) if typed else [])

    def _on_return(self, _event):
        if not self.drop.pick_current():
            self._add_typed()
        return "break"

    def _browse(self):
        self.drop.show(self.matching(self.var.get()))

    def _toggle(self):
        if self.drop.visible:
            self.drop.hide()
        else:
            self._browse()
            self.entry.focus_set()

    def _hide_list(self):
        self.drop.hide()

    # --- adding / removing ---------------------------------------------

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
