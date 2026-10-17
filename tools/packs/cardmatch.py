"""Which cards a pack slot can actually roll — the Python mirror of
Assets/Scripts/Core/Packs/CardFilter.Matches, plus the hero-pool rule it defers
to (CardPoolRoller.ClassifyForPlayer).

Why it exists: a filter that matches nothing is completely silent. The roller
does not substitute — a slot that matches nothing comes back EMPTY and raises a
PackContentWarningEvent — so the only way to find out used to be opening the
pack in game or running the F1 simulator. Pack Studio can answer it while you
type instead, but only if it answers the same way the game does.

Two things this deliberately cannot judge, because they depend on a live player
rather than the catalog: `allow_in_deck` / `only_in_deck` (what they already
own) and `energy_at_most_my_max` (what they could play right now). They are
reported by `ignored_fields` so the GUI can say the count is an upper bound
rather than quietly lying.

Kept in step with the C# by tools/packs/selftest.py and by the headless pool
audit, which runs the REAL CardFilter over the REAL cards and compares.
"""

from __future__ import annotations

from typing import Iterable, Sequence

from . import model

#: Filter fields this module cannot evaluate from the catalog alone.
PLAYER_ONLY_FIELDS = ("allow_in_deck", "only_in_deck", "energy_at_most_my_max")

TOKEN_TAG = "token"


# ---------------------------------------------------------------------------
# the hero pool (CardPoolRoller.ClassifyForPlayer)
# ---------------------------------------------------------------------------

def real_archetypes(entry: dict) -> list[str]:
    """Non-Colorless archetypes, de-duplicated. Colorless means "no class", so
    it never counts toward a match."""
    out = []
    for a in entry.get("archetypes") or []:
        if a != model.COLORLESS and a not in out:
            out.append(a)
    return out


def sharing_of(card: dict) -> str:
    """Which sharing shape a card is — the mirror of CardDefinition.Sharing.

    Decided in the order eligibility actually is: signing wins outright, then a
    card with no real class is universal, then the class count and the match
    mode settle it. Every card is exactly one shape, which is what lets a slot
    ask for a SET of them and have them union.
    """
    if card.get("heroes"):
        return model.SIGNED
    classes = real_archetypes(card)
    if not classes:
        return model.UNIVERSAL
    if len(classes) == 1:
        return model.ONE_CLASS
    return (model.CROSS_CLASS
            if card.get("archetypeMatch", model.MATCH_ALL) == model.MATCH_ANY
            else model.HERO_DEFINING)


def in_hero_pool(card: dict, hero: dict) -> bool:
    """Whether this hero could ever be offered this card.

    Signing wins outright; a card with no real class is neutral; otherwise the
    card's own archetypeMatch decides whether the hero needs ALL of its classes
    or just one.
    """
    if card.get("heroes"):
        return hero.get("heroId") in card["heroes"]
    wanted = real_archetypes(card)
    if not wanted:
        return True
    has = real_archetypes(hero)
    if card.get("archetypeMatch", model.MATCH_ALL) == model.MATCH_ANY:
        return any(a in has for a in wanted)
    return all(a in has for a in wanted)


# ---------------------------------------------------------------------------
# the filter itself
# ---------------------------------------------------------------------------

def _rank(rarity: str) -> int:
    return model.RARITIES.index(rarity) if rarity in model.RARITIES else 0


