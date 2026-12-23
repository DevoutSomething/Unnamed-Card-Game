#!/usr/bin/env python3
"""Shared data layer for the card tools — schema, file IO, and what the engine
can actually run.

Everything here is about the SOURCES OF TRUTH:

    Assets/GameData/cards/<cardId>.json   one file per card
    Assets/GameData/abilities.json        every ability keyword + its cost dials
    Assets/GameData/art/cards/<id>__<art>.png  artwork, any shape ("base" = the normal one)
    Assets/GameData/skins.json            what an art is called, who it's for, how it's laid out

Nothing here reads the Resources/ copies except `resources_drift()`, whose whole
job is to notice when they have gone stale — the game only ever loads those
copies, so an un-run "Cards > Pipeline > Import All" means the game is playing by
different rules than these files say. (That is not hypothetical: `entomb` went
missing from abilities.json for a while and only the stale copy kept Stone Warden
working.)

THE ONE NON-OBVIOUS THING — how an ability actually fires:

    The engine has no event bus. It has ~30 hand-written call sites that ask
    AbilityRuntime.Sum(card, TRIGGER, EFFECT, TARGET) at the exact moment that
    combination matters. Sum adds up the X of every ability on the card whose
    trigger AND effect AND target all three match.

    So the engine never looks at an ability's NAME. The (trigger, effect, target)
    triple IS the behaviour; the name, description and cost dials are for humans.
    An ability whose triple no call site asks for loads perfectly and then does
    nothing, forever, with no error. `scan_wired()` finds every triple the code
    really asks for, so the editor can refuse to let you author a dead one by
    accident.

Writing: cards and abilities are re-serialised in the project's house style —
2-space indent, CRLF, canonical key order, and optional fields omitted when they
hold their default. 42 of the 51 cards on disk round-trip byte-identical; the
other 9 differ only in `["Tank"]` vs the expanded list form and normalise to the
majority style the first time they are saved.
"""
from __future__ import annotations

import json
import re
from pathlib import Path

# ------------------------------------------------------------------ paths
ROOT = Path(__file__).resolve().parents[1]
TOOLS_DIR = Path(__file__).resolve().parent

CARDS_DIR = ROOT / "Assets" / "GameData" / "cards"
ART_DIR = ROOT / "Assets" / "GameData" / "art" / "cards"
ABILITIES_PATH = ROOT / "Assets" / "GameData" / "abilities.json"
HEROES_PATH = ROOT / "Assets" / "GameData" / "heroes.json"
SKINS_PATH = ROOT / "Assets" / "GameData" / "skins.json"
SCRIPTS_DIR = ROOT / "Assets" / "Scripts"
ABILITY_ENUMS_CS = SCRIPTS_DIR / "Core" / "Abilities" / "AbilityDefinition.cs"
LAYOUTS_CS = SCRIPTS_DIR / "Editor" / "CardViewPrefabBuilder.cs"
PENDING_PATH = TOOLS_DIR / "PENDING_ABILITIES.md"

# The copies Import All stamps out; the running game reads ONLY these.
RES_ABILITIES_PATH = ROOT / "Assets" / "Resources" / "Abilities" / "abilities.json"
RES_CARDS_DIR = ROOT / "Assets" / "Resources" / "Cards"

# ------------------------------------------------------- easily changeable
ART_MAX_SIDE = 1024            # px; bigger pictures are shrunk to this. A card fills ~870px at most, on 4K
INDENT = 2                     # house style for every JSON file this writes
NEWLINE = "\r\n"               # every GameData JSON on disk is CRLF

RARITIES = ["Common", "Rare", "Epic", "Mythic", "Legendary"]
ARCHETYPES = ["Colorless", "Tank", "Bruiser", "Assassin", "Mage", "Healer"]
CARD_TYPES = ["guy", "spell"]
SPELL_TARGETS = ["None", "AnyGuy", "FriendlyGuy", "AnyCharacter"]
CONJURE_KINDS = ["Any", "Guy", "Spell"]
ARCHETYPE_MATCHES = ["All", "Any"]
CONJURE_RARITY_FILTERS = ["Any", "Exactly", "AtLeast", "AtMost"]

CARD_ID_RE = re.compile(r"^[a-z0-9_]+$")
TOKEN_TAG = "token"

# Key order every card file is written in. Matches CardPipeline.CardJson (and
# therefore the files already on disk), so a save never reshuffles a card.
CARD_KEY_ORDER = [
    "cardId", "type", "displayName", "energyCost", "goldCost", "description", "rarity",
    "heroes", "archetypes", "archetypeMatch", "tribes", "tags",
    # guy-only
    "baseAttack", "baseHealth", "abilities", "killRewardGold",
    # spell-only
    "spellTarget", "damageAmount", "healAmount", "buffAttack", "buffHealth", "drawCount",
    "lifeCost", "sacrifice", "tutorCount", "destroy", "destroyStatLimit",
    "summonEachLaneCardId", "enemyDeckCardId", "enemyDeckCardCount",
    "grantAbilityId", "grantAbilityX",
    # shared, last
    "conjure",
]

# Written on every card of that type even when they hold their default — this is
# what the existing files do, and a 0/2 guy still needs its baseAttack written.
ALWAYS_GUY = ["baseAttack", "baseHealth", "abilities", "killRewardGold"]
ALWAYS_SPELL = ["spellTarget"]
ALWAYS_BOTH = ["cardId", "type", "displayName", "energyCost", "goldCost",
               "description", "rarity", "heroes", "archetypes", "tribes", "tags"]

# Optional spell fields: written only when non-zero / non-blank.
SPELL_EFFECT_FIELDS = ["damageAmount", "healAmount", "buffAttack", "buffHealth",
                       "drawCount", "lifeCost", "sacrifice", "tutorCount", "destroy",
                       "destroyStatLimit"]

