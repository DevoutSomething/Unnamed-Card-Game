#!/usr/bin/env python3
"""Card authoring CLI. The JSON files in Assets/GameData/cards are the source of
truth for card data; this tool creates/edits/validates them. After editing, run
"Cards > Pipeline > Import All" inside Unity to bake JSON into game assets.

Examples:
    python tools/cards.py new guy goblin_02 --name "Big Goblin" --attack 3 --health 2
    python tools/cards.py set goblin_02 goldCost=4 description="Angrier."
    python tools/cards.py batch --filter rarity=Common type=guy --set baseHealth+=1
    python tools/cards.py list --filter type=guy
    python tools/cards.py validate
    python tools/cards.py art              # which cards still need artwork
    python tools/cards.py rename goblin_02 goblin_big_01

Costing moved out: run `python tools/cost_check.py` for the power-budget
audit. Its dials live in abilities.json (per ability) and tools/costing.json.
"""
import argparse
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CARDS_DIR = ROOT / "Assets" / "GameData" / "cards"
ART_DIR = ROOT / "Assets" / "GameData" / "art" / "cards"
ABILITIES_PATH = ROOT / "Assets" / "GameData" / "abilities.json"
HEROES_PATH = ROOT / "Assets" / "GameData" / "heroes.json"
PORTRAIT_DIR = ROOT / "Assets" / "Resources" / "UI" / "heroes"   # {heroId}__{skinId}.png
SKINS_PATH = ROOT / "Assets" / "GameData" / "skins.json"

RARITIES = ["Common", "Rare", "Epic", "Mythic", "Legendary"]
ARCHETYPES = ["Colorless", "Tank", "Bruiser", "Assassin", "Mage", "Healer"]
ARCHETYPE_MATCHES = ["All", "Any"]
TYPES = ["guy", "spell"]
CARD_ID_RE = re.compile(r"^[a-z0-9_]+$")

# field name -> (python type, default). Lists are comma-separated on the CLI.
FIELDS = {
    "cardId": (str, None),
    "type": (str, None),
    "displayName": (str, ""),
    "energyCost": (int, 0),
    "goldCost": (int, 0),
    "description": (str, ""),
    "rarity": (str, "Common"),
    "archetypes": (list, []),
    "archetypeMatch": (str, "All"),
    "tags": (list, []),
    "baseAttack": (int, 0),   # guy-only fields below (kept flat; ignored for spells)
    "baseHealth": (int, 1),
    "abilities": (list, []),
    "killRewardGold": (int, 0),
}
GUY_ONLY = ["baseAttack", "baseHealth", "abilities", "killRewardGold"]

# Settable like the rest, but `new` doesn't write them out: most cards have neither.
OPTIONAL_FIELDS = {
    "sacrifice": (int, 0),               # spell-only; 1 = also kill one of your own guys
    "summonEachLaneCardId": (str, ""),   # spell-only; a guy for each of your lanes with room
}
SETTABLE = {**FIELDS, **OPTIONAL_FIELDS}


def load_all():
    cards = {}
    for path in sorted(CARDS_DIR.glob("*.json")):
        with open(path, encoding="utf-8") as f:
            cards[path] = json.load(f)
    return cards


def save(path, card):
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(card, f, indent=4)
        f.write("\n")


def parse_abilities(raw):
    """'armored:1,thorns:2' (or bare 'armored', x defaults to 1) -> [{'id':..., 'x':...}]."""
    result = []
    for part in raw.split(","):
        part = part.strip()
        if not part:
            continue
        ability_id, _, x = part.partition(":")
        try:
            result.append({"id": ability_id.strip(), "x": int(x) if x else 1})
        except ValueError:
            die(f"bad ability '{part}' (use id or id:x, e.g. armored:2)")
    return result


def load_ability_defs():
    """abilityId -> definition dict from abilities.json, or {} if the file is missing."""
    if not ABILITIES_PATH.exists():
        return {}
    with open(ABILITIES_PATH, encoding="utf-8") as f:
        return {a["abilityId"]: a for a in json.load(f).get("abilities", [])}