def matches(flt: model.Filter, card: dict, hero: dict | None = None) -> bool:
    """One card against one filter, in the same order the C# checks them."""
    tags = card.get("tags") or []
    if TOKEN_TAG in tags and not flt.allow_tokens:
        return False

    rarity = _rank(card.get("rarity", model.COMMON))
    if flt.rarity is not None and rarity != _rank(flt.rarity):
        return False
    if flt.rarity_at_least is not None and rarity < _rank(flt.rarity_at_least):
        return False
    if flt.rarity_at_most is not None and rarity > _rank(flt.rarity_at_most):
        return False

    is_spell = card.get("type") == "spell"
    if flt.kind == model.GUY and is_spell:
        return False
    if flt.kind == model.SPELL and not is_spell:
        return False

    # --- class ---
    if flt.hero_pool and hero is not None and not in_hero_pool(card, hero):
        return False
    if flt.neutral_only and real_archetypes(card):
        return False
    if flt.sharing_any and sharing_of(card) not in flt.sharing_any:
        return False
    arch = set(card.get("archetypes") or [])
    if flt.archetypes_any and not arch & set(flt.archetypes_any):
        return False
    if not set(flt.archetypes_all) <= arch:
        return False
    if arch & set(flt.archetypes_none):
        return False

    # --- signing ---
    signed = bool(card.get("heroes"))
    if flt.unsigned_only and signed:
        return False
    if flt.hero and flt.hero not in (card.get("heroes") or []):
        return False
    if flt.signed_to_me:
        if hero is None or hero.get("heroId") not in (card.get("heroes") or []):
            return False

    # --- tribe / tags ---
    tribes = set(card.get("tribes") or [])
    if flt.tribes_any and not tribes & set(flt.tribes_any):
        return False
    if not set(flt.tribes_all) <= tribes:
        return False
    if tribes & set(flt.tribes_none):
        return False
    tagset = set(tags)
    if flt.tags_any and not tagset & set(flt.tags_any):
        return False
    if not set(flt.tags_all) <= tagset:
        return False
    if tagset & set(flt.tags_none):
        return False

    # --- named ---
    if flt.card_ids and card.get("cardId") not in flt.card_ids:
        return False
    if card.get("cardId") in flt.exclude_card_ids:
        return False

    # --- energy ---
    energy = card.get("energyCost", 0)
    if flt.energy is not None and energy != flt.energy:
        return False
    if flt.energy_min is not None and energy < flt.energy_min:
        return False
    if flt.energy_max is not None and energy > flt.energy_max:
        return False

    # --- body. Only guys have stats or abilities, so any stat requirement
    # rules spells out rather than silently passing them. ---
    wants_body = (flt.attack_min is not None or flt.health_min is not None
                  or flt.total_stat_min is not None or bool(flt.has_ability))
    if wants_body:
        if is_spell:
            return False
        attack = card.get("baseAttack", 0)
        health = card.get("baseHealth", 0)
        if flt.attack_min is not None and attack < flt.attack_min:
            return False
        if flt.health_min is not None and health < flt.health_min:
            return False
        if flt.total_stat_min is not None and attack + health < flt.total_stat_min:
            return False
        if flt.has_ability and not any(
                a.get("id") == flt.has_ability for a in (card.get("abilities") or [])):
            return False

    # --- price ---
    gold = card.get("goldCost", 0)
    if flt.gold_min is not None and gold < flt.gold_min:
        return False
    if flt.gold_max is not None and gold > flt.gold_max:
        return False

    return True


def matching(flt: model.Filter, cards: Sequence[dict],
             hero: dict | None = None) -> list[dict]:
    """Every card in `cards` this filter can roll, for one hero (or ignoring the
    hero pool when `hero` is None)."""
    return [c for c in cards if matches(flt, c, hero)]


def ignored_fields(flt: model.Filter) -> list[str]:
    """Filter fields set on this slot that only a live player could decide, so
    a catalog-only count is an upper bound."""
    return [name for name in PLAYER_ONLY_FIELDS
            if getattr(flt, name) != model.Filter.__dataclass_fields__[name].default]


def per_hero(flt: model.Filter, cards: Sequence[dict],
             heroes: Iterable[dict]) -> dict[str, int]:
    """How many cards this filter matches for each hero, by hero id. Only
    interesting when the filter reads the hero at all."""
    return {h["heroId"]: len(matching(flt, cards, h)) for h in heroes}


def reads_the_hero(flt: model.Filter) -> bool:
    return bool(flt.hero_pool or flt.signed_to_me)


def describe(flt: model.Filter, cards: Sequence[dict],
             heroes: Sequence[dict]) -> tuple[str, str]:
    """A one-line answer to "what can this slot actually roll?", plus a severity
    of "ok" / "warn" / "bad" for the GUI to colour it with.

    `bad` means the slot rolls NOTHING — not a style problem: the roller leaves
    the slot empty and raises a content warning rather than substituting.
    """
    total = len([c for c in cards if TOKEN_TAG not in (c.get("tags") or [])
                 or flt.allow_tokens])

    if reads_the_hero(flt) and heroes:
        counts = per_hero(flt, cards, heroes)
        low, high = min(counts.values()), max(counts.values())
        empty = [h for h, n in counts.items() if n == 0]
        if high == 0:
            return (f"nothing matches, for any hero — this slot rolls NOTHING "
                    f"and raises a content warning", "bad")
        span = f"{low}" if low == high else f"{low}-{high}"
        text = f"matches {span} of {total} card(s), depending on hero"
        if empty:
            return text + f"  —  NOTHING for {', '.join(sorted(empty))}", "bad"
        return text, "ok" if low > 2 else "warn"

    found = len(matching(flt, cards))
    if found == 0:
        return ("nothing matches — this slot rolls NOTHING and raises a "
                "content warning", "bad")
    return f"matches {found} of {total} card(s)", "ok" if found > 2 else "warn"