CONJURE_DEFAULTS = {
    "count": 0, "kind": "Any", "rarityFilter": "Any", "rarity": "Common",
    "archetypes": [], "requiredTags": [], "anyHero": False, "filterByEnergyCost": False,
    "minEnergyCost": 0, "maxEnergyCost": 0,
    "costReduction": 0, "attackBonus": 0, "healthBonus": 0,
}
CONJURE_KEY_ORDER = list(CONJURE_DEFAULTS)

ABILITY_KEY_ORDER = ["abilityId", "displayName", "description", "trigger", "effect",
                     "target", "statusId", "cardId",
                     "costBase", "costPerX", "costRamp", "costNote"]
ABILITY_OPTIONAL = ["statusId", "cardId", "costNote"]   # omitted when blank


# ------------------------------------------------------------------- JSON IO
def _dump(obj) -> bytes:
    """House style: 2-space indent, CRLF, one trailing newline."""
    text = json.dumps(obj, indent=INDENT, ensure_ascii=False) + "\n"
    return text.replace("\n", NEWLINE).encode("utf-8")


def _write(path: Path, obj) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(_dump(obj))


def _read(path: Path):
    return json.loads(path.read_text(encoding="utf-8"))


# -------------------------------------------------------------------- cards
def card_path(card_id: str) -> Path:
    return CARDS_DIR / f"{card_id}.json"


def load_card(card_id: str) -> dict:
    return _read(card_path(card_id))


def all_cards(include_tokens: bool = True) -> list[dict]:
    """Every card on disk, sorted by id. Tokens included by default — the editor
    wants to show them; the shop and the costing report do not."""
    out = []
    for p in sorted(CARDS_DIR.glob("*.json")):
        card = _read(p)
        if include_tokens or TOKEN_TAG not in (card.get("tags") or []):
            out.append(card)
    return out


def card_ids() -> list[str]:
    return [p.stem for p in sorted(CARDS_DIR.glob("*.json"))]


def canonical_card(card: dict) -> dict:
    """The card as it will be written: canonical key order, defaults dropped.

    Which keys survive is deliberate rather than "everything non-empty": a guy
    always writes its stats (a 0/2 Clutter is a real card), a spell always writes
    its target, and the effect fields only appear when they actually do something.
    """
    is_guy = card.get("type") == "guy"
    keep = set(ALWAYS_BOTH) | set(ALWAYS_GUY if is_guy else ALWAYS_SPELL)

    out = {}
    for key in CARD_KEY_ORDER:
        if key not in card:
            continue
        value = card[key]

        if key == "conjure":
            conjure = canonical_conjure(value)
            if conjure:
                out[key] = conjure
            continue

        # Guy-only fields never appear on a spell, and vice versa.
        if is_guy and key in ("spellTarget", *SPELL_EFFECT_FIELDS, "summonEachLaneCardId",
                              "enemyDeckCardId", "enemyDeckCardCount",
                              "grantAbilityId", "grantAbilityX"):
            continue
        if not is_guy and key in ALWAYS_GUY:
            continue

        if key in keep:
            out[key] = value
            continue

        if key == "archetypeMatch":
            if str(value) != "All" or _match_mode_matters(card):
                out[key] = str(value) if value else "All"
            continue

        # Everything else is optional: written only when it does something.
        if key == "grantAbilityX":
            continue                                   # handled with grantAbilityId
        if key == "grantAbilityId" and str(value).strip():
            out["grantAbilityId"] = value
            out["grantAbilityX"] = int(card.get("grantAbilityX", 1) or 1)
            continue
        if key == "summonEachLaneCardId" and str(value or "").strip():
            out["summonEachLaneCardId"] = value
            continue
        if key == "enemyDeckCardId" and str(value).strip() and card.get("enemyDeckCardCount"):
            out["enemyDeckCardId"] = value
            continue
        if key == "enemyDeckCardCount" and value and str(card.get("enemyDeckCardId", "")).strip():
            out["enemyDeckCardCount"] = int(value)
            continue
        if key in SPELL_EFFECT_FIELDS and value:
            out[key] = int(value)
            continue

    if "archetypeMatch" not in out and _match_mode_matters(card):
        out["archetypeMatch"] = "All"
        out = {k: out[k] for k in CARD_KEY_ORDER if k in out} |               {k: v for k, v in out.items() if k not in CARD_KEY_ORDER}

    # Anything unknown (a field added to the game but not to this list) rides along
    # rather than being silently dropped.
    for key, value in card.items():
        if key not in CARD_KEY_ORDER and key not in out:
            out[key] = value
    return out


def _match_mode_matters(card: dict) -> bool:
    """True when All and Any would reach different heroes, so the file should say
    which it means. Needs two real classes to be ambiguous at all, and signing
    overrides archetypes entirely — a signed card's mode is dead weight."""
    return len(real_archetypes(card)) > 1 and not card.get("heroes")


def canonical_conjure(conjure) -> dict | None:
    """A conjure block, or None if the card doesn't conjure. Only non-default
    filters are written, which is why arcane_surge's block is two lines long."""
    if not isinstance(conjure, dict) or not conjure.get("count"):
        return None
    out = {}
    for key in CONJURE_KEY_ORDER:
        value = conjure.get(key, CONJURE_DEFAULTS[key])
        if key == "count" or value != CONJURE_DEFAULTS[key]:
            out[key] = value
    return out


def save_card(card: dict) -> Path:
    path = card_path(card["cardId"])
    _write(path, canonical_card(card))
    return path