def coerce(field, raw):
    """Parse a CLI string into the field's type."""
    if field not in SETTABLE:
        die(f"unknown field '{field}' (valid: {', '.join(SETTABLE)})")
    if field == "abilities":
        return parse_abilities(raw)
    ftype, _ = SETTABLE[field]
    if ftype is int:
        try:
            return int(raw)
        except ValueError:
            die(f"{field} expects an integer, got '{raw}'")
    if ftype is list:
        return [v.strip() for v in raw.split(",") if v.strip()]
    return raw


def apply_assignment(card, expr):
    """Apply one key=value / key+=n / key-=n expression to a card dict."""
    m = re.match(r"^(\w+)(\+=|-=|=)(.*)$", expr, re.DOTALL)
    if not m:
        die(f"bad assignment '{expr}' (use field=value, field+=n, field-=n)")
    field, op, raw = m.groups()
    if op == "=":
        card[field] = coerce(field, raw)
    else:
        if SETTABLE.get(field, (None,))[0] is not int:
            die(f"'{op}' only works on integer fields, not '{field}'")
        delta = coerce(field, raw)
        card[field] = card.get(field, 0) + (delta if op == "+=" else -delta)


def matches(card, filters):
    """filters: list of 'field=value' strings; lists match if they contain the value."""
    for expr in filters:
        field, _, value = expr.partition("=")
        actual = card.get(field)
        if field == "abilities":
            if value not in [a.get("id") for a in actual or [] if isinstance(a, dict)]:
                return False
        elif isinstance(actual, list):
            if value not in actual:
                return False
        elif str(actual) != value:
            return False
    return True


def die(msg):
    print(f"error: {msg}", file=sys.stderr)
    sys.exit(1)


def path_for(card_id):
    return CARDS_DIR / f"{card_id}.json"


# ---------------------------------------------------------------- commands

def cmd_new(args):
    card_id = args.cardId
    if not CARD_ID_RE.match(card_id):
        die("cardId must be lowercase letters, digits, and underscores (e.g. goblin_01)")
    path = path_for(card_id)
    if path.exists():
        die(f"{path.name} already exists (use 'set' to edit it)")
    card = {f: default for f, (_, default) in FIELDS.items()}
    card["cardId"] = card_id
    card["type"] = args.card_type
    card["displayName"] = args.name or card_id.replace("_", " ").title()
    if args.energy is not None:
        card["energyCost"] = args.energy
    if args.gold is not None:
        card["goldCost"] = args.gold
    if args.rarity:
        card["rarity"] = args.rarity
    if args.archetypes:
        card["archetypes"] = coerce("archetypes", args.archetypes)
    if args.desc:
        card["description"] = args.desc
    if args.card_type == "guy":
        if args.attack is not None:
            card["baseAttack"] = args.attack
        if args.health is not None:
            card["baseHealth"] = args.health
    for expr in args.set or []:
        apply_assignment(card, expr)
    CARDS_DIR.mkdir(parents=True, exist_ok=True)
    save(path, card)
    print(f"created {path.relative_to(ROOT)}")
    warn_card(card)


def cmd_set(args):
    path = path_for(args.cardId)
    if not path.exists():
        die(f"no card '{args.cardId}' (looked for {path.relative_to(ROOT)})")
    with open(path, encoding="utf-8") as f:
        card = json.load(f)
    for expr in args.assignments:
        if expr.split("=")[0].rstrip("+-") == "cardId":
            die("use the 'rename' command to change a cardId")
        apply_assignment(card, expr)
    save(path, card)
    print(f"updated {path.relative_to(ROOT)}")
    warn_card(card)


