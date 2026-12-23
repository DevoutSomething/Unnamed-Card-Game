#!/usr/bin/env python3
"""Card costing audit - what a card spends vs. what its energy and rarity buy.

ADVISORY ONLY. It reports and filters; it never edits a card, never blocks
authoring, and always exits 0. A run that flags a lot of cards is the tool
working - the cards were designed by feel and this is how you find the outliers.

WHERE THE NUMBERS LIVE
    Assets/GameData/abilities.json   costBase / costPerX / costRamp, on each
                                     ability, so a new ability can't go unpriced
    tools/costing.json               budget curve, rarity, stats, bounty, and
                                     the spell fields that aren't abilities

THE MODEL - one formula, used for budget, stats and effects alike:

    value(n) = base + per*(n-1) + ramp*(n-1)*(n-2)/2

    base  cost at n=1
    per   what the first step up adds
    ramp  how much BIGGER each later step is than the last
          (base 10, per 10, ramp 5  ->  10, 20, 35, 55, 80)

    cost   = stats + effects - drawbacks
    budget = value(energy+1) for the card type, x rarity multiplier
    delta  = cost - budget          pct = delta / budget

    stats  = attack*A + health*H + totalRamp*(T-free)*(T-free+1)/2   [T = A+H]

Every dial is a multiple of 5 (except the three gold-denominated abilities,
where X is gold rather than power), so every cost and budget is too.

USAGE
    python tools/cost_check.py                          every card
    python tools/cost_check.py --over                   overcosted only
    python tools/cost_check.py --under --rarity Epic    undercosted Epics
    python tools/cost_check.py --type spell             spells only
    python tools/cost_check.py --over --threshold 40    40%+ overcosted
    python tools/cost_check.py --explain giantape_01    line-by-line math
    python tools/cost_check.py --apply-gold            preview shop prices
    python tools/cost_check.py --apply-bounty          preview kill bounties
    python tools/cost_check.py --apply-gold --write    ...and write them

SHOP PRICE = a card's COST, not its budget. Budget is what the card's energy and
rarity ALLOW; cost is what it actually spends. Pricing from cost means a card you
deliberately tuned above curve is simply expensive, and the price never lies
about power. Writing goldCost needs Cards > Pipeline > Import All afterwards.
"""
import argparse
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CARDS_DIR = ROOT / "Assets" / "GameData" / "cards"
ABILITIES_PATH = ROOT / "Assets" / "GameData" / "abilities.json"
COSTING_PATH = Path(__file__).resolve().parent / "costing.json"

RARITIES = ["Common", "Rare", "Epic", "Mythic", "Legendary"]


# ---------------------------------------------------------------- the formula
def value(n, base, per, ramp):
    """base at n=1; each step up adds `per`, and each step is `ramp` bigger
    than the one before it. Returns 0 at n<=0 so an absent effect costs nothing."""
    if n <= 0:
        return 0.0
    return base + per * (n - 1) + ramp * (n - 1) * (n - 2) / 2


def snap5(v):
    """Every number this tool quotes is a multiple of 5."""
    return int(round(v / 5.0) * 5)


# ------------------------------------------------------------------- loading
def load_config():
    cfg = json.loads(COSTING_PATH.read_text(encoding="utf-8"))

    abilities = {}
    for a in json.loads(ABILITIES_PATH.read_text(encoding="utf-8"))["abilities"]:
        abilities[a["abilityId"]] = (
            a.get("costBase", 0), a.get("costPerX", 0), a.get("costRamp", 0),
            "costBase" in a,
        )

    fields = {k: (v["base"], v["per"], v["ramp"], True)
              for k, v in cfg["fieldEffects"].items() if not k.startswith("_")}

    unpriced = [aid for aid, (_, _, _, ok) in abilities.items() if not ok]
    if unpriced:
        print(f"WARNING: no costBase in abilities.json for {', '.join(unpriced)} "
              f"- counted as 0.\n", file=sys.stderr)

    return cfg, abilities, fields


def load_cards(include_tokens=False, with_paths=False):
    out = []
    for p in sorted(CARDS_DIR.glob("*.json")):
        c = json.loads(p.read_text(encoding="utf-8"))
        if not include_tokens and "token" in (c.get("tags") or []):
            continue
        out.append((p, c) if with_paths else c)
    return out