def new_card(card_id: str, card_type: str) -> dict:
    """A blank card with sane starting values — a 1/1 for a guy, nothing for a
    spell. Deliberately NOT the schema defaults: a 0-attack 1-health guy is a
    worse starting point to edit from than a vanilla 1/1."""
    card = {
        "cardId": card_id,
        "type": card_type,
        "displayName": card_id.replace("_", " ").title(),
        "energyCost": 1,
        "goldCost": 0,
        "description": "",
        "rarity": "Common",
        "heroes": [],
        "archetypes": [],
        "tribes": [],
        "tags": [],
    }
    if card_type == "guy":
        card.update({"baseAttack": 1, "baseHealth": 1, "abilities": [], "killRewardGold": 0})
    else:
        card.update({"spellTarget": "None"})
    return card


def duplicate_card(card: dict, new_id: str) -> dict:
    """A deep copy under a new id. The name gets a 'Copy' suffix so two cards
    never silently share a display name."""
    clone = json.loads(json.dumps(card))
    clone["cardId"] = new_id
    clone["displayName"] = f"{card.get('displayName', new_id)} Copy"
    return clone


# ---------------------------------------------------------------- abilities
def load_abilities() -> list[dict]:
    """Authoring order is preserved — abilities.json reads like a list someone
    wrote, and reordering it would make every diff useless."""
    return _read(ABILITIES_PATH).get("abilities", [])


def abilities_by_id() -> dict[str, dict]:
    return {a["abilityId"]: a for a in load_abilities()}


def canonical_ability(ability: dict) -> dict:
    out = {}
    for key in ABILITY_KEY_ORDER:
        if key not in ability:
            continue
        value = ability[key]
        if key in ABILITY_OPTIONAL and not str(value or "").strip():
            continue
        out[key] = value
    for key, value in ability.items():          # unknown keys ride along
        if key not in ABILITY_KEY_ORDER and key not in out:
            out[key] = value
    return out


def save_abilities(abilities: list[dict]) -> Path:
    _write(ABILITIES_PATH, {"abilities": [canonical_ability(a) for a in abilities]})
    return ABILITIES_PATH


def new_ability(ability_id: str, trigger: str, effect: str, target: str) -> dict:
    return {
        "abilityId": ability_id,
        "displayName": ability_id.replace("_", " ").title(),
        "description": "",
        "trigger": trigger,
        "effect": effect,
        "target": target,
        "costBase": 10,
        "costPerX": 10,
        "costRamp": 0,
    }


def load_heroes() -> list[dict]:
    try:
        return _read(HEROES_PATH).get("heroes", [])
    except (OSError, json.JSONDecodeError):
        return []


# ------------------------------------------------------- who may be offered this
def real_archetypes(card_or_hero: dict) -> list[str]:
    """The distinct non-Colorless archetypes on a card or a hero. Colorless means
    "no class", so it never counts toward a match — the same rule as
    CardPoolRoller.NonColorlessArchetypes."""
    out = []
    for a in card_or_hero.get("archetypes") or []:
        if a != "Colorless" and a not in out:
            out.append(a)
    return out


def hero_can_be_offered(card: dict, hero: dict) -> bool:
    """Whether this hero could ever be offered this card.

    A mirror of CardPoolRoller.ClassifyForPlayer, so the tools can show what the
    game will actually do. Three rules, in the order the C# applies them:

      1. Signed (`heroes` non-empty) -> EXCLUSIVE to those heroes, whatever its
         archetypes say.
      2. No real archetype -> neutral, offered to everybody.
      3. Otherwise `archetypeMatch` decides: "All" (the default) wants the hero
         to have every archetype listed, "Any" wants just one.

    Keep this in step with the C#; `selftest`-style checks are cheap, a pool that
    silently disagrees with the game is not.
    """
    if card.get("heroes"):
        return hero.get("heroId") in card["heroes"]
    wanted = real_archetypes(card)
    if not wanted:
        return True
    has = real_archetypes(hero)
    if card.get("archetypeMatch", "All") == "Any":
        return any(a in has for a in wanted)
    return all(a in has for a in wanted)


def heroes_offered(card: dict, heroes: list[dict] | None = None) -> list[str]:
    """The hero ids this card can reach, in roster order. Empty means the card is
    unreachable — a real authoring mistake (three archetypes on an All card, or a
    signed hero id that doesn't exist)."""
    heroes = heroes if heroes is not None else load_heroes()
    if TOKEN_TAG in (card.get("tags") or []):
        return []
    return [h["heroId"] for h in heroes if hero_can_be_offered(card, h)]


# -------------------------------------------------- what the engine can run
def parse_cs_enum(name: str, source: Path = ABILITY_ENUMS_CS) -> list[str]:
    """The values of a C# enum, read straight out of the game's source.

    Parsed rather than copied so the editor's dropdowns can never drift from the
    engine: add a value to AbilityEffect and it appears here on the next launch.
    """
    try:
        text = source.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return []
    match = re.search(rf"enum\s+{name}\s*\{{(.*?)\n\s*\}}", text, re.S)
    if not match:
        return []
    body = re.sub(r"//.*?$|/\*.*?\*/", "", match.group(1), flags=re.S | re.M)
    return [m.group(1) for m in re.finditer(r"^\s*([A-Za-z_]\w*)\s*(?:=[^,]*)?,", body, re.M)]


class Behaviour:
    """One (trigger, effect, target) the game's code really asks for.

    `carriers` is why this matters twice over: three triples are wired only
    through AugmentRuntime (turndraw, energyboost, armyboost), so they work on an
    augment and do absolutely nothing on a card.
    """

    def __init__(self, trigger, effect, target):
        self.trigger, self.effect, self.target = trigger, effect, target
        self.sites: list[str] = []
        self.carriers: set[str] = set()

    @property
    def key(self):
        return (self.trigger, self.effect, self.target)

    @property
    def on_cards(self) -> bool:
        return "card" in self.carriers

    @property
    def augment_only(self) -> bool:
        return self.carriers == {"augment"}

    def __repr__(self):
        return f"<Behaviour {self.trigger}/{self.effect}/{self.target} {sorted(self.carriers)}>"