def cmd_batch(args):
    touched = 0
    for path, card in load_all().items():
        if not matches(card, args.filter or []):
            continue
        for expr in args.set:
            if expr.split("=")[0].rstrip("+-") == "cardId":
                die("batch cannot change cardId")
            apply_assignment(card, expr)
        save(path, card)
        touched += 1
        print(f"updated {card['cardId']}")
    print(f"{touched} card(s) updated")


def cmd_list(args):
    rows = [c for _, c in load_all().items() if matches(c, args.filter or [])]
    if not rows:
        print("no cards match")
        return
    fmt = "{:<16} {:<6} {:<20} {:>3}E {:>3}G {:<10} {}"
    print(fmt.format("cardId", "type", "displayName", "", "", "rarity", "stats"))
    for c in rows:
        stats = f"{c.get('baseAttack')}/{c.get('baseHealth')}" if c.get("type") == "guy" else "-"
        print(fmt.format(c["cardId"], c["type"], c["displayName"][:20],
                         c["energyCost"], c["goldCost"], c["rarity"], stats))
    print(f"{len(rows)} card(s)")


def cmd_rename(args):
    old, new = args.old, args.new
    if not CARD_ID_RE.match(new):
        die("new cardId must be lowercase letters, digits, and underscores")
    old_path, new_path = path_for(old), path_for(new)
    if not old_path.exists():
        die(f"no card '{old}'")
    if new_path.exists():
        die(f"'{new}' already exists")
    with open(old_path, encoding="utf-8") as f:
        card = json.load(f)
    card["cardId"] = new
    save(new_path, card)
    old_path.unlink()
    moved = 0
    if ART_DIR.exists():
        for png in ART_DIR.glob(f"{old}__*.png"):
            png.rename(ART_DIR / png.name.replace(f"{old}__", f"{new}__", 1))
            moved += 1
    import carddata as cd
    skins = cd.skins_of(old)
    if skins:
        cd.save_skins_of(new, skins)
        cd.save_skins_of(old, {})
    print(f"renamed {old} -> {new} ({moved} art file(s) moved, {len(skins)} skin(s) updated)")
    print("note: any saved decks/instances referencing the old id will break; "
          "in Unity, delete the old .asset via Cards > Pipeline > Import All (it flags orphans).")


def warn_card(card):
    for w in card_problems(card, set(load_ability_defs())):
        print(f"  warning: {w}")


def card_problems(card, ability_ids=None):
    problems = []
    for a in card.get("abilities", []):
        if not isinstance(a, dict) or not a.get("id"):
            problems.append(f'bad ability entry {a!r} (expected {{"id": "...", "x": n}})')
            continue
        if not isinstance(a.get("x", 1), int) or a.get("x", 1) < 0:
            problems.append(f"ability '{a['id']}' has bad magnitude x={a.get('x')!r}")
        if ability_ids is not None and a["id"] not in ability_ids:
            problems.append(f"unknown ability '{a['id']}' (not in abilities.json)")
    cid = card.get("cardId", "")
    if not CARD_ID_RE.match(cid or ""):
        problems.append(f"bad cardId '{cid}'")
    if card.get("type") not in TYPES:
        problems.append(f"type must be one of {TYPES}, got '{card.get('type')}'")
    if card.get("rarity") not in RARITIES:
        problems.append(f"rarity must be one of {RARITIES}, got '{card.get('rarity')}'")
    for a in card.get("archetypes", []):
        if a not in ARCHETYPES:
            problems.append(f"unknown archetype '{a}' (valid: {ARCHETYPES})")
    if card.get("archetypeMatch", "All") not in ARCHETYPE_MATCHES:
        problems.append(f"archetypeMatch must be one of {ARCHETYPE_MATCHES}, "
                        f"got '{card.get('archetypeMatch')}'")
    if not card.get("displayName"):
        problems.append("displayName is empty")
    for marker in re.findall(r"\{[^}]*\}?", card.get("description") or ""):
        if marker != "{name}":
            problems.append(f"description has '{marker}'; the only marker the game fills in is {{name}}")
    for f in ("energyCost", "goldCost", "baseAttack", "baseHealth", "killRewardGold"):
        if isinstance(card.get(f), int) and card[f] < 0:
            problems.append(f"{f} is negative")
    if card.get("type") == "guy" and card.get("baseHealth", 0) <= 0:
        problems.append("a guy needs baseHealth >= 1")
    if card.get("type") == "spell":
        for f in GUY_ONLY:
            _, default = FIELDS[f]
            if f != "baseHealth" and card.get(f, default) != default:
                problems.append(f"spell has guy-only field '{f}' set (ignored in game)")
        # destroy: kills the target guy outright. It needs a guy to aim at — a
        # hero target (AnyCharacter) would cast and destroy nothing.
        if card.get("destroy") and card.get("spellTarget") not in ("AnyGuy", "FriendlyGuy"):
            problems.append("destroy needs spellTarget AnyGuy or FriendlyGuy "
                            f"(got '{card.get('spellTarget', 'None')}')")
        if card.get("destroyStatLimit") and not card.get("destroy"):
            problems.append("destroyStatLimit does nothing without destroy")
        if isinstance(card.get("destroyStatLimit"), int) and card["destroyStatLimit"] < 0:
            problems.append("destroyStatLimit is negative (0 = any guy)")
        # An int, not true/false: Unity reads this file into an int field.
        sacrifice = card.get("sacrifice", 0)
        if type(sacrifice) is not int or sacrifice not in (0, 1):
            problems.append(f"sacrifice must be 0 or 1, got {sacrifice!r}")
    return problems