# ---------------------------------------------------------------- evaluation
class Result:
    def __init__(self, card):
        self.card_id = card.get("cardId", "?")
        self.type = card.get("type", "guy")
        self.energy = card.get("energyCost", 0)
        self.rarity = card.get("rarity", "Common")
        self.lines = []          # (label, gold) in display order
        self.cost = 0
        self.budget = 0
        self.unknown = []

    @property
    def delta(self):
        return self.cost - self.budget

    @property
    def pct(self):
        return (self.delta / self.budget * 100.0) if self.budget else 0.0

    def verdict(self, threshold):
        if abs(self.pct) <= threshold:
            return "ok"
        return "OVER" if self.delta > 0 else "under"


def budget_for(cfg, card_type, energy, rarity):
    dials = cfg["budget"].get(card_type) or cfg["budget"]["guy"]
    base = value(energy + 1, dials["base"], dials["per"], dials["ramp"])
    return snap5(base * cfg["rarityMultiplier"].get(rarity, 1.0))


def evaluate(card, cfg, abilities, fields):
    r = Result(card)
    r.budget = budget_for(cfg, r.type, r.energy, r.rarity)
    drawbacks = set(cfg["drawbacks"]["ids"])
    stats_cfg = cfg["stats"]
    total = 0.0

    # ---- stats: per-point, plus a surcharge on the total above totalFree ----
    if r.type == "guy":
        a, h = card.get("baseAttack", 0), card.get("baseHealth", 0)
        over = max(0, a + h - stats_cfg["totalFree"])
        surcharge = stats_cfg["totalRamp"] * over * (over + 1) / 2
        total += stats_cfg["attack"] * a + stats_cfg["health"] * h + surcharge
        r.lines.append((f"attack {a} x {stats_cfg['attack']}", stats_cfg["attack"] * a))
        r.lines.append((f"health {h} x {stats_cfg['health']}", stats_cfg["health"] * h))
        if surcharge:
            r.lines.append((f"total-stat surcharge ({a + h} stats, {stats_cfg['totalFree']} free)",
                            surcharge))

    def charge(label, eid, x, table):
        nonlocal total
        spec = table.get(eid)
        if spec is None:
            r.unknown.append(eid)
            r.lines.append((f"{label}  (UNPRICED - counted as 0)", 0.0))
            return
        v = value(x, spec[0], spec[1], spec[2])
        if eid in drawbacks:
            total -= v
            r.lines.append((f"{label}  DRAWBACK", -v))
        else:
            total += v
            r.lines.append((label, v))

    # ---- abilities ----
    for ab in card.get("abilities") or []:
        eid, x = ab.get("id"), ab.get("x", 1)
        charge(f"{eid}:{x}", eid, x, abilities)

    # ---- spell fields ----
    if r.type == "spell":
        for fname in ("damageAmount", "healAmount", "buffAttack", "buffHealth",
                      "drawCount", "tutorCount", "lifeCost", "sacrifice"):
            if card.get(fname):
                charge(f"{fname} {card[fname]}", fname, card[fname], fields)

        # destroy is all-or-nothing (a flat price); a stat limit REPLACES that
        # price with one that grows with the limit, never above the full one.
        if card.get("destroy"):
            limit = card.get("destroyStatLimit") or 0
            if limit > 0 and "destroyStatLimit" in fields and "destroy" in fields:
                full = value(1, *fields["destroy"][:3])
                v = min(value(limit, *fields["destroyStatLimit"][:3]), full)
                total += v
                r.lines.append((f"destroy a guy with attack+health < {limit}", v))
            else:
                charge("destroy", "destroy", 1, fields)

        # A flat price whichever guy it names: the summoned card isn't looked at.
        summoned = card.get("summonEachLaneCardId")
        if summoned:
            charge(f"summons {summoned} in each lane", "summonEachLane", 1, fields)

        gid = card.get("grantAbilityId")
        if gid:
            charge(f"grants {gid}:{card.get('grantAbilityX', 1)}", gid,
                   card.get("grantAbilityX", 1), abilities)

    # ---- conjure lives on the shared card base, so guys can have it too ----
    conj = (card.get("conjure") or {}).get("count")
    if conj:
        charge(f"conjure {conj}", "conjure", conj, fields)

    r.cost = snap5(total)
    return r


def suggested_bounty(cfg, r):
    """Kill reward = a percentage of the card's COST — what it actually spends.

    Cost, not budget, for the same reason the shop price is: budget is what a
    card's energy and rarity ALLOW, so paying out from it rewards the killer for
    the card's label rather than for what they actually killed. An undertuned
    Legendary would hand over a Legendary-sized bounty while being cheap to buy —
    at one point three guys here were worth more dead than they cost in the shop
    (Spiteful Brute: 35 to buy, 70 to kill). Paying from cost makes that
    impossible, since every rarity's percentage is at or below 50%.

    The percentage still falls as rarity rises, so the premium a Legendary spends
    on being a Legendary doesn't come back as a comeback fund for the player who
    beat it.
    """
    pct = cfg["bountyPercent"].get(r.rarity, 50)
    return snap5(r.cost * pct / 100.0)