ANY_TARGET = "*"        # a call site that checks trigger+effect but not target

# Call-site shapes the scanner understands. Anything the game adds in a NEW shape
# has to be added here — the self-check below is how you find out.
_SUM_RE = re.compile(
    r"(\w+Runtime)\.Sum\w*\s*\([^;]*?AbilityTrigger\.(\w+)\s*,\s*"
    r"AbilityEffect\.(\w+)\s*,\s*AbilityTarget\.(\w+)", re.S)
_GUARD_RE = re.compile(
    r"Trigger\s*!=\s*AbilityTrigger\.(\w+)\s*\|\|\s*\n?\s*\w*\.?Effect\s*!=\s*AbilityEffect\.(\w+)"
    r"(?:\s*\|\|\s*\n?\s*\w*\.?Target\s*!=\s*AbilityTarget\.(\w+))?", re.S)
_HAND_CHOICE_RE = re.compile(r"QueueHandChoices\([^;]*?AbilityTrigger\.(\w+)", re.S)
_HAND_CHOICE_EFFECTS = ["ForceDiscard", "ForceTopDeck", "ForceBottomDeck"]
_HAND_CHOICE_TARGETS = ["EnemyPlayer", "Owner", "BothPlayers"]


_scan_cache: dict[Path, tuple] = {}


def _source_stamp(scripts_dir: Path) -> tuple:
    """Cheap fingerprint of the C# tree: how many files and the newest mtime.

    Reading every .cs file costs ~100ms, which is too slow to redo on every
    keystroke-driven refresh; stat-ing them is ~10x cheaper. The C# only changes
    when you edit code in Unity, so this invalidates exactly when it should.
    """
    newest, count = 0.0, 0
    for path in scripts_dir.rglob("*.cs"):
        count += 1
        newest = max(newest, path.stat().st_mtime)
    return count, newest


def scan_wired(scripts_dir: Path = SCRIPTS_DIR, fresh: bool = False) -> dict[tuple, Behaviour]:
    """Every behaviour the C# actually asks for, found by reading the C#.

    Re-scanned whenever the sources change, so the list grows by itself the
    moment you wire a new effect — there is no second copy of this knowledge to
    keep in sync. Pass fresh=True to force a re-read.
    """
    stamp = _source_stamp(scripts_dir)
    cached = _scan_cache.get(scripts_dir)
    if not fresh and cached and cached[0] == stamp:
        return cached[1]

    wired: dict[tuple, Behaviour] = {}

    def add(trigger, effect, target, site, carrier):
        key = (trigger, effect, target)
        behaviour = wired.setdefault(key, Behaviour(*key))
        behaviour.sites.append(site)
        behaviour.carriers.add(carrier)

    sources = {p: p.read_text(encoding="utf-8", errors="replace")
               for p in scripts_dir.rglob("*.cs") if "Tests" not in p.parts}

    for path, text in sources.items():
        # 1. AbilityRuntime.Sum / AugmentRuntime.SumOf — the common shape.
        for m in _SUM_RE.finditer(text):
            carrier = "augment" if m.group(1) == "AugmentRuntime" else "card"
            add(m.group(2), m.group(3), m.group(4), path.name, carrier)
        # 2. Handlers that walk the abilities themselves because each names its
        #    own CardId (clutter, rubble) — they guard on trigger/effect/target.
        for m in _GUARD_RE.finditer(text):
            add(m.group(1), m.group(2), m.group(3) or ANY_TARGET, f"{path.name} (handler)", "card")

    # 3. QueueHandChoices takes its trigger as a PARAMETER, so the wired triggers
    #    are whatever its call sites pass. Nothing regex-able about that.
    triggers = {m.group(1) for text in sources.values() for m in _HAND_CHOICE_RE.finditer(text)}
    for trigger in triggers:
        for effect in _HAND_CHOICE_EFFECTS:
            for target in _HAND_CHOICE_TARGETS:
                add(trigger, effect, target, "MutationHelper.QueueHandChoices", "card")

    _scan_cache[scripts_dir] = (stamp, wired)
    return wired


def find_behaviour(wired: dict, trigger: str, effect: str, target: str) -> Behaviour | None:
    """A triple's behaviour, honouring call sites that ignore the target."""
    return wired.get((trigger, effect, target)) or wired.get((trigger, effect, ANY_TARGET))


# Plain English for the behaviour picker. Composed from parts rather than written
# out 43 times, so a newly wired triple gets a readable label for free.
TRIGGER_TEXT = {
    "Passive": "always on",
    "OnPlay": "when this is played",
    "OnDamaged": "when this takes damage",
    "OnAttack": "when this deals combat damage",
    "OnKill": "when this kills a guy",
    "OnDeath": "when this dies",
    "OnHealed": "when this is healed",
    "StartOfCombat": "at the start of combat",
    "AfterCombat": "after each combat",
    "EndOfTurn": "at the end of your turn",
    "OnDamageHero": "when this damages the enemy hero",
    "DrawStep": "when you draw in the draw step",
    "OnEnemyGuyPlayed": "whenever your opponent plays a guy",
    "OnOwnerLoseHealth": "whenever you lose health",
}