def summon_problem(card, types_by_id):
    """What's wrong with a spell's summonEachLaneCardId, or None. Needs every
    card's type (cardId -> "guy"/"spell"), so card_problems can't do it alone."""
    ref = card.get("summonEachLaneCardId")
    if not ref:
        return None
    if ref not in types_by_id:
        return f"summonEachLaneCardId '{ref}' is not a card"
    if types_by_id[ref] != "guy":
        return f"summonEachLaneCardId '{ref}' is not a guy, so it can't go in a lane"
    return None


def load_heroes():
    try:
        with open(HEROES_PATH, encoding="utf-8") as f:
            return json.load(f).get("heroes", [])
    except (OSError, json.JSONDecodeError):
        return []


def real_archetypes(entry):
    """Non-Colorless archetypes, de-duplicated. Colorless is "no class"."""
    out = []
    for a in entry.get("archetypes") or []:
        if a != "Colorless" and a not in out:
            out.append(a)
    return out


def heroes_offered(card, heroes):
    """Which heroes can be offered this card — a mirror of
    CardPoolRoller.ClassifyForPlayer. Signing wins over archetypes; a card with
    no real archetype is neutral; otherwise archetypeMatch decides whether the
    hero needs ALL of the card's classes or just one."""
    if "token" in (card.get("tags") or []):
        return []
    if card.get("heroes"):
        return [h["heroId"] for h in heroes if h["heroId"] in card["heroes"]]
    wanted = real_archetypes(card)
    if not wanted:
        return [h["heroId"] for h in heroes]
    any_of = card.get("archetypeMatch", "All") == "Any"
    out = []
    for h in heroes:
        has = real_archetypes(h)
        if (any(a in has for a in wanted) if any_of else all(a in has for a in wanted)):
            out.append(h["heroId"])
    return out