# ------------------------------------------------------------------- output
def print_table(results, cfg, threshold):
    print(f"\n{'card':<24}{'type':<7}{'E':<3}{'rarity':<11}"
          f"{'cost':>6}{'budget':>8}{'delta':>8}{'pct':>7}  verdict   bounty")
    print("-" * 88)
    for r in results:
        v = r.verdict(threshold)
        b = suggested_bounty(cfg, r) if r.type == "guy" else "-"
        print(f"{r.card_id:<24}{r.type:<7}{r.energy:<3}{r.rarity:<11}"
              f"{r.cost:>6}{r.budget:>8}{r.delta:>+8}{r.pct:>6.0f}%  "
              f"{v:<9} {b:>6}")


def print_explain(r, cfg, threshold):
    print(f"\n=== {r.card_id}  ({r.type}, {r.energy} energy, {r.rarity}) ===")
    for label, gold in r.lines:
        print(f"   {label:<52}{gold:>9.2f}")
    print(f"   {'-' * 52}")
    print(f"   {'COST (what it spends)':<52}{r.cost:>9}")
    dials = cfg["budget"].get(r.type, cfg["budget"]["guy"])
    raw = value(r.energy + 1, dials["base"], dials["per"], dials["ramp"])
    mult = cfg["rarityMultiplier"].get(r.rarity, 1.0)
    print(f"   {f'BUDGET = {raw:.0f} ({r.type} E{r.energy}) x {mult} ({r.rarity})':<52}{r.budget:>9}")
    print(f"   {'DELTA':<52}{r.delta:>+9}   ({r.pct:+.0f}%  {r.verdict(threshold)})")
    if r.type == "guy":
        print(f"   suggested killRewardGold {suggested_bounty(cfg, r)}")
    if r.unknown:
        print(f"   UNPRICED: {', '.join(r.unknown)}")


# ------------------------------------------------------------- apply prices
# Matches just the one line, so a rewrite touches ONE line and leaves the file's
# formatting and line endings exactly as they were.
GOLD_RE = re.compile(r'("goldCost"\s*:\s*)(-?\d+)')
BOUNTY_RE = re.compile(r'("killRewardGold"\s*:\s*)(-?\d+)')


def apply_field(results, write, pattern, value_of, field, note):
    """Write one computed number into one JSON field, across the shown cards.

    Shared by --apply-gold and --apply-bounty: both rewrite a single line per
    card and honour whatever filters are active, so you can reprice one rarity at
    a time. Tokens are excluded unless --include-tokens, which keeps Clutter and
    the test cards at the 0 they are deliberately set to.
    """
    paths = {c["cardId"]: path
             for path, c in load_cards(include_tokens=True, with_paths=True)}

    pending, missing = [], []
    for r in results:
        path = paths.get(r.card_id)
        if path is None:
            continue
        # newline="" so CRLF round-trips untouched.
        with open(path, "r", encoding="utf-8", newline="") as f:
            text = f.read()
        m = pattern.search(text)
        if m is None:
            missing.append(r.card_id)
            continue
        old, new = int(m.group(2)), value_of(r)
        if old != new:
            pending.append((r, path, text, m, old, new))

    if missing:
        print(f"no {field} field in: {', '.join(missing)} - skipped\n")

    if not pending:
        print(f"Every card's {field} already matches. Nothing to do.")
        return

    print(f"\n{'card':<24}{'rarity':<11}{'old':>6}{'new':>6}{'change':>8}")
    print("-" * 55)
    for r, _, _, _, old, new in sorted(pending, key=lambda t: -(t[5] - t[4])):
        print(f"{r.card_id:<24}{r.rarity:<11}{old:>6}{new:>6}{new - old:>+8}")

    total_old = sum(old for *_, old, _ in pending)
    total_new = sum(new for *_, new in pending)
    print(f"\n{len(pending)} card(s) would change "
          f"({total_old} -> {total_new} gold across them).")

    if not write:
        print("DRY RUN - nothing written. Re-run with --write to apply.")
        return

    for r, path, text, m, _, new in pending:
        new_text = text[:m.start(2)] + str(new) + text[m.end(2):]
        with open(path, "w", encoding="utf-8", newline="") as f:
            f.write(new_text)
    print(f"WROTE {len(pending)} card file(s).")
    print(note)