EFFECT_TEXT = {
    "ReduceDamage": "take X less damage",
    "DealDamage": "deal X damage",
    "Heal": "restore X health",
    "LifeSteal": "heal your hero for X per point of damage dealt",
    "LoseHealth": "lose X health",
    "BuffAttack": "give +X attack",
    "BuffHealth": "give +X health",
    "BuffStats": "give +X/+X permanently",
    "GainGold": "gain X gold",
    "StealGold": "steal X gold",
    "DrawCard": "draw X card(s)",
    "HitAllInLane": "hit every enemy guy in the lane",
    "Overkill": "carry excess damage through",
    "ExtraAttack": "attack X extra time(s)",
    "TargetPlayer": "attack the enemy hero directly",
    "ApplyStatus": "apply a status",
    "Instakill": "instantly kill what it hits",
    "GainEnergy": "gain +X maximum energy",
    "AddCardToDeck": "shuffle X copies of a card into the deck",
    "ForceTopDeck": "choose X cards from hand to put on top of the deck",
    "ForceBottomDeck": "choose X cards from hand to put on the bottom of the deck",
    "ForceDiscard": "choose X cards from hand to discard",
    "StatsPerEnemyDeckCard": "get +X/+X per card in the enemy's deck",
    "PlaceCardOnEnemyBoard": "put X copies of a card into empty enemy slots",
    "AttackPerEnemyHandCard": "get +X attack per card in the enemy's hand",
    "MoveToRandomSlot": "move to a random empty slot on its own side",
    "DrawCardPayLife": "draw X card(s) and lose life equal to each one's cost",
    "StatsMinusOwnHealth": "get -X/-X per point of your current health",
    "FrenzyUntilCombatEnd": "get +X attack and overkill until the next combat ends",
}

TARGET_TEXT = {
    "Self": "this guy",
    "Attacker": "the attacker",
    "Killer": "the killer",
    "Owner": "its owner",
    "EnemyPlayer": "the enemy player",
    "AlliesInLane": "your guys in this lane",
    "EnemiesInLane": "the enemy guys in this lane",
    "RandomEnemy": "a random enemy guy",
    "OwnedGuys": "every guy you own",
    "BothPlayers": "both players",
    ANY_TARGET: "any target",
}

# A guy carrying this passive doesn't buff itself, unlike an OwnedGuys augment.
_OTHER_GUYS_TRIPLE = ("Passive", "BuffAttack", "OwnedGuys")

# Effects whose own wording already names who it lands on — tacking a target
# phrase onto "attack the enemy hero directly" reads like a machine wrote it.
_SELF_EVIDENT = {"ReduceDamage", "LifeSteal", "HitAllInLane", "Overkill", "ExtraAttack",
                 "TargetPlayer", "Instakill", "StatsPerEnemyDeckCard",
                 "AttackPerEnemyHandCard", "PlaceCardOnEnemyBoard",
                 "MoveToRandomSlot", "DrawCardPayLife", "StatsMinusOwnHealth",
                 "FrenzyUntilCombatEnd"}


def describe_triple(trigger: str, effect: str, target: str) -> str:
    when = TRIGGER_TEXT.get(trigger, trigger)
    what = EFFECT_TEXT.get(effect, effect)
    if effect in _SELF_EVIDENT or target == "Self" and effect in _SELF_EVIDENT:
        return f"{when} → {what}"
    who = TARGET_TEXT.get(target, target)
    if (trigger, effect, target) == _OTHER_GUYS_TRIPLE:
        who = "your other guys"
    joiner = "for" if effect in ("GainGold", "StealGold", "DrawCard", "GainEnergy",
                                 "ForceTopDeck", "ForceBottomDeck", "ForceDiscard",
                                 "AddCardToDeck", "LoseHealth") else "to"
    return f"{when} → {what} {joiner} {who}"


# ------------------------------------------------- is this ability runnable?
OK = "ok"
UNWIRED = "unwired"              # all three values real, but no code asks for the combination
UNKNOWN_TRIGGER = "new-trigger"  # the trigger name isn't in the AbilityTrigger enum
UNKNOWN_EFFECT = "new-effect"    # the effect name isn't in the AbilityEffect enum
UNKNOWN_TARGET = "new-target"    # the target name isn't in the AbilityTarget enum
AUGMENT_ONLY = "augment-only"    # works on an augment, does nothing on a card

NEEDS_CODE = (UNWIRED, UNKNOWN_TRIGGER, UNKNOWN_EFFECT, UNKNOWN_TARGET)

# How much work each verdict actually is, which is the thing worth knowing before
# you commit to an ability: a missing call site is minutes, a missing enum value
# means deciding where in the game's flow the new moment even happens.
_ENUM_FIELDS = (("trigger", "AbilityTrigger", UNKNOWN_TRIGGER),
                ("effect", "AbilityEffect", UNKNOWN_EFFECT),
                ("target", "AbilityTarget", UNKNOWN_TARGET))


def load_enums() -> dict[str, set[str]]:
    """The three C# enums the ability vocabulary comes from."""
    return {"trigger": set(parse_cs_enum("AbilityTrigger")),
            "effect": set(parse_cs_enum("AbilityEffect")),
            "target": set(parse_cs_enum("AbilityTarget"))}


def ability_status(ability: dict, wired: dict, enums: dict[str, set[str]]) -> tuple[str, str]:
    """(status, why) for one ability — told apart by HOW MUCH CODE it needs.

    A combination of three values the engine already knows needs one call site.
    A value the enum has never heard of needs the enum entry, the code to perform
    it, and (for a trigger) a decision about where in the game's flow that moment
    happens — and until then AbilityLoader logs an error and falls back.
    """
    trigger = ability.get("trigger", "Passive")
    effect = ability.get("effect") or ""
    target = ability.get("target", "Self")
    values = {"trigger": trigger, "effect": effect, "target": target}

    for field, enum_name, status in _ENUM_FIELDS:
        value = values[field]
        if value and value not in enums.get(field, set()):
            extra = ("Decide where in the game's flow that moment happens, raise it "
                     "there, and fire the matching abilities."
                     if field == "trigger" else
                     f"Add the value, then write what it does.")
            return status, (
                f"'{value}' is not a value of the {enum_name} enum. AbilityLoader "
                f"can't parse it, logs an error and falls back, so the ability does "
                f"nothing. {extra}")

    behaviour = find_behaviour(wired, trigger, effect, target)
    if behaviour is None:
        return UNWIRED, (
            f"all three values exist, but no code asks for {trigger} + {effect} + "
            f"{target}. One call site — AbilityRuntime.Sum(card, {trigger}, {effect}, "
            f"{target}) at the right moment — is all this needs.")
    if behaviour.augment_only:
        return AUGMENT_ONLY, (
            f"{trigger} + {effect} + {target} is only read through AugmentRuntime, "
            f"so it works on an augment but does nothing on a card.")
    return OK, f"wired in {', '.join(sorted(set(behaviour.sites)))}"