def pool_problems(card, heroes):
    """Errors and warnings about who can actually be dealt this card.

    A card nobody can be offered loads fine, costs nothing and never appears —
    exactly the kind of silence this repo tries not to have. The warning is for
    the genuinely ambiguous case: two classes on one card mean completely
    different things under All and Any, so the file should say which.
    """
    if not heroes or "token" in (card.get("tags") or []):
        return [], []
    errors, warnings = [], []
    reach = heroes_offered(card, heroes)
    wanted = real_archetypes(card)
    if not reach:
        if card.get("heroes"):
            errors.append(f"signed to {card['heroes']}, which no hero in heroes.json matches")
        else:
            errors.append(
                f"no hero can be offered this: archetypeMatch 'All' needs one hero with "
                f"ALL of {wanted}, and none has them. Use \"archetypeMatch\": \"Any\" to "
                f"share it across those classes instead.")
    elif len(wanted) > 1 and "archetypeMatch" not in card and not card.get("heroes"):
        warnings.append(
            f"lists {len(wanted)} classes {wanted} but doesn't say archetypeMatch; "
            f"defaulting to 'All', so only {reach} can get it")

    # Colorless means "no class", so every reader strips it before deciding
    # anything. Beside a real class it is pure noise, and now that a card states
    # HOW its classes are read it is noise that looks like the sharing switch.
    if wanted and "Colorless" in (card.get("archetypes") or []):
        warnings.append(
            "has Colorless beside a real class; Colorless means 'no class' and is "
            "always stripped, so drop it (use archetypeMatch to widen a card)")
    return errors, warnings


def text_warnings(card, abilities):
    """The card prints its abilities by itself, so a description that lists them
    too says everything twice; and an effect that isn't an ability only gets
    mentioned if the description does it. `abilities` is id -> definition."""
    warnings = []
    text = card.get("description") or ""
    for ref in card.get("abilities") or []:
        name = (abilities.get(ref.get("id")) or {}).get("displayName")
        if name and re.search(rf"\b{re.escape(name)}\b", text):
            warnings.append(f"description repeats '{name}', which the card already prints by itself")
    if not text.strip():
        if card.get("type") == "spell":
            warnings.append("no description, so the card doesn't say what the spell does")
        elif (card.get("conjure") or {}).get("count"):
            warnings.append("no description, so the card doesn't mention its conjure")
    return warnings


def starter_deck_problems(heroes, card_ids):
    """Starter decks naming a card that doesn't exist. The game skips an unknown
    id without a word, so that hero would just start with a short deck."""
    problems = []
    for hero in heroes:
        for entry in hero.get("baseDeck") or []:
            if entry.get("cardId") not in card_ids:
                problems.append(f"heroes.json: {hero['heroId']}'s starter deck has "
                                f"'{entry.get('cardId')}', which is not a card")
    return problems


def skin_problems(card_ids, heroes, skins=None):
    """Problems in skins.json (or in `skins`, which is how Card Studio checks ones
    it hasn't saved). The importer would mostly shrug and use the normal art, so a
    typo here would look like the skin simply not working."""
    import carddata as cd

    problems, seen, hero_skins = [], set(), {}
    hero_ids = {h["heroId"] for h in heroes}
    layouts = cd.layout_windows()
    for skin in cd.load_skins() if skins is None else skins:
        card_id, art_id = skin.get("cardId"), skin.get("artId")
        where = f"skins.json: {card_id}/{art_id}:"
        if card_id not in card_ids:
            problems.append(f"{where} no card with id '{card_id}'")
        if not CARD_ID_RE.match(art_id or ""):
            problems.append(f"{where} artId must be lowercase letters, digits, and underscores")
        if (card_id, art_id) in seen:
            problems.append(f"{where} listed twice")
        seen.add((card_id, art_id))
        for key in skin:
            if key not in cd.SKIN_KEY_ORDER:
                problems.append(f"{where} unknown field '{key}' (valid: {', '.join(cd.SKIN_KEY_ORDER)})")
        hero = skin.get("hero")
        if hero:
            if hero not in hero_ids:
                problems.append(f"{where} no hero with id '{hero}'")
            if art_id == cd.BASE_ART:
                problems.append(f"{where} the base art can't belong to a hero; give the skin its own artId")
            if (card_id, hero) in hero_skins:
                problems.append(f"{where} {hero} already has '{hero_skins[card_id, hero]}' for this card")
            hero_skins[card_id, hero] = art_id
        if skin.get("layout") and skin["layout"] not in layouts:
            problems.append(f"{where} no layout '{skin['layout']}' (valid: {', '.join(layouts)})")
        for part in skin.get("hide") or []:
            if part not in cd.HIDEABLE:
                problems.append(f"{where} can't hide '{part}' (valid: {', '.join(cd.HIDEABLE)})")
        for axis in ("focusX", "focusY"):
            if not 0 <= skin.get(axis, 0.5) <= 1:
                problems.append(f"{where} {axis} must be between 0 and 1")
    return problems