def apply_bounty(results, cfg, write):
    """Set each guy's killRewardGold to a percentage of its COST.

    Spells have no killRewardGold (they never sit on the board to be killed), so
    they are skipped rather than reported as missing the field.
    """
    guys = [r for r in results if r.type == "guy"]
    apply_field(
        guys, write, BOUNTY_RE, lambda r: suggested_bounty(cfg, r), "killRewardGold",
        "killRewardGold is baked into the card assets and hashed into "
        "NetProtocol.Fingerprint, so run Cards > Pipeline > Import All in Unity "
        "before playing - and BOTH players need to, or the handshake will reject "
        "the mismatch.")


def apply_gold(results, write):
    """Write each card's computed COST into its goldCost - the shop sticker price.

    COST, not budget, deliberately. Budget is what a card's energy and rarity
    ALLOW it to spend, so pricing from it would charge the same for a 3/3 and a
    1/1 in the same slot. Cost is what the card actually spends, so a card that
    is over-tuned on purpose is simply expensive and the shop price tells the
    truth about its power. Budget keeps its own job: the line cost-check
    measures drift against.
    """
    apply_field(
        results, write, GOLD_RE, lambda r: r.cost, "goldCost",
        "goldCost is baked into the card assets and hashed into NetProtocol, so "
        "run Cards > Pipeline > Import All in Unity before playing.")


# --------------------------------------------------------------------- main
def main():
    cfg, abilities, fields = load_config()

    p = argparse.ArgumentParser(
        description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--rarity", choices=RARITIES, action="append",
                   help="only this rarity (repeatable)")
    p.add_argument("--type", choices=["guy", "spell"], help="only guys or only spells")
    p.add_argument("--over", action="store_true", help="only overcosted cards")
    p.add_argument("--under", action="store_true", help="only undercosted cards")
    p.add_argument("--threshold", type=float, default=cfg.get("defaultThreshold", 25),
                   help="percent off budget before a card is flagged (default %(default)s)")
    p.add_argument("--energy", type=int, action="append", help="only this energy cost (repeatable)")
    p.add_argument("--explain", nargs="*", metavar="CARD",
                   help="line-by-line math; no ids = every card shown")
    p.add_argument("--include-tokens", action="store_true",
                   help="include token/test cards (hidden by default)")
    p.add_argument("--sort", choices=["pct", "delta", "id", "energy"], default="pct")
    p.add_argument("--apply-gold", action="store_true",
                   help="set each card's goldCost (shop price) to its computed cost; "
                        "dry run unless --write")
    p.add_argument("--apply-bounty", action="store_true",
                   help="set each guy's killRewardGold to its rarity's share of its cost; "
                        "dry run unless --write")
    p.add_argument("--write", action="store_true",
                   help="actually write the files for --apply-gold / --apply-bounty")
    args = p.parse_args()

    results = [evaluate(c, cfg, abilities, fields)
               for c in load_cards(args.include_tokens)]
    shown = len(results)

    if args.rarity:
        results = [r for r in results if r.rarity in args.rarity]
    if args.type:
        results = [r for r in results if r.type == args.type]
    if args.energy:
        results = [r for r in results if r.energy in args.energy]
    if args.over:
        results = [r for r in results if r.pct > args.threshold]
    if args.under:
        results = [r for r in results if r.pct < -args.threshold]

    key = {"pct": lambda r: -r.pct, "delta": lambda r: -r.delta,
           "id": lambda r: r.card_id, "energy": lambda r: r.energy}[args.sort]
    results.sort(key=key)

    if args.apply_gold:
        apply_gold(results, args.write)
        return

    if args.apply_bounty:
        apply_bounty(results, cfg, args.write)
        return

    if args.explain is not None:
        targets = ([r for r in results if r.card_id in args.explain]
                   if args.explain else results)
        for r in targets:
            print_explain(r, cfg, args.threshold)
    else:
        print_table(results, cfg, args.threshold)

    flagged = sum(1 for r in results if r.verdict(args.threshold) != "ok")
    unpriced = sorted({e for r in results for e in r.unknown})
    print(f"\n{len(results)} of {shown} card(s) shown, {flagged} outside "
          f"+/-{args.threshold:.0f}%.")
    if unpriced:
        print(f"UNPRICED effects (counted as 0): {', '.join(unpriced)}")
    print("Dials: Assets/GameData/abilities.json (abilities) + tools/costing.json "
          "(everything else). Advisory - nothing is blocked.")


if __name__ == "__main__":
    main()