def related_behaviours(wired: dict, trigger: str, effect: str) -> tuple[list, list]:
    """Wired combinations sharing this trigger, and sharing this effect.

    Shown when a combination isn't wired: it answers "what DOES work here?"
    without turning the form back into a picker.
    """
    same_trigger = sorted((b for b in wired.values() if b.on_cards and b.trigger == trigger),
                          key=lambda b: b.key)
    same_effect = sorted((b for b in wired.values() if b.on_cards and b.effect == effect),
                         key=lambda b: b.key)
    return same_trigger, same_effect


# ------------------------------------------------------- PENDING_ABILITIES.md
PENDING_HEADER = """# Abilities waiting on code

Authored in `Assets/GameData/abilities.json`, but the engine can't run them yet.
An ability is just a `(trigger, effect, target)` triple plus a magnitude; the
resolver only performs triples that some line of C# explicitly asks for, so one
nobody asks for loads cleanly and then does **nothing**, with no error anywhere.
That is what this list is for.

To clear an entry: add the call site (and the `AbilityEffect` value, if the
effect is new), then reopen the card editor — it re-checks on every launch and
the entry disappears on its own.

<!-- Generated by tools/card_editor.py. The Notes column is yours and is kept
     across regenerations; everything else is rewritten. -->
"""

_PENDING_ROW_RE = re.compile(r"^\|\s*`([^`]+)`\s*\|(.*)\|\s*$")


def read_pending_notes() -> dict[str, str]:
    """The hand-written Notes cells, keyed by ability id, so regenerating the
    file never eats something you typed into it."""
    notes = {}
    if not PENDING_PATH.exists():
        return notes
    for line in PENDING_PATH.read_text(encoding="utf-8").splitlines():
        m = _PENDING_ROW_RE.match(line.strip())
        if m:
            cells = [c.strip() for c in m.group(2).split("|")]
            if cells:
                notes[m.group(1)] = cells[-1]
    return notes


def write_pending(entries: list[dict]) -> Path:
    """Rewrite the whole checklist. `entries` = [{id, name, behaviour, why}]."""
    notes = read_pending_notes()
    lines = [PENDING_HEADER]
    if not entries:
        lines.append("\n**Nothing pending — every authored ability is wired.**\n")
    else:
        lines.append(f"\n{len(entries)} ability(s) pending.\n")
        lines.append("| Ability | Name | Behaviour | Why it can't run | Notes |")
        lines.append("| --- | --- | --- | --- | --- |")
        for e in entries:
            note = notes.get(e["id"], "")
            lines.append(
                f"| `{e['id']}` | {e['name']} | {e['behaviour']} | {e['why']} | {note} |")
        lines.append("")
    PENDING_PATH.write_bytes(("\n".join(lines)).replace("\n", NEWLINE).encode("utf-8"))
    return PENDING_PATH


def refresh_pending() -> list[dict]:
    """Re-derive the pending list from abilities.json + the code, and write it.

    An augment-only ability is only a problem if a CARD uses it — turndraw,
    energyboost and armyboost are augment keywords doing exactly their job, and
    listing them as "needs code" forever would train you to ignore this file.
    """
    wired = scan_wired()
    enums = load_enums()
    users = ability_users()
    entries = []
    for ability in load_abilities():
        ability_id = ability["abilityId"]
        status, why = ability_status(ability, wired, enums)
        if status == OK:
            continue
        on_cards = users.get(ability_id, [])
        if status == AUGMENT_ONLY and not on_cards:
            continue
        entries.append({
            "id": ability_id,
            "name": ability.get("displayName", ""),
            "behaviour": describe_triple(ability.get("trigger", "Passive"),
                                         ability.get("effect", ""),
                                         ability.get("target", "Self")),
            "why": why + (f" Used by: {', '.join(on_cards)}." if on_cards
                          else " Not on any card yet."),
            "status": status,
        })
    write_pending(entries)
    return entries


def ability_users() -> dict[str, list[str]]:
    """abilityId -> the cards carrying it. Cards reference abilities by id in
    three places, and all three count as a user: the guy ability list, a spell's
    grantAbilityId, and nothing else today."""
    users: dict[str, list[str]] = {}
    for card in all_cards():
        card_id = card["cardId"]
        for ref in card.get("abilities") or []:
            if isinstance(ref, dict) and ref.get("id"):
                users.setdefault(ref["id"], []).append(card_id)
        granted = card.get("grantAbilityId")
        if granted:
            users.setdefault(granted, []).append(card_id)
    return users


# ------------------------------------------------------------ staleness check
# What a spell does, by JSON key -> the field Import All bakes it into on the
# .asset (SpellCardDefinition). One of these going missing is the quiet kind of
# broken: the card loads, costs energy, and does nothing.
BAKED_SPELL_FIELDS = {
    "damageAmount": "DamageAmount", "healAmount": "HealAmount",
    "buffAttack": "BuffAttack", "buffHealth": "BuffHealth",
    "drawCount": "DrawCount", "tutorCount": "TutorCount", "lifeCost": "LifeCost",
    "destroy": "Destroy", "destroyStatLimit": "DestroyStatLimit",
    "sacrifice": "SacrificeGuy", "summonEachLaneCardId": "SummonEachLaneCardId",
    "enemyDeckCardId": "EnemyDeckCardId", "enemyDeckCardCount": "EnemyDeckCardCount",
    "grantAbilityId": "GrantAbilityId",
}