def hero_skin_warnings(heroes, portrait_dir=PORTRAIT_DIR):
    """Hero skins in heroes.json that won't show up the way they were meant to.
    The game says nothing about any of these: a skin with no picture looks like
    the hero's normal one, and one with no id (or the normal look's own id,
    "base") is left out of the list."""
    warnings = []
    for hero in heroes:
        hero_id, seen = hero.get("heroId"), set()
        for skin in hero.get("skins") or []:
            skin_id = (skin.get("skinId") or "").strip()
            where = f"heroes.json: {hero_id}'s skin '{skin_id}'"
            if not skin_id:
                warnings.append(f"heroes.json: {hero_id} has a skin with no skinId, so the game leaves it out")
                continue
            if skin_id in seen:
                warnings.append(f"{where} is listed twice")
                continue
            seen.add(skin_id)
            if skin_id == "base":
                warnings.append(f"{where} is the normal look, which every hero already has; don't list it")
            elif not (portrait_dir / f"{hero_id}__{skin_id}.png").exists():
                warnings.append(f"{where} has no picture (expected {hero_id}__{skin_id}.png in "
                                f"Assets/Resources/UI/heroes), so it shows the normal look")
    return warnings


def cmd_art(args):
    """Which cards have real artwork, and which are still showing filler — then the
    alternate arts, and the ones whose picture can go out of date."""
    import carddata as cd

    cards = list(load_all().values())
    groups = {"real": [], "placeholder": [], "missing": []}
    for card in cards:
        groups[cd.art_status(card["cardId"])].append(card)
    for status in ("real",) if args.real else ("placeholder", "missing"):
        for card in groups[status]:
            print(f"  {status:<12} {card['cardId']:<26} {card['displayName']:<24} "
                  f"{card['rarity']} {card['type']}")
    print(f"{len(groups['real'])} real, {len(groups['placeholder'])} placeholder, "
          f"{len(groups['missing'])} missing")

    alternates, painted = [], []
    for card in cards:
        card_id, skins = card["cardId"], cd.skins_of(card["cardId"])
        for art_id in cd.art_ids(card_id):
            skin = skins.get(art_id, cd.SKIN_DEFAULTS)
            if art_id != cd.BASE_ART:
                owner = f"  ({skin['hero']} only)" if skin["hero"] else ""
                alternates.append(f"  {cd.art_status(card_id, art_id):<12} {card_id:<26} {art_id:<16} "
                                  f"{skin['name'] or card['displayName']}{owner}")
            # Hidden usually means "painted into the picture", and paint doesn't
            # follow a balance change.
            unprinted = [p for p in ("cost", "rules", "stats") if p in skin["hide"]]
            if unprinted:
                painted.append(f"  {card_id:<26} {art_id:<16} {', '.join(unprinted)}")
    if alternates:
        print("\nalternate arts:", *alternates, sep="\n")
    if painted:
        print("\nnot printed by the game; check the picture after a rebalance:", *painted, sep="\n")


def cmd_validate(_args):
    cards = load_all()
    abilities = load_ability_defs()
    ability_ids = set(abilities)
    heroes = load_heroes()
    errors = warnings = 0
    seen = {}
    for path, card in cards.items():
        cid = card.get("cardId", "")
        for p in card_problems(card, ability_ids):
            print(f"{path.name}: {p}")
            errors += 1
        pool_errors, pool_warnings = pool_problems(card, heroes)
        for p in pool_errors:
            print(f"{path.name}: {p}")
            errors += 1
        for p in pool_warnings + text_warnings(card, abilities):
            print(f"{path.name}: WARNING {p}")
            warnings += 1
        if path.stem != cid:
            print(f"{path.name}: filename does not match cardId '{cid}'")
            errors += 1
        if cid in seen:
            print(f"{path.name}: duplicate cardId '{cid}' (also in {seen[cid].name})")
            errors += 1
        seen[cid] = path
    # Spells that shuffle a card into the enemy's deck (Overfill) must name a real
    # card, and spells that summon one must name a real guy.
    types_by_id = {c.get("cardId"): c.get("type") for c in cards.values()}
    for path, card in cards.items():
        ref = card.get("enemyDeckCardId")
        if ref and ref not in seen:
            print(f"{path.name}: enemyDeckCardId '{ref}' is not a card")
            errors += 1
        problem = summon_problem(card, types_by_id)
        if problem:
            print(f"{path.name}: {problem}")
            errors += 1
    for problem in starter_deck_problems(heroes, seen) + skin_problems(set(seen), heroes):
        print(problem)
        errors += 1
    for warning in hero_skin_warnings(heroes):
        print(f"WARNING {warning}")
        warnings += 1
    if ART_DIR.exists():
        for png in ART_DIR.glob("*.png"):
            m = re.match(r"^([a-z0-9_]+)__([a-z0-9_]+)$", png.stem)
            if not m:
                print(f"art/{png.name}: bad name (expected {{cardId}}__{{artId}}.png)")
                errors += 1
            elif m.group(1) not in seen:
                print(f"art/{png.name}: no card with id '{m.group(1)}'")
                errors += 1
    tail = f", {warnings} warning(s)" if warnings else ""
    print(f"{len(cards)} card(s) checked, {errors} problem(s){tail}")
    sys.exit(1 if errors else 0)


def main():
    p = argparse.ArgumentParser(description=__doc__,
                                formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = p.add_subparsers(dest="cmd", required=True)

    n = sub.add_parser("new", help="create a card JSON")
    n.add_argument("card_type", choices=TYPES)
    n.add_argument("cardId")
    n.add_argument("--name")
    n.add_argument("--energy", type=int)
    n.add_argument("--gold", type=int)
    n.add_argument("--rarity", choices=RARITIES)
    n.add_argument("--archetypes", help="comma-separated, e.g. Tank,Colorless")
    n.add_argument("--desc")
    n.add_argument("--attack", type=int, help="guy only")
    n.add_argument("--health", type=int, help="guy only")
    n.add_argument("--set", nargs="*", help="extra field=value assignments")
    n.set_defaults(fn=cmd_new)

    s = sub.add_parser("set", help="edit one card")
    s.add_argument("cardId")
    s.add_argument("assignments", nargs="+", help="field=value, field+=n, field-=n")
    s.set_defaults(fn=cmd_set)

    b = sub.add_parser("batch", help="edit every card matching --filter")
    b.add_argument("--filter", nargs="*", help="field=value (lists match if they contain the value)")
    b.add_argument("--set", nargs="+", required=True)
    b.set_defaults(fn=cmd_batch)

    l = sub.add_parser("list", help="table of cards")
    l.add_argument("--filter", nargs="*")
    l.set_defaults(fn=cmd_list)

    v = sub.add_parser("validate", help="check every card + art filenames")
    v.set_defaults(fn=cmd_validate)

    a = sub.add_parser("art", help="which cards still need artwork")
    a.add_argument("--real", action="store_true", help="list the finished ones instead")
    a.set_defaults(fn=cmd_art)

    r = sub.add_parser("rename", help="rename a cardId (json + art files)")
    r.add_argument("old")
    r.add_argument("new")
    r.set_defaults(fn=cmd_rename)

    args = p.parse_args()
    args.fn(args)


if __name__ == "__main__":
    main()