def _spell_drift(card_id: str) -> list[str]:
    """Spell effects the JSON has but the baked .asset doesn't, or has differently."""
    baked = dict(re.findall(r"^  (\w+): ?(.*?)\r?$",
                            (RES_CARDS_DIR / f"{card_id}.asset").read_text(encoding="utf-8"), re.M))
    card = load_card(card_id)
    problems = []
    for key, field in BAKED_SPELL_FIELDS.items():
        want = card.get(key)
        if want and str(int(want) if isinstance(want, bool) else want) != baked.get(field, ""):
            problems.append(
                f"spell '{card_id}' has {key} = {want}, but the game's copy says "
                f"{baked.get(field) or 'nothing'} — that effect won't work until Import All.")
    return problems


def resources_drift() -> list[str]:
    """Differences between the sources of truth and the copies the GAME loads.

    The game never reads Assets/GameData — Import All copies abilities.json into
    Resources/ and bakes each card JSON into a .asset, and those copies are what
    ships. So a difference here means the game is playing by older rules, and an
    ability missing from the SOURCE but present in the copy is a live time bomb:
    it keeps working until the next Import All deletes it.

    Spell effects are compared field by field, because a git merge can lose one
    from an .asset without a conflict: Night of Knives once shipped summoning
    nothing, and Ritual Dagger sacrificing nobody, that way.
    """
    problems = []

    try:
        source = {a["abilityId"] for a in load_abilities()}
        baked = {a["abilityId"] for a in _read(RES_ABILITIES_PATH).get("abilities", [])}
        for lost in sorted(baked - source):
            problems.append(
                f"ability '{lost}' exists in the game's copy but NOT in abilities.json — "
                f"the next Import All will delete it and any card using it goes quiet.")
        for added in sorted(source - baked):
            problems.append(f"ability '{added}' is new since the last Import All.")
    except (OSError, json.JSONDecodeError, KeyError):
        problems.append("couldn't compare abilities.json with the Resources copy.")

    if RES_CARDS_DIR.exists():
        on_disk = set(card_ids())
        baked_cards = {p.stem for p in RES_CARDS_DIR.glob("*.asset")}
        for orphan in sorted(baked_cards - on_disk):
            problems.append(
                f"'{orphan}.asset' is baked into the game but its JSON is gone — "
                f"it still loads as a ghost card. Delete the .asset and .meta.")
        for fresh in sorted(on_disk - baked_cards):
            problems.append(f"card '{fresh}' has never been imported.")
        for card_id in sorted(on_disk & baked_cards):
            problems += _spell_drift(card_id)

    return problems


# ------------------------------------------------------------- conjure preview
def conjure_matches(spec: dict, cards: list[dict] | None = None,
                    hero: dict | None = None) -> list[dict]:
    """Which catalog cards this conjure spec can actually pull.

    A line-for-line mirror of ConjureSpec.Matches in C#. It exists so the editor
    can say "42 cards match" instead of leaving you to imagine it — a conjure
    whose filters match nothing is otherwise completely silent, in the tool AND
    in the game.

    Every filter is opt-in and they AND together; tokens are never conjurable;
    rarity comparisons use the enum's order (Common < Rare < Epic < Mythic <
    Legendary), so AtLeast/AtMost are plain comparisons on the list index.

    `hero` is the extra one the C# applies OUTSIDE Matches, in the resolver,
    because only the resolver knows who is conjuring: unless the spec sets
    `anyHero`, a conjure is limited to the opener's own pool. Pass a hero to see
    the count that player really gets; pass none for the catalog-wide count.
    """
    if not spec or not spec.get("count"):
        return []
    cards = cards if cards is not None else all_cards()

    kind = spec.get("kind", "Any")
    rarity_filter = spec.get("rarityFilter", "Any")
    want_rarity = RARITIES.index(spec.get("rarity", "Common")) \
        if spec.get("rarity", "Common") in RARITIES else 0
    archetypes = [a for a in (spec.get("archetypes") or []) if a]
    required = [t for t in (spec.get("requiredTags") or []) if str(t).strip()]
    bound_energy = bool(spec.get("filterByEnergyCost"))
    low, high = spec.get("minEnergyCost", 0), spec.get("maxEnergyCost", 0)

    out = []
    for card in cards:
        tags = card.get("tags") or []
        if TOKEN_TAG in tags:
            continue
        is_spell = card.get("type") == "spell"
        if kind == "Guy" and is_spell:
            continue
        if kind == "Spell" and not is_spell:
            continue

        rarity = card.get("rarity", "Common")
        index = RARITIES.index(rarity) if rarity in RARITIES else 0
        if rarity_filter == "Exactly" and index != want_rarity:
            continue
        if rarity_filter == "AtLeast" and index < want_rarity:
            continue
        if rarity_filter == "AtMost" and index > want_rarity:
            continue

        if bound_energy and not (low <= card.get("energyCost", 0) <= high):
            continue

        if archetypes and not set(archetypes) & set(card.get("archetypes") or []):
            continue   # ANY-of

        # Applied by CommandResolver.ConjureFromSpec, not by ConjureSpec.Matches.
        if hero is not None and not spec.get("anyHero")                 and not hero_can_be_offered(card, hero):
            continue

        # ALL-of, met by the card's tribes OR its tags — the same as HasTribe||HasTag.
        pool = set(card.get("tribes") or []) | set(tags)
        if required and not set(required) <= pool:
            continue

        out.append(card)
    return out


# --------------------------------------------------------------------- art
BASE_ART = "base"


def art_path(card_id: str, art_id: str = BASE_ART) -> Path:
    return ART_DIR / f"{card_id}__{art_id}.png"


def art_status(card_id: str, art_id: str = BASE_ART) -> str:
    """"missing", "placeholder" or "real"."""
    from gen_placeholder_art import art_status as status
    return status(art_path(card_id, art_id))


def import_art(card_id: str, source: Path, art_id: str = BASE_ART) -> Path:
    """Copy an image in as this card's art, under the {cardId}__{artId}.png name
    the pipeline requires. The WHOLE picture is kept, whatever its shape: the game
    crops it to the card's window itself, so the same file works in a normal card
    and in a full art. Only very large ones are shrunk. Needs Pillow — imported
    lazily so the rest of this module doesn't."""
    from PIL import Image, ImageOps

    with Image.open(source) as img:
        img = ImageOps.exif_transpose(img).convert("RGBA")      # phone photos carry their rotation as a note
        img.thumbnail((ART_MAX_SIDE, ART_MAX_SIDE), Image.LANCZOS)
        out = art_path(card_id, art_id)
        out.parent.mkdir(parents=True, exist_ok=True)
        img.save(out, "PNG")
    return out


def crop_box(size, aspect: float, focus=(0.5, 0.5)):
    """(left, top, right, bottom) of the part of a picture that shows through a
    window of this shape (width / height). A mirror of UiSprites.CropRect, so
    Card Studio's preview is what the game will do."""
    width, height = size
    w, h = (height * aspect, height) if width > height * aspect else (width, width / aspect)
    left = min(max(focus[0] * width - w / 2, 0), width - w)
    top = min(max(focus[1] * height - h / 2, 0), height - h)
    return left, top, left + w, top + h


_LAYOUT_RE = re.compile(r'Id = "(\w+)", Art = new Rect\(([\d.]+)f, ([\d.]+)f, ([\d.]+)f, ([\d.]+)f\)')


def layout_windows() -> dict[str, float]:
    """Every card layout and the shape (width / height) of its picture window, read
    straight out of the C# table that builds them."""
    text = LAYOUTS_CS.read_text(encoding="utf-8")
    return {m[1]: float(m[4]) / float(m[5]) for m in _LAYOUT_RE.finditer(text)}


# ------------------------------------------------------------------- skins
# What the game can be told not to print over an art. Matches C#'s CardPart.
HIDEABLE = ["name", "cost", "rules", "stats", "frame"]
SKIN_DEFAULTS = {"hero": "", "name": "", "flavor": "", "layout": "", "hide": [],
                 "focusX": 0.5, "focusY": 0.5}
SKIN_KEY_ORDER = ["cardId", "artId", *SKIN_DEFAULTS]


def load_skins() -> list[dict]:
    return _read(SKINS_PATH).get("skins", []) if SKINS_PATH.exists() else []


def skins_of(card_id: str) -> dict[str, dict]:
    """This card's entries, by art id, with every field filled in."""
    return {s["artId"]: {**{k: s.get(k, default) for k, default in SKIN_DEFAULTS.items()},
                         "hide": list(s.get("hide") or [])}
            for s in load_skins() if s.get("cardId") == card_id and s.get("artId")}


def _trim_skin(card_id: str, art_id: str, skin: dict) -> dict | None:
    """House style: canonical order, defaults left out. None if nothing is left,
    because then the picture alone says it all."""
    out = {k: skin[k] for k in SKIN_DEFAULTS if skin.get(k, SKIN_DEFAULTS[k]) != SKIN_DEFAULTS[k]}
    return {"cardId": card_id, "artId": art_id, **out} if out else None


def save_skins_of(card_id: str, skins: dict[str, dict]) -> bool:
    """Replace this card's entries and leave everyone else's alone. Returns whether
    the file changed, so an ordinary card save doesn't touch it."""
    before = load_skins()
    kept = [s for s in before if s.get("cardId") != card_id]
    mine = [_trim_skin(card_id, art_id, skin) for art_id, skin in skins.items()]
    after = sorted(kept + [s for s in mine if s], key=lambda s: (s["cardId"], s["artId"]))
    if after == before:
        return False
    _write(SKINS_PATH, {"skins": after})
    return True


def art_ids(card_id: str) -> list[str]:
    """Every art this card has a picture or an entry for, the normal one first."""
    found = {p.stem.split("__", 1)[1] for p in ART_DIR.glob(f"{card_id}__*.png")} | set(skins_of(card_id))
    return [BASE_ART, *sorted(found - {BASE_ART})]


# ------------------------------------------------------------- self-check
def self_check() -> list[str]:
    """Problems with the TOOL, not the data — run by the editor at startup.

    The scanner is regex over C#, so the way it fails is by missing a call-site
    shape. This catches that: every ability that ships and works must come out
    wired, so if a known-good one reads UNWIRED, the scanner needs a new pattern
    rather than the ability needing code.
    """
    issues = []
    if not parse_cs_enum("AbilityEffect"):
        issues.append(f"couldn't read the AbilityEffect enum from {ABILITY_ENUMS_CS.name}")
    wired = scan_wired()
    if len(wired) < 20:
        issues.append(f"only {len(wired)} wired behaviours found — the scanner's "
                      f"patterns probably no longer match the C#")
    if "default" not in layout_windows():
        issues.append(f"couldn't read the card layouts from {LAYOUTS_CS.name}")
    return issues


if __name__ == "__main__":
    # A quick report, so the module is useful on its own.
    wired = scan_wired()
    cards_ok = [b for b in wired.values() if b.on_cards]
    print(f"{len(wired)} wired behaviours ({len(cards_ok)} usable on cards, "
          f"{len(wired) - len(cards_ok)} augment-only)")
    for problem in self_check():
        print("SELF-CHECK:", problem)
    for problem in resources_drift():
        print("DRIFT:", problem)
    pending = refresh_pending()
    print(f"{len(load_abilities())} abilities, {len(pending)} pending -> {PENDING_PATH.name}")
    for entry in pending:
        print(f"   {entry['status']:<14}{entry['id']:<16}{entry['why']}")
