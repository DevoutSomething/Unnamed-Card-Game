# CLAUDE.md — Unnamed Card Game

A Unity (6000.4, URP) 2-player lane-battler card game. Local hot-seat or online
(TCP, host-authoritative). Cards are guys (placed in 5 lanes × front/back slots)
or spells. Heroes have two archetypes that decide which cards they can draft/shop.
`CHANGELOG.md` is the human-facing history; this file is the working guide.

## Architecture (the one rule: Core decides, Client displays)

- **`Assets/Scripts/Core/`** — pure-ish C# game rules, no scene dependencies.
  - `Server/CommandResolver.cs` — **the referee**. Every change to the game is a
    `Command` (`Core/State/Commands.cs`) resolved here into `GameEvent`s
    (`Core/State/GameEvents.cs`). Rejections are `CommandRejectedEvent`, never exceptions.
  - `State/GameState.cs`, `State/Player.cs`, `CardInstance.cs` — the whole match state.
  - `State/RotationDefinition.cs` — the turn table (see Rules).
  - `Server/CardPoolRoller.cs` — what a hero can be offered (shop/draft/packs).
  - `Packs/` — the pack system (see **Card packs** below). `State/MatchEventCatalog.cs`,
    `Lanes/LaneCatalog` — hardcoded catalogs.
  - `Abilities/` — ability definitions + `AbilityRuntime.Sum(...)`.
- **`Assets/Scripts/Client/`** — `GameController` (MonoBehaviour entry point; submits
  commands, redraws on every event batch — or lets `BoardAnimator` play it out first) and `View/*` (all UI **built from code**:
  `BoardView`, `ShopView`, `DraftView`, `AugmentView`, `LobbyView`, `DevPanelView`).
  The scene is nearly empty. Views never contain rules.
- **`Assets/Scripts/Net/`** — online play (see **Networking** below).
- **`Assets/Scripts/ScriptableObjects/`** — `CardDefinition` (+ Guy/Spell), loaders.
- **`Assets/Scripts/Editor/`** — `CardPipeline` (Unity menu) + NUnit EditMode tests in `Editor/Tests/`.

## Networking

**Model: host-authoritative, full-state replication, 2 players, plain TCP.**
- `GameController` picks the `IGameServer`: `LocalGameServer` (hot-seat),
  `NetworkHostServer` (host = **player 0**, runs the real `CommandResolver`), or
  `NetworkClientServer` (guest = **player 1**, never resolves anything).
- Host flow: every command — the host's own clicks and the guest's — goes through
  `ResolveAndBroadcast`: resolve → raise `OnEvents` locally → send the guest a
  `StateUpdateMessage { State, Events }` (the **entire** `GameState` + that batch). The
  guest replaces its state wholesale and raises the same events. No prediction, no
  deltas — the guest sees its own action after one round trip. Desync is impossible by
  construction (verified: guest state byte-identical after every step of a 6-rotation match).
- Guest flow: clicks become `SubmitCommandMessage`. The host **drops any guest command
  whose `PlayerId != 1`** — so a guest can't act for the host, and guest-sent
  system commands (`ForceEnd*`, `PlayerId -1`) are ignored; only the host's polls count.
- Wire: `NetChannel` = length-prefixed (4-byte LE) UTF-8 JSON frames, max 16 MB, a read
  thread → queue → `Pump()` on the main thread (call every frame; `GameController.Update`
  does). `NetJson` uses Newtonsoft with `TypeNameHandling.Auto` and a **short-name binder**
  covering every concrete `Command`/`GameEvent`/`NetMessage` type — new records are
  wire-ready with no registration. `GameState` deserializes via its `[JsonConstructor]`;
  any public settable property / public field on `GameState`/`Player`/`CardInstance`
  rides along automatically (computed get-only properties are written but ignored;
  use methods like `IsNewTurnPending()` for time-dependent checks).
  `Player.CardBack` is `[JsonIgnore]` (asset references can't cross the wire).
- Handshake: guest sends `JoinRequestMessage { PlayerName, HeroId, Fingerprint, RejoinToken }`
  → host replies `WelcomeMessage { YourPlayerId = 1, SessionToken, Rejoined }` or
  `JoinRejectedMessage { Reason }` (game full, match in progress, **build mismatch**),
  sent with `NetChannel.SendAndClose` so the reason arrives (no connection reset). A new
  connection can do NOTHING until it has joined (pending list) and is dropped if silent
  for `NetChannel.SilenceTimeoutMs` (10 s) — a stray connection can't lock the room.
- **Liveness**: after the handshake both sides send `HeartbeatMessage` from a background
  timer (every timeout/5); every read has the silence timeout, so a vanished peer (crash,
  sleep, Wi-Fi) is noticed in ≤10 s. Heartbeats never reach the game. `Application.runInBackground
  = true` (GameController.Start): the host's Update resolves BOTH players' moves.
- **Room** (`Net/RoomState.cs`, owned by the host, broadcast as `RoomStateMessage` on every
  change): two seats (name, hero, guest `Ready`, `InRoom`, `Connected`), `MatchRunning`,
  chat (last 50, 200 chars; system lines have Seat -1). Guest → host: `RoomHeroMessage`
  (ignored while Ready), `RoomReadyMessage`, `RoomChatMessage`, `RoomReturnMessage`
  (back from results). `CanStart` = guest present, in room, ready. Game over (detected in
  `ResolveAndBroadcast`) → `MatchRunning` false, both on results → Back to Room = rematch.
  A match starts on the guest at the first `StateUpdateMessage` after the room says
  `MatchRunning` (stray states outside a match are ignored).
- **Rejoin**: a guest dropping mid-match keeps the seat (`Connected = false`); only the
  holder of its `SessionToken` may retake it, and gets the current state immediately.
  The guest's GameController retries every 2 s (~2 min) behind a blocking "reconnecting"
  banner; the host sees "waiting for them to rejoin" + End Match. A deliberate leave sends
  `ByeMessage { Reason }` (the text the OTHER player sees) — never mistaken for a drop.
  `OnDestroy`/Menu ▸ Leave/Main Menu all say goodbye.
- **Getting in** (no servers): `LanDiscovery` — the host's `LanBeacon` broadcasts a JSON beacon
  (UDP 47777, every 1 s, all adapters' subnet broadcasts + loopback); `LanBrowser` lists
  them (expire 3.5 s; status open/full/playing/rejoin; flags a different fingerprint).
  `InviteCode` — IPv4+port+CRC-8 as Crockford base-32 `XXXX-XXXX-XXXX` (every 1-symbol
  typo caught; O/I/L forgiven). `PortMapper` — UPnP (SSDP → device XML → SOAP AddPortMapping,
  lease 2 h renewed, removed on close; 718/725 handled; CGNAT detected); the code is built
  from the router's public address. "Find my public address" (api.ipify.org) only on click.
- **Build fingerprint** (`NetProtocol`): a hash of `NetProtocol.Version` + every card's
  id/type/cost/gold/stats/rarity/archetypes/tags/abilities + every ability's rules +
  hero archetypes + augment rarity/abilities. Needed because the guest renders
  cards/tooltips from **its own local assets** while the host plays by its own. **Bump
  `NetProtocol.Version`** (now **16**) when adding a command/event/message/state field an
  older build couldn't follow; content changes are hashed automatically (so both players
  must have run Import All on the same data).
- Timers (shop/augment/draft deadlines, interlude pause, post-combat turn pause, hand-choice
  deadlines) are `DateTime` stamps set by the **host's** clock. Each `StateUpdateMessage`
  carries `HostUtcTicks`; the guest estimates its clock skew (`ClockSkew`, least-delayed
  of the last 20 samples) and `ClockSync.Rebase` moves EVERY public `DateTime?` on
  GameState/Player onto its own clock (found by reflection — new stamps need no code).
  Deadlines are enforced by `ForceEnd*Command`s, sent **only by the authority** (host /
  local); they're no-ops until the resolver's own clock agrees.
- Per-client identity: online `_actingPlayerId` is fixed (0/1), so `ShopViewerId`,
  `DrafterId`, the "YOUR TURN" popup and the hand/board perspective all use it; hot-seat
  (`IsHotSeat`) follows the active player and adds P1/P2 toggles in shop/augment.
- Online is **never** `TestMode`: no dev tools, no Test Pack (resolver-enforced).
- Not hidden-info safe: the guest receives both hands/decks (the UI only shows card
  backs). Fine for friends; a redacted per-player view would be the fix (user chose to
  leave it for a later pass).
- UI: main menu (`LobbyView`: name field, Play Online, Local Match, "Select Hero · X") ▸
  **Play Online** (two cards: HOST A GAME | JOIN A GAME = LAN list with avatars + invite
  code / IP box; "Playing as" name chip top-right; Back top-left) → **RoomView** (canvas
  30: seat cards = avatar, name + **Rename** on your own seat, HOST/GUEST · YOU, hero ‹ ›,
  status dot + READY chip; invite panel with code/Copy/router status; chat; Start/Ready +
  Close/Leave) → match. Hero select = 3×2 tile grid with a Player 1/2 switch.
- **Your name** lives in `GameController.PlayerName` (PlayerPrefs `ucg.playerName`; first
  run = "Player NN"). Every name field (menu, Play Online chip, room Rename) calls
  `SetPlayerName`, which saves it, refreshes the others, and in a room renames the seat
  (host: `SetHostName`, which also updates the LAN beacon; guest: `RoomNameMessage`, v11).
- **No-overlap layout rule** for these screens: cards are `UiKit.Card` flow layouts — every
  label is a `FlowLabel` as tall as its wrapped text (never a fixed height for wrapping
  text); single-line names in fixed slots go through `UiKit.SetFitted` (shortened with
  "…"); long lines elsewhere use best-fit (router status, connection banner); chat runs
  `UiKit.BreakLongWords`. Mocked with wrapping simulated (`lobby_mock.py` pattern): 0 overlaps
  with 20-char names and long errors. `MatchOverlayView` (canvas 45, over
  board/shop/draft) = connection banner + Leave confirm; the board's **MENU** button
  (phase bar, left) opens it. Game over online: **Back to Room** / Leave. LobbyView canvas
  is 60 (always above a match left behind). `UiKit` = the shared look (palette, rounded
  buttons, inputs). Online flow lives in `GameController.Online.cs` (partial);
  `UseServer()` swaps servers so rematches/rejoins never double-subscribe events.
- Over the internet: works when UPnP opens the port (automatic), or with a manual TCP 7777
  forward / a VPN like Tailscale (then "Find my public address" gives a code). CGNAT
  connections can't host directly — the room says so.

**Adding an online-safe feature checklist:** put the rule in `CommandResolver` behind a
`Command` (never in a view); keep any new state in public fields/settable properties;
use the acting player's id (`ShopViewerId`/`ActingPlayerId`), never "player 0"; any
client-side-only gating (like the turn pause) must be safe if skipped; time-based client
polls go through the `authority` check in Update; bump `NetProtocol.Version` if old builds
can't follow; verify with a headless host+guest over localhost (both servers are in
Assembly-CSharp and run outside Unity — pump both in a loop and compare
`NetJson.Serialize(host.State)` with the guest's, ignoring `*Utc` stamps, which the guest
rebases). The `nettest` harness pattern (scratchpad) covered: room, lockstep, forged and
pre-join commands, full/mismatch rejections, drop → rejoin, game over → rematch, Bye,
silent-host detection, clock rebase, invite codes, UPnP parsers, LAN discovery.

## Content pipeline (JSON is the source of truth)

- Cards: `Assets/GameData/cards/<cardId>.json` (filename must equal `cardId`).
  Abilities: `abilities.json` (trigger/effect/target; magnitude `x` per card; plus
  `costBase`/`costPerX`/`costRamp`, which **only** `tools/cost_check.py` reads).
  Heroes: `heroes.json` (exactly **2 archetypes** each — `HeroLoader` errors otherwise).
  Also `augments.json`, `borders.json` (one frame per rarity), `skins.json` (see **Skins** below).
- **Nothing is live until the user runs `Cards ▸ Pipeline ▸ Import All` in Unity**
  (bakes JSON → `Assets/Resources/Cards/*.asset`, copies abilities/heroes/augments into
  Resources). Always tell the user when a change needs it.
- Import never deletes: removing/renaming a card JSON leaves an **orphan `.asset` that
  the game still loads** (this caused a "PLACEHOLDER" card to linger). Delete the old
  `.asset` + `.meta` when renaming.
- `python tools/card_editor.py` — **the GUI**; see **Card Studio** below. Prefer it over
  hand-editing card/ability JSON.
- `python tools/cards.py validate | list | new | set | batch | rename` — run `validate`
  after editing card JSON. Costing is a separate tool; see **Costing audit** below.
- `python tools/cards.py art` — which cards still need artwork (`--real` lists the finished
  ones), every alternate art, and the arts whose cost/rules/stats the game doesn't print
  (paint doesn't follow a rebalance, so look at those after one). Real art today: Giant Ape
  and Ghost.
- `python tools/gen_placeholder_art.py` — placeholder card art (guys: stick figure,
  spells: violet orb), rarity frames, pack art + torn halves, UI fx sprites. Only writes missing files; `--force` never touches real card art.
  "Is this real art?" has ONE answer, `art_status()`: it compares **pixels** against
  `PLACEHOLDER_PRINTS`, the fingerprint of every filler picture ever drawn. Redraw a
  placeholder and it stops until you add the new fingerprint, so filler can't start passing
  for real art. (Unity's own `Create Placeholder Art` menu made flat squares no tool could
  recognise; it's gone.)
- **Import settings apply themselves** (`Editor/ArtImportRules.cs`) to everything under
  `GameData/art/` and `Resources/UI/`: sprite, no power-of-two resize, clean transparent
  edges, mipmaps on card art and frames. Filter mode is left alone (a portrait is pixel art).
- `python tools/fire_preview.py out.png [lean=… rise=…]` — numpy port of the fire shader.

### Card Studio (`tools/card_editor.py` + `tools/carddata.py`)
The authoring GUI (tkinter; needs `pip install tkinterdnd2`). Three tabs: **Cards**
(every field in its own section, the gold each one spends shown beside it, live
COST vs BUDGET header, drag-drop artwork), **Abilities** (abilities.json incl. the
cost dials), **To implement**. Create / edit / duplicate only — **no cardId rename
and no delete**, because both strand a baked `.asset` that keeps loading as a ghost.

The **Conjure** section is hidden until count > 0 and shows a live "picks N at random from
M matching cards: …" preview (`carddata.conjure_matches`, a mirror of `ConjureSpec.Matches`),
because filters that match nothing conjure nothing, silently — `ConjureFromSpec` returns
early rather than falling back. Each card is an independent `Rng.Pick`, so a small pool
repeats; the preview warns about that too.

`carddata.py` is the shared data layer and the only thing that writes these files:
canonical house style (2-space, CRLF, canonical key order, defaults omitted), verified
to round-trip every card with zero data change. It imports `cost_check.py` for the model
and `cards.py` for validation, so there is no second copy of either.

**The useful idea: `scan_wired()` reads the C# to find every `(trigger, effect, target)`
the engine actually asks for.** Abilities have no event bus — ~30 hand-written call sites
ask `AbilityRuntime.Sum(card, TRIGGER, EFFECT, TARGET)` at the moment each matters, so the
triple IS the behaviour and the name is decoration. A triple no call site asks for loads
cleanly and then does **nothing, with no error**. So the ability tab shows trigger / effect /
target as three free-form fields (any of the three can be an invented value) and grades the
combination live, in tiers that say how much work it is:
`THIS COMBO EXISTS` (one of the **45 card-wired triples** — zero C#) · `AUGMENTS ONLY`
(turndraw, energyboost, armyboost: `AugmentRuntime`-only, dead on a card) ·
`NEEDS CODE — one call site` (all three values real, nobody asks for the combination) ·
`NEEDS CODE — new trigger/effect/target` (not in the enum, so `AbilityLoader` can't even
parse it). When a combination isn't wired it also lists what IS wired with that trigger and
with that effect. Everything saves to `abilities.json` regardless; the dead ones land in
`tools/PENDING_ABILITIES.md`. The scanner knows three call-site shapes (`*Runtime.Sum*`,
handler guards, and `QueueHandChoices`, whose trigger is a parameter) — **a new shape must
be added to it**, and `self_check()` catches that, since every shipped ability must read as
wired.

It also diffs `Assets/GameData` against the baked `Assets/Resources` copies on launch.
That check exists because `entomb` was lost from abilities.json during the costing pass and
only the stale Resources copy kept Stone Warden working — the next Import All would have
silently killed it. Restored at `10/10/0` (half of one-sided `discard`, since entomb is
symmetric).

The **Artwork** box edits one art at a time (picker at the top: `base`, alternates, hero
skins) and everything in `skins.json` for it. It keeps the WHOLE picture on import — the game
does the cropping — and shows it with the cropped-off part dimmed, using the chosen layout's
real window (`carddata.layout_windows()` reads the C# table; `crop_box` mirrors
`UiSprites.CropRect`). Clicking the picture sets the focus point. Pictures are written the
moment you drop them; the other fields are saved with the card. Replacing **real** art asks
first (default No); filler doesn't. The list's third filter shows only cards that need art.

### Skins, alt arts and full arts (`Assets/GameData/skins.json`)
An **art** is a picture plus, optionally, an entry here with the same `cardId` + `artId`. It
changes how a card LOOKS and what it is called, never its rules (so no fingerprint, no
`NetProtocol` bump). Every field but the two ids is optional:

    { "cardId": "zap_01", "artId": "berserker", "hero": "berserker", "name": "Rend",
      "flavor": "...", "layout": "fullart", "hide": ["cost", "rules"], "focusX": 0.5, "focusY": 0.3 }

- **Plain alt art** = just `art/cards/knight_01__alt.png`, no entry. **Hero skin** = `hero`
  set. **Fancy alt** = name/flavor/layout/hide without `hero`. An entry for `base` gives the
  normal art flavor text or a focus point. An entry with no picture yet borrows the base
  art's picture, layout and `hide`, but already uses its own name and flavor text.
- **Which art shows** (`CardSkinLibrary.PickArt`): the owner's hero skin (always on) → the
  copy's `CardInstance.ArtId` → `base`. The owner's hero comes from
  `CardSkinLibrary.HeroOfPlayer`, set once by `GameController`. **Nothing sets `ArtId` yet**
  except F1 (each alternate art has its own Give row, `"cardId:artId"`): a collection screen
  is meant to. Hero skins beating a chosen art is a decision to revisit then.
- **The text box writes itself** (`Client/View/CardText.cs`): one KEYWORD per ability
  (granted ones too), then the card's `description`, then the art's flavor text in italics.
  Keywords only, by the user's choice: what an ability does is written out in ONE place, the
  explanation that opens when it's clicked. `CardText.Keyword` adds the number only if the
  ability's text uses `{X}` ("Defend 2", "Pierce"; `{X}0%` gives "Dodge 50%"). So a `description` holds ONLY what abilities can't say — spell effects, a
  conjure, "Aquatic." — and never a list of keywords; `cards.py validate` warns when one
  repeats an ability, or when a spell/conjure has no text at all. In an ability's own
  description, `{X}` is the number and "card(s)" becomes card/cards to match it.
- **A renamed card always shows its real name too**, small under the new one and in the
  hover panel. A description that says the card's own name writes `{name}` (none does today).
- **`hide`** = what the game doesn't print: `name`, `cost`, `rules`, `stats`,
  `frame`. Never at the truth's expense (`CardView.Bind`): attack/health always print in
  play, and a hidden number appears as soon as it differs from the card's normal one.
- **Layouts** are the `Layouts` table in `Editor/CardViewPrefabBuilder.cs`: `default`,
  `fullart` (tall window, rules on a plate over it), `fullcard` (the picture is the card).
  **Never edit the card prefabs by hand** — change the table and run `Cards ▸ Setup ▸ Build
  Card Layouts` (Import All only builds ones that are missing). `CardView` copes with any
  part a layout leaves out. A label on a plate is the plate's child; they hide together.
- **Frame = rarity.** A card's class is not drawn on it (the class badge was tried and
  removed); the hover panel names it. Rarity colours live in `Client/View/CardPalette.cs`,
  with a copy in `gen_placeholder_art.py` for the drawn frames and packs.
- `cards.py validate` checks every entry. `CardGallery` shows every art of every card.

### Costing audit (`tools/cost_check.py`)
**Advisory only** — it reports and filters, never edits a card, never blocks authoring,
always exits 0, and is not wired into `validate`. Pure tooling: no C# reads its dials, so
retuning needs no Import All and no `NetProtocol` bump. Covers guys **and** spells.

**One formula, used for budget, stats and effects alike:**

    value(n) = base + per*(n-1) + ramp*(n-1)*(n-2)/2

`base` = cost at n=1, `per` = what the first step up adds, `ramp` = how much *bigger* each
later step is than the last. So `base 10, per 10, ramp 5` gives 10, 20, 35, 55, 80. Because
`(n-1)(n-2)/2` is always a whole number, **keeping every dial a multiple of 5 keeps every
cost and budget a multiple of 5** with no rounding anywhere.

    cost   = stats + effects - drawbacks
    budget = value(energy+1) for the type, x RARITY_MULT, snapped to 5
    stats  = attack*A + health*H + totalRamp*(T-free)*(T-free+1)/2   [T = A+H]

Per-point stat costs are flat and **all** the escalation lives in the total surcharge, which
only bites above `totalFree`. Attack is worth double health because combat is simultaneous —
a dying guy still swings, so attack always pays out once while health is conditional.

**Where the dials live — two files, each owning what it prices:**
- `Assets/GameData/abilities.json` — `costBase`/`costPerX`/`costRamp` (+ optional `costNote`)
  on each ability. They sit next to the ability so adding one and forgetting to price it is
  impossible. `JsonUtility` ignores them, no C# reads them, and `NetProtocol.Fingerprint`
  hashes only `AbilityId:Trigger+Effect+Target+StatusId+CardId` — so retuning a price can
  never break a multiplayer handshake. **Never add a synthetic non-ability entry here**: the
  loader would put it in `AbilityRuntime.Database` and *that* does change the fingerprint.
- `tools/costing.json` — everything else: budget curve, rarity multipliers, stat dials,
  bounty percentages, and the spell **fields** (`damageAmount`, `drawCount`, `conjure`, …)
  that have no ability definition to live in.

**Shop price = a card's COST**, written into `goldCost` by `cost_check.py --apply-gold`
(dry run unless `--write`; it rewrites only that one line, preserving formatting). Cost, not
budget, **on purpose**: budget is what a card's energy and rarity *allow*, so pricing from it
would charge the same for a 3/3 and a 1/1 in the same slot. Cost is what the card actually
spends, so a card tuned above curve on purpose is simply expensive and the price never lies
about power. Budget keeps its own job — the line `cost-check` measures drift against.
Two consequences, both intended: **rarity stops predicting price** (an undertuned Mythic can
cost less than a Common), and **model error now reaches the shop directly**, which makes the
dials in `abilities.json` matter much more than when they only drove a report.
`goldCost` is hashed into `NetProtocol.Fingerprint`, so writing it needs **Import All** (a
content change — no `Version` bump).

**Rarity is steep on purpose** — `1.0 / 1.5 / 2.0 / 2.5 / 3.0`. Legendaries are hard to get
and should feel it; the intent is they spend the premium on *effects*, not a huge body.

**Kill bounty** is a percentage of a card's **COST** per rarity (`50/40/35/30/30`), written by
`cost_check.py --apply-bounty` (dry run unless `--write`; guys only, tokens skipped). Cost, not
budget, for the same reason the shop price is — budget is what a card's rarity *allows*, so paying
from it rewards the killer for the label rather than for what they actually killed. It was
budget-based until 2026-10-16, which made three guys **worth more dead than their shop price**
(Spiteful Brute: 35 to buy, 70 to kill). Every percentage is ≤ 50, so that is now impossible.
The percentage still falls as rarity rises, so a Legendary's premium doesn't come back as a
comeback fund for whoever beat it — but the payout now climbs with what the card actually spends
rather than with its label, so a weak Legendary pays out like the weak card it is. Only paid on
**combat** kills. `killRewardGold` **is** hashed into `NetProtocol.Fingerprint`, so changing it
needs Import All on **both** machines.

**These numbers are NOT fitted to the authored cards.** They anchor on a 2-energy Common guy
= 50 gold and otherwise follow design intent. Currently **17 of 44 non-token cards sit within
±25%**; the Common curve is tight (Knight, Battle Healer and Shieldbearer land exactly on
budget) while nearly everything Rare-and-up reads *under*, because those cards were authored
against a flat rarity assumption. A run that flags a lot of cards is the tool working.

**Open questions, not bugs:** 7 of 8 three-energy cards read ≈−35%, which is either an
E3 budget step one notch too steep or a genuinely weak E3 band — leave it until playtesting
says which. `bulk` and `spite` are continuous effects priced by estimate and need a human
look. Conjure *filters* and `spellTarget` aren't priced at all.

    cost_check.py                            # everything
    cost_check.py --over --threshold 40      # 40%+ overcosted only
    cost_check.py --under --rarity Epic      # undercosted Epics
    cost_check.py --type spell               # spells only
    cost_check.py --explain giantape_01      # line-by-line math
    cost_check.py --apply-gold               # preview shop prices; --write to apply
    cost_check.py --apply-bounty             # preview kill bounties; --write to apply

### Recipes
- **New card**: write JSON → `cards.py validate` + `cost_check.py` → art script → Import All.
- **New ability effect**: add to `AbilityEffect` enum, wire it in `CommandResolver`
  (effects are hand-wired, e.g. `AddCardsToEnemyDeck`), add to `abilities.json`
  (optional `cardId` field for card-creating effects), describe it in
  `CardPreviewLayer.TriggerText`/`EffectRows` if it needs a special hover explanation.
- **Token / non-collectible card**: tag `"token"` → excluded from shop, draft, conjure,
  random starter decks, empty-deck draws (`CardDefinition.IsToken`). Example: `clutter_01`.
- **New pack**: edit `tools/packs/catalog.py` (or use Pack Studio) and run
  `python tools/gen_packs.py`. **No Import All** — see **Card packs** below.
- **Rarity**: `Common < Rare < Epic < Mythic < Legendary` — an **ordinal enum** stored as
  ints in `.asset` files. Inserting one shifts later values; renumber affected assets
  (borders' `RarityForDefault`, card `Rarity`, conjure filters). Lists of rarities live in
  CardPoolRoller, PackRoller (`RaritiesLowToHigh`), `tools/packs/model.py`, CardPalette,
  AugmentView, `cards.py`, `tools/costing.json`, `borders.json`.


## Card packs (v2 — Python-authored, C#-compiled)

**`docs/MAKING_PACKS.md` is the manual** - how the system works, how a pack opens,
how it is priced, how the shop is built, every field, recipes and troubleshooting.
Why it works this way: `docs/PACKS_DESIGN.md`.
What is modelled but not yet wired: `docs/PACKS_TOWIRE.md` — **read that before
assuming a pack field does anything.**

- **Source of truth is Python.** `tools/packs/catalog.py` holds the packs as class
  instances; `python tools/gen_packs.py` (or **Cards ▸ Pipeline ▸ Generate Packs**)
  emits `Assets/Scripts/Core/Packs/PackCatalog.Generated.cs`, which Unity compiles
  on its own. **No JSON and no Import All** — packs are plain C# classes, not
  ScriptableObjects, so they hold strings (`ArtId`, `OpenAnim`) rather than asset
  references and never touch the card bake. Hand-written packs go in
  `PackCatalog.Manual.cs`, which the generator never overwrites.
- **A pack is slots.** `PackSlot` = a `CardFilter` (rarity / class / hero / tribe /
  tags / card ids / energy / type / ability / stats / deck ownership / gold), an
  optional rarity weight table, a `KeepMode`, and optional transmutes or non-card
  payloads. `PackRoller` (Core/Server) is the only place pack randomness happens and
  goes exclusively through `state.Rng`.
- **No fallback chains.** A rarity weight with no card behind it is dropped and the
  rest renormalized, so a pack is always full; a slot matching nothing comes back
  empty. Both raise `PackContentWarningEvent`, deduplicated per pack. Judge
  reachability on the slot's *whole* matching pool, never on what duplicate
  prevention has left — otherwise spending a pack's only Epic reads as a content gap.
- **Stock is per SHOP SLOT**, not per pack: `Player.PackStock` holds one
  `PackStockEntry` per slot, re-rolled on shop entry and cleared on leaving, so the
  same pack in two slots is two supplies. A pack declares what it brings (`stock`,
  now 1 for everything but the Test Pack); a slot may override it
  (`ShopSlot.StockOverride`); `Player.PackStockBonus` deepens every limited slot.
- **Rerolls are per SLOT too** (`PackStockEntry.RerollsLeft`, seeded from
  `ShopSlot.Rerolls` + `Player.ShopRerollBonus` on entry). One pool per player could
  only ever mean "more rerolls"; per slot, an effect can say "+1 on every slot", "+2 on
  two random slots" or "+1 on the slots holding a Premium pack" and mean three different
  things. A slot that may not be rerolled is never given a charge it couldn't spend, and
  rerolling a slot deliberately does NOT refill the charge that paid for it.
- **`ShopRoller`** (Core/Server) rolls the lineup — the pack-level twin of `PackRoller`,
  same no-fallback rules. **`ShopSlotEffects`** is the ONE place anything changes a
  lineup afterwards: `AddStock` / `AddRerolls` / `MakeFree` / `Reroll` / `BumpTier`.
  Each takes an `Amount` ("all", "2 at random", "exactly 1") AND an optional `PackFilter`
  matched against the pack sitting in the slot, so an effect can be about a KIND of slot
  without a second vocabulary. The filter runs before the amount, so "2 random Premium
  slots" means two of the Premium ones. A **locked** slot is skipped by all of them,
  which is what protects the free slot. Nothing in the game grants these yet (phase 4) —
  **F1 ▸ SHOP SLOTS** drives them by hand.
- **Packs are model-priced** (`PackPricing`):
  `price = SUM(slotEV x realization(keep) x slot.Mult) x Markup`, snapped to 25.
  `slotEV` is the average `goldCost` of the cards that slot can actually roll — so
  rebalancing a card reprices every pack holding it, with no second costing model.
  `realization` is computed from the keep mode (Auto 1.0, Any 0.75, Exactly 0.6,
  PickOne best-of-k > 1), never authored; `Markup` is the one authored dial.
  A slot with `HeroPool` prices **per hero**, so `PriceFor(state, player)` is the real
  API and `GoldCost` is only the global fallback. Only the free and test packs pin a
  `PriceOverride`. Today the Legendary Pack prices BELOW the Rare Pack for heroes with
  no in-class Mythic/Legendary — Mythics average 25 gold, less than a Common. That is
  the model reporting a card-costing gap, not a pricing bug; fix it in `cost_check.py`.
- **F1 ▸ Simulate a pack** (`PackSimulator`, dev only) opens one 1000x on a scratch
  state and reports the real rarity spread, price vs worth, and every dead filter.
- **A shop tile** is the pack art, its price strip, and a row of two little chips
  underneath for the things that belong to the SLOT rather than the pack in it:
  `REROLL n` (n = **that slot's** charges, greyed at 0 rather than hidden, so it says
  WHY it can't be clicked) and the stock (`3 LEFT` / `1 LEFT` / `0 LEFT` / `NO LIMIT`).
  A locked slot shows only the stock chip; the header's "n REROLLS" is the shelf total.
- **Hovering a shop tile** lifts it off the shelf with a shadow and a glow, and fills
  the details card below: description, the authored odds per rarity, where it draws
  from, that slot's stock, and tags. The odds are the AUTHORED ones, deliberately — a
  weight no card can satisfy still shows, because the shop is not where you learn about
  a content gap; the simulator is.
- **The shop lineup is state.** `ShopView` renders `Player.PackStock`; it must never
  decide for itself which packs exist, or the view's filter and the resolver's drift
  and a tile becomes permanently unbuyable.
- **Pack Studio** (`python tools/pack_editor.py`) edits all of it: folding sections,
  searchable choice boxes, tag chips, hover details, and linked (`derive`) vs separate
  (`copy`) duplicates. Each slot shows **how many cards it can actually roll** as you
  type, red when that is zero — the roller leaves an unmatched slot EMPTY rather than
  substituting, so it is the one number worth seeing while authoring. Slots are edited
  as **types × copies** (GUI-only grouping via `group_slots`/`expand_groups`; the pack
  stays a flat list, i.e. `Slot(...) * n`), and a **slot library**
  (`tools/packs/library.py` → `slot_library.py`, authoring-only, insert = copy) offers
  saved slots plus every slot any pack already uses. Saving rewrites `catalog.py` in a canonical style via
  `tools/packs/writer.py`, which **refuses to write anything it cannot round-trip**
  and keeps a `.bak`. Per-pack comments belong in the pack's `note=` field; loose
  comments in `catalog.py` do not survive a GUI save.
- **`tools/packs/cardmatch.py`** is the Python mirror of `CardFilter.Matches` plus the
  hero-pool rule, so the GUIs can answer "what does this slot roll?" without Unity. It is
  only trustworthy because it is **diffed against the real C#**: the headless pool audit
  runs the compiled `CardFilter` over the real cards for a battery of filters x every hero
  and dumps the matching ids; `check_filter_parity.py` rebuilds the same battery in Python
  and requires an exact match (currently 180 rows, 30 filters). It deliberately cannot
  judge `allow_in_deck` / `only_in_deck` / `energy_at_most_my_max` (they need a live
  player) and reports them via `ignored_fields` instead of guessing.
- **Both studios share `tools/packui.py`**: `SearchCombo` (entry + ▾ + a scrollable
  `DropdownList` that typing narrows in place) and `TagBox` (the same list, adding chips).
  `SearchCombo` takes `textvariable=`, which is how Card Studio adopted it without
  rewriting its form plumbing. A break here breaks every choice field in both tools, so
  it has its own smoke test.
- `python tools/packs/selftest.py` checks the authoring layer (copy vs derive, the
  validator, deterministic generation, and that the generated C# matches the source).

## Rules checkpoints (as of the latest work)

- Rotation: `P0 P1 P1 P0 | Combat | P1 P0 P0 P1 | Combat | interlude`. A player's first
  action slot in a stretch is guys-only, the second is spells-only.
- **Draw step = the top of each stretch, both players** (`Rotation.IsDrawStepSlot`, the
  first action slot after a combat/interlude; `CommandResolver.DrawStep`): like Magic's
  draw step but shared — "draw, P0 P1 P1 P0 | Combat | draw, P1 P0 P0 P1". Each player draws
  `CardsDrawnPerTurn` (1) + DrawStep augments, the player about to act first, before anyone
  acts. **No draw in the opening stretch** (`IsOpeningStretch`: rotation 0 before the
  first combat) — the opening hand is that draw. (Until 2026-10-19 each player drew at their
  OWN first slot, so the second player's card arrived mid-stretch.)
- **Start of turn = a player's FIRST slot of a stretch** (`GameState.IsMainActionSlot`),
  in `CommandResolver.ApplyStartOfTurn`, after the draw step: StartOfTurn effects only
  (goldgen/regen/heroregen/goldsteal/Dividends). The later spell slot continues that turn —
  no triggers. So each player's turn starts twice per rotation. Combat's
  `StartNewEnergyBlock` only refills energy + lane upkeep; it never draws.
- Interlude cycle (`Rotation.InterludeCycle`): **Augment → Shop → Event → Shop**, repeat.
- **Economy**: `StartingGold = 100`, dealt in `HandleStartGame` — **not** the `Player` ctor,
  so a Player built for a test starts broke. Then **round income** in `StartNewEnergyBlock`:
  `GoldIncomeBase + GoldIncomeRampPerRotation * RotationIndex` (50 + 20/rotation) per energy
  block — after each combat, **twice a rotation**, on the same beat the energy cap grows.
  That cadence is also why max energy really climbs **+2 per rotation, not +1**. Both the
  opening purse and income go through `MutationHelper.GiveGold`, so each emits a
  `GoldGainedEvent` like every other gold change. Before income existed, every coin after
  the opening purse came from kill bounties, so a player losing on board earned nothing and
  could never buy back in. Bounties still only pay on **combat** kills
  (`CombatResolver.AwardDeathRewards` skips spell kills and lane hazards).
  Shops land at the end of rotations 1, 3, 5, … so an unspent player reaches a shop with
  roughly 340 / 740 / 1300 gold — the first shop deliberately can't afford a pack.
- After a combat that leads straight into a turn: a **2 s "next turn" pause**
  (`GameState.NewTurnStartsUtc`; enforced **client-side only** — tests skip through combat).
  Shop/Augment have their own 3 s reveal pause (`InterludeOpensUtc`).
- Hand cap `CommandResolver.MaxHandSize = 9` (public). Full hand: draws stay in deck,
  conjures are lost. Deck size 10; random starter decks hold **at most 3 spells**
  (Berserker's authored base deck has 5 — intentionally untouched).
- Draft: keep-4-cut-4 opening ceremony. UI (`DraftView`): big centre card, red CUT /
  green KEEP panels with one numbered slot per pick (kept = decided offers minus
  `DraftCut`), big ✕ CUT / KEEP ✓ buttons, swipe left/right (`DraftSwipe`), ← / A and
  → / D keys. Same Keep/CutDraftCard commands as ever. **Online it is simultaneous**
  (`StartGameCommand.SimultaneousDraft` → `GameState.SimultaneousDraft`, set by the host):
  both players pick at once on ONE shared timer, whoever finishes first sees a waiting
  screen, and the timeout auto-finishes everyone still picking. Hot-seat stays sequential
  (P0 then P1, a fresh timer each), since it's one screen. `DraftingPlayerId` is then just
  the lowest-id player still picking. **Offer odds** (`CommandResolver.Draft*Weight`):
  Rare 75 / Epic 15 / Mythic 10, never Common or Legendary — passed to
  `CardPoolRoller.RollOne` as a rarity table, where a 0 means NEVER (ruled out up front),
  unlike the shop's default knobs, where a zero-weight rarity is still a last resort. A
  rarity the hero has no cards of is dropped and the rest renormalized. The empty-pool safety
  net (`RollFallbackDraftOffers`) keeps the floor too, unless the catalog has nothing at it.
  **The guest rebuilds state from JSON, so two lists never share a `CardInstance`**: compare
  by `InstanceId`, never `Contains`/reference (that was the guest's "8 keeps, 4 cuts").
  Augments: 4 total in `augments.json`.
- **Shop (v2): packs only, no individual card offers.** The lineup is authored
  (`set_shop(...)` in `tools/packs/catalog.py`) and **rolled per player on shop entry**
  into `Player.PackStock` — 6 slots today plus a test-only 7th, slot 0 the guaranteed free
  pack. A slot names a pack or holds a filtered pool; a pool picks by `shop_weight`
  (0 = never), unreachable tier weights are dropped and reported, and a slot that matches
  nothing is **left out** rather than substituted. Pack weights (Free 650/300/40/8/2
  per-mille = 65/30/4/0.8/0.2%; Rare 0/75/10/10/5; Legendary 0/25/50/18/7; Test one each of
  Rare/Epic/Mythic/Legendary, local only) are relative to their own pack's total, so a pack
  needing sub-1% odds can use a per-mille scale. **Prices are model-computed per hero**
  (`PackPricing`, see Card packs below); the dead `packPricing` block that used to sit in
  `tools/costing.json` is gone. Buying names the SLOT (`BuyPackCommand.SlotIndex`), so the same
  pack in a free slot and a paid one is unambiguous and a stale click is refused rather than
  redirected. Rerolls are charges **on the slot** (`PackStockEntry.RerollsLeft`,
  `RerollShopSlotCommand`), refused without spending one when the slot is empty of
  charges or has no alternative pack. Deck thinning ("Edit Draw Pile")
  stays. Must Add/Skip before Done Shopping. Shop timer **60 s** (`CommandResolver.ShopTimeLimitSeconds`, public);
  last 15 s: red pulsing timer + one-off banner, translucent 3-2-1 pop (`ShopView`).
  A pack still open at the timeout is **submitted**: the cards selected so far are
  added (`Player.OpenPackSelected`, synced on every click via `SelectPackCardsCommand`
  so the host's clock can submit the guest's picks), unselected ones discarded.
- **Who can be offered a card** — one rule, `CardPoolRoller.ClassifyForPlayer`, used by
  the shop, the draft, every `hero_pool` pack slot, random starter decks and conjures.
  Read in this order: **signed** (`heroes: [...]`) is exclusive to those heroes and the
  archetypes aren't even looked at — it is a LIST, so it is also how a card is shared
  between named heroes with no class at all (`heroes: ["thief","berserker"]`), and a
  signed card's archetypes still describe what it IS for conjure/pack filters; **no real
  class** (Colorless-only or none) is neutral and offered to everybody; otherwise the
  card's own **`archetypeMatch`** decides —
  `"All"` (the default) wants a hero holding *every* archetype listed, `"Any"` wants just
  one. Heroes have exactly two classes, so the modes only differ on a card listing two or
  more: `All` makes it hero-defining, `Any` shares it across both classes. Tokens are
  never offered. `All` is the enum's zero value, so cards baked before the field existed
  keep the behaviour they had. `cards.py validate` **errors** on a card no hero can reach
  (three classes under `All`, or a bad hero id) and **warns** on a two-class card that
  doesn't say which mode it means; `carddata.heroes_offered` mirrors the rule for the
  tools, and Card Studio prints the hero list live under the archetype ticks.
- **Never pad a class with `Colorless`** on a card. It means "no class" and every reader
  strips it, so `[Assassin, Colorless]` was always just `[Assassin]` — but beside the new
  `archetypeMatch` it reads like the sharing switch. The 22 cards that carried it were
  stripped (no behaviour change, verified); `cards.py validate` warns if it returns.
  A pack slot filters on the new axis with **`sharing_any`** (`CardFilter.SharingAny`,
  `CardDefinition.Sharing`): every card is exactly ONE of `Universal` / `OneClass` /
  `CrossClass` / `HeroDefining` / `Signed`, decided in eligibility order, so a slot takes
  a LIST of shapes and they **union**. It is the only filter field that widens — every
  other one ANDs, and no amount of narrowing can add the universal cards back in, which
  is why "cross-class or universal or signed" was previously unsayable. A single-class
  card is `OneClass`, NOT `CrossClass`: the modes are identical with one class, so
  "cross-class" has to mean deliberately shared across two or more to be worth filtering
  on.
- **Narrowing to the pool** (`CardPoolRoller.IsInPool`) is NOT the same as filtering by it:
  a player with no hero and no archetypes is *unconfigured* (headless tools, logic tests),
  not a hero with nothing, so `CardPoolRoller.HasPool` gates the narrowing off entirely for
  them. Without that gate, every pool-narrowed feature silently collapses to neutral cards
  in every test.
- **Conjures respect the hero pool.** `ConjureFromSpec` narrows candidates to cards the
  opener could be offered, unless the spec sets `anyHero` (JSON `conjure.anyHero`). The
  check lives in the resolver, not `ConjureSpec.Matches`, because only the resolver knows
  who is conjuring — so Card Studio's preview takes an optional hero and reports the real
  per-hero count alongside the catalog-wide one.
- **An empty draw pile** conjures a **Common from your own pool** (`EmptyDeckDraw`), not
  from the whole catalog. Decks are ten cards, so every draw from mid-match on comes
  through here; unfiltered it was by far the biggest source of off-class cards and read
  exactly like the shop leaking. Random **starter decks** are pool-filtered the same way
  (five of six heroes have an empty `baseDeck` and so get one), falling back to the whole
  catalog only if the hero's pool is empty — an empty deck looks like the match failing to
  start. The draft's own `RollFallbackDraftOffers` already worked this way.
- **Tutor** (`SpellCardDefinition.TutorCount`, JSON `tutorCount`) + **life cost** (`LifeCost`, `lifeCost`, paid like Blood Price — not damage): the caster owes `Player.PendingTutors`, picks from their own deck in a full-screen picker (`BoardView.RedrawTutorPicker`, deck shown sorted by cost/name so draw order isn't leaked) via `ChooseTutorCardCommand`; the deck is shuffled after. Blocks acting like hand choices (`Player.HasPendingChoice`); fizzles if the deck is empty or the hand full. Card: `devil_tutor_01` (Colorless Mythic spell, 2 energy + 2 life).
- **Hand choices** (`ForceDiscard` / `ForceTopDeck` / `ForceBottomDeck` effects, queued
  by `MutationHelper.QueueHandChoices` from any trigger — `OnPlay`, `OnDamageHero`): the
  victim owes `Player.PendingDiscards/PendingTopDecks/PendingBottomDecks`, picks with
  `ChooseHandCardCommand` (any time; order = discard → top → bottom, see
  `Player.NextHandChoice`), and can't `PlayCard`/`EndPhase` until done. Owed choices
  are trimmed to hand size after every command (`MutationHelper.TrimHandChoices`).
  UI (`BoardView.RedrawChoicePrompt`): board dims, a pulsing colour-coded plate above
  the hand (red discard / gold top / blue bottom) says what happens and how many are
  left, hand cards get the matching halo and clicking one chooses it; the opponent's
  hand counter says what they're choosing.
  Abilities: `trash_top` / `trash_bottom` (OnDamageHero), `discard` (OnPlay).
  **Timer**: 15 s (`CommandResolver.HandChoiceTimeLimitSeconds`, `Player.HandChoiceDeadlineUtc`);
  then `ForceEndHandChoicesCommand` (polled by clients, host's clock decides) picks random cards.
  **Post-combat wait**: if a combat leaves choices owed, the rotation parks on the Combat slot
  (`GameState.AwaitingChoicesAfterCombat`) BEFORE the energy block. Order: combat + every
  combat ability → owed choices → `FinishCombatStep` = `StartNewEnergyBlock` (refill, cap
  growth) → next slot, which opens with the draw step. So a top-decked card is drawn straight
  back in that draw step; a bottom-decked one is swapped for a fresh draw. Phase bar shows "WAITING FOR P2 TO CHOOSE (12s)"; hot-seat
  `ActingPlayerId` switches to the chooser.
- **Combat is simultaneous per lane** (`CombatResolver.ResolveLaneFight`): after the
  StartOfCombat abilities, EVERY guy in the lane (front + back, both sides) swings, and only
  then are the dead removed — no seat or row ever hits first. Rounds: round 0 = everyone's
  first swing, round 1 = double tap's second (only if it **survived** round 0), etc. Each
  round all targets are picked from the lane as it stood at the round's start (front-most
  living enemy / whole lane for pierce / hero), then all swings land (a guy dropped to 0
  this round still takes hits and still swings in round 0), then thorns reflect
  (`DealCombatDamage`'s `deferredThorns`), so application order never matters. A back
  guy therefore hits the enemy FRONT even if that front is dying. Lifesteal pays once at
  the end. `CombatSimultaneityTests` checks each scenario from both seats.
- **Dodge** (`DodgeDamage` effect, ability `dodge`): a chance to avoid a combat hit
  outright. **X is in TENS OF PERCENT** (`MutationHelper.DodgePercentPerX = 10`), so
  dodge:3 = 30% and dodge:10 = flat immunity to guys — that unit keeps X inside the 1-10
  band the costing model is tuned for (at a raw percent the cost curve's quadratic ramp
  prices dodge:100 in the thousands). Rolled in `DealCombatDamage` **after** armour and
  only once the hit would actually land, so a 0-attack swing or one `defend` already ate
  never burns a roll. A dodge therefore reflects **no thorns** and carries **no overkill**
  — you weren't hit. Stacks additively, clamped at 100%. Emits `CardDodgedEvent` (a
  "DODGED" float in `BoardAnimator`) instead of `CardDamagedEvent`, so it reads differently
  from a hit armour absorbed, which stays silent as it always has. `DealCombatDamage` takes
  a `GameRng` for this (null = never dodges, so a forgetful call site can't crash combat);
  the host rolls and ships the result in state, so there is nothing for a guest to desync on.
  Card: `ghost` (Thief Legendary 5/1, 3 energy, dodge:5). 14 tests in `DodgeTests`.
- **Combat events**: each swing emits `CardAttackedEvent(AttackerId, LaneIndex,
  TargetCardId, TargetPlayerId, Wave)` right before its damage (target both -1 = pierce;
  Wave = round; 0-attack guys emit nothing). `GoldGainedEvent.SourceCardId` = the guy whose
  goldgen/goldsteal paid it. (`NetProtocol.Version` is now **16** — see Networking.)
- **Overkill chains through the lane** (`CombatResolver.Attack.CarryOverkill`): the excess
  goes into each living guy BEHIND the one just killed, front to back, then whatever is left
  hits the hero. Each guy it reaches takes it as the attacker's combat hit — its own armour,
  dodge and thorns apply and a kill pays bounty — so armour or a dodge can stop the chain. A
  guy already dropped earlier in the round is skipped. Each hop emits `OverkillSpilledEvent`
  (From/ToCardId, ToPlayerId, Amount) right BEFORE the damage it causes; `BoardAnimator`
  flies one orb per hop, in sequence, and lands that next event on arrival.
  `MutationHelper.DealCombatDamage` takes an optional `amount` for this (null = the
  attacker's attack). Pierce still never overkills.
- **A spell's cast event reports the target it RESOLVED to**, not the command's. A spell is
  cast at whatever it was dropped on, so an untargeted one (the tutor) used to arrive with
  the guy under the pointer, and the animation drew a targeting line to it.
- **Spells shuffling into the enemy deck**: spells have no ability list, so it's spell fields
  `enemyDeckCardId` + `enemyDeckCardCount` (`SpellCardDefinition.AddsToEnemyDeck`, shared
  `CommandResolver.ShuffleIntoDeck` with the guys' Clutter). Card: `overfill_01` (Rare, 2: Clutter 1, draw 1).
- **Destroy spells** (spell fields `destroy` 0/1 + `destroyStatLimit`; `SpellCardDefinition.Destroy`
  / `DestroyStatLimit` / `CanDestroy`): health straight to 0 via `MutationHelper.DestroyCard` —
  not damage, so no armour/dodge/damage event, no kill gold; the spell's dead-sweep emits the
  death. A limit N allows only a guy whose CURRENT attack + health is below N; a bigger target
  is refused in `TryResolveSpellTarget` (free, stays in hand) and isn't highlighted while
  dragging. `destroy` is an int in JSON so every tool treats it like the other spell fields.
  Priced in `costing.json` (`destroy` flat 95; `destroyStatLimit` value(N) REPLACES it, capped
  at 95). Cards: `snuff_out_01` (Common, 1, limit 3), `obliterate_01` (Rare, 5).
- **Cost-changing abilities** (both kept in step like bulk, and every move emits
  `CardCostChangedEvent`; `CardInstance.CurrentCost` stays the one number everything reads):
  `spellcheapen` (trigger `OnSpellCastInHand`, effect `ReduceCost`; `ApplySpellCastDiscounts`
  in `CastSpell`, right after the spell leaves hand and BEFORE its effects, so a card the
  spell draws/tutors/conjures isn't discounted by it) takes X off each card in the caster's
  hand per spell, floor 0, remembering what it actually took in `HandDiscount`. The spell
  **aura** is one net number per player (`SpellCostAura`): + the ENEMY board's `spelltax`
  (Passive, `IncreaseEnemySpellCost`, EnemyPlayer) − your OWN board's `spellfocus` (Passive,
  `ReduceFriendlySpellCost`, Owner), every copy counting, so both stack and they cancel.
  `SyncSpellAura` sets each hand spell to max(0, cost-without-aura + net) **from scratch**,
  with `SpellAuraApplied` recording what's actually baked in (can be negative) — never by
  adding deltas, because the 0 floor makes deltas lossy (a 1-cost spell under −2 must come
  back to exactly 1). Both live in the HAND only: `ApplyContinuousEffects` hands back aura and
  discount on any card in the deck, which is how Trash/Entomb reset them without each needing
  code. Cards: `spellbound_colossus_01` (Mage Legendary 10/10, 10 energy), `silence_imp_01`
  (Bruiser Mythic 1/1, 1 energy), `arcane_familiar_01` (Mage Epic 1/2, 2 energy).
- **Enemy-board placement** (`rubble`, effect `PlaceCardOnEnemyBoard`, `cardId`): on play the
  caster owes `Player.PendingEnemyPlacements` (one card id each), clicks an empty ENEMY slot
  (`ChooseEnemySlotCommand`; far-row gold pickers in `BoardView.RedrawEnemyPlacement`). The card
  belongs to the enemy, isn't "played" (no OnPlay/lane/augment buffs), emits `CardPlacedOnBoardEvent`.
  Blocks acting like a tutor (no timer); dropped if the enemy side is full. Card: `rubble_master_01`.
- **Bloodlust** (`OnAttack` `BuffAttack` `Self`): +X attack, permanently, per SWING that put
  damage on a guy or the hero (`CombatResolver.Attack.EndRound`, after the round's thorns —
  so it can't hit harder in the round it grew in, a double tap grows between rounds, a pierce
  or overkill chain still counts once, and a corpse isn't buffed). Card: `bloodthirsty_blade_01`
  (Assassin Epic 2/2, 2 energy). **Shared draw** (`shareddraw`, `OnPlay` `DrawCard`
  `BothPlayers`): the player draws X, then the enemy draws X. Card: `storyteller_01`
  (neutral Common 3/3, 3 energy, X=2). Tests: `BloodlustAndSharedDrawTests`.
- **Spite** (`AttackPerEnemyHandCard`): +X attack per enemy hand card, a continuous effect like
  bulk (`CardInstance.HandSizeBonus`, attack only). Card: `spiteful_brute_01` (placeholder name).
- **Symmetric hand choices** (`AbilityTarget.BothPlayers`, handled in `MutationHelper.QueueHandChoices`
  for ForceDiscard/TopDeck/BottomDeck): each player owes X as if it were aimed at them alone. Ability
  `entomb` (OnPlay, both bottom-deck X). Card: `stone_warden_01` (Tank Epic 2/3, 3 energy). Hot-seat:
  `GameController.ActingPlayerId` hands the screen to whoever owes a hand choice once the active player
  owes nothing (so the victim of Discard/Entomb can actually pick); both clocks start together.
- **Augment triggers**: `DrawStep` = the regular draw in the shared draw step
  (`CommandResolver.DrawStep`). Study Habit (`turndraw`) uses it: +1 card only when you'd
  normally draw (once per stretch, not in the opening stretch). StartOfTurn drives
  goldgen-style augments, on the owner's own turn start.
- **Continuous effects** run after every command (`CommandResolver.ApplyContinuousEffects`):
  `bulk` = +X/+X per enemy deck card (`CardInstance.DeckSizeBonus`, on board and in hand;
  losing bonus uses `RemoveStatModifier`, which never kills). Trasher = trash_bottom + bulk.
- Packs are **ripped open** (swipe; Space/R/button) → cards dealt face down → flip
  (hover tell: Epic small shake, Mythic red shake+glow+rays, Legendary escalating fire).

## Test mode & dev tools

- Local matches start with `GameState.TestMode = true`; online never does. Test mode
  unlocks the **Test Pack** (`test_*_01` cards, tagged `token`+`test`) and **dev tools**.
- **F1** = dev panel (Editor/dev builds only): set gold/energy/health per player, draw,
  add any card to hand (searchable list), jump to Shop/Augment/Event/Combat/P1 turn, skip draft, and **CARD POOL ▸ Who am I?**
  (`"pool"`), which prints each player's hero, its archetypes and every card
  `ClassifyForPlayer` will deal them — the first thing to check when a card looks
  off-class, since an unpicked seat silently defaults to the roster's first hero. Lobby has a
  "Dev start" cycle button. All go through `DevCommand`, which the resolver refuses
  unless TestMode — so cheats can't reach an online game.

## Verifying changes (Unity is usually open and locks the project)

You normally **cannot** run Unity batch mode or the Test Runner. Instead:
1. **Compile check**: build csc response files from `Assembly-CSharp.csproj` /
   `Assembly-CSharp-Editor.csproj` (resolve HintPaths, drop `$(…)` defines,
   `-nostdlib+ -noconfig -langversion:9.0`), **plus every `.cs` under `Assets/Scripts`
   not yet in the csproj** (new files aren't added until Unity refreshes; `Editor/` folder →
   editor assembly), and run the .NET SDK Roslyn `csc.dll`. Output to the scratchpad.
2. **Headless behaviour**: a net10 console app referencing the built `Assembly-CSharp.dll`
   + `UnityEngine*.dll` + `Newtonsoft.Json.dll` can drive `CommandResolver` for real
   (rotations, dev commands, network round-trips via `NetJson`). It can't create
   `ScriptableObject`s, so card catalogs stay unconfigured (vanilla decks); plain-class
   catalogs (augments, abilities, match events) can be configured.
   **Running the NUnit tests outside Unity**: reference the built
   `Assembly-CSharp-Editor.dll` + Unity's `nunit.framework.dll` (HintPath in the editor
   csproj) and invoke each `[Test]` via reflection with `[SetUp]`/`[TearDown]`, **with
   the project root as the working directory**. Tests that build cards from plain
   `CardInstance`s (e.g. `HandChoiceTests`) run fully; the ~177 that call
   `ScriptableObject.CreateInstance` / `JsonUtility` fail with "ECall" — only Unity's
   Test Runner can run those, so read them for assumptions your change breaks
   (e.g. the interlude-order change broke two `AugmentTests` this way).
3. **The real thing, on a copy**: Unity only locks the project it has open. Mirror
   `Assets`/`Packages`/`ProjectSettings` to a scratch folder and run that in batch mode — the
   whole Test Runner (`-runTests -testPlatform EditMode -nographics`, no `-quit`), an Import
   All, even a played match rendered to PNGs (`-force-d3d11`, a camera with a RenderTexture,
   canvases switched to ScreenSpaceCamera; unpause every frame, since a startup error in
   Unity's own search indexer pauses play mode). Copy back only the files you meant to change.
4. **Visuals**: shaders (`Assets/Resources/Shaders/*.shader`) only compile inside Unity —
   prototype the maths in numpy/PIL and look at rendered frames before porting
   (that's how `CardFire.shader` and the pack-rip storyboard were tuned).
5. Always tell the user what was **not** run (Unity Test Runner, in-game visuals).

## UI / FX notes

- `UiSprites` loads `Resources/UI/**` PNGs as textures → runtime sprites (works whatever
  the import type), provides 9-sliced rounded panels and a shared **additive** material.
- `CardPreviewLayer`: **hover** any card = enlarged copy + a panel with its stats, text and
  ability NAMES (so an art that prints no text is still readable). **Click** pins both in
  place: each ability is a button, and only pressing it shows what the ability does,
  picturing any card it creates. Where a left click already means something (choosing a pack
  card, a tutor pick, a forced discard), a **right click** pins instead
  (`Attach(pinOnClick: false)` → `CardHoverTarget.LeftClickTaken`). The pin is by instance
  id and survives redraws, so an opponent's move doesn't close it; it closes on a click elsewhere
  (`PointerPressRelay` — nothing blocks the board, so that click still does its job), the
  start of a drag, a hot-seat handover, or keep/cut in the draft. The draft's centre card is
  already big, so it gets the panel only (`textOnly`).
- `UiSprites.Crop` is how a picture fills a window: cropped around the art's focus point,
  never stretched, cached.
- **Panels meant to be read over other things are fully opaque.** The project blends in
  linear space, where 97% opaque over a white card is a visible grey smudge.
- `PackCardFx` (per pack card): flip, rarity tells, `CardFire` shader ring + embers +
  shockwave for Legendary, deal-out animation. `PackRipFx`: the rip.
- `BoardView`: Arena/PvZ-Heroes-style board — opponent hand as fanned card backs under
  the top bar, deck piles with counts, fanned own hand (`HandFan*` consts, tuned for 9),
  "YOUR TURN" popup (only on your turn START — first slot of a stretch, `GameController.UpdateTurnPopup`),
  glowing End Phase with the **turn box** sitting on it (`TurnTrackerView`, PvZ Heroes-style,
  same 240px width): an icon tile + "YOUR TURN"/"THEIR TURN" + what to do ("Play guys" /
  "Cast spells") + pips for the current stretch (blue = you, coral = them; solid = turn
  start, hollow = spell slot) then an amber diamond = the fight. Two faces (yours/theirs)
  that FLIP when the turn changes hands (also on a hot-seat handover); amber COMBAT and
  gold interlude faces; a small pop when the same player moves to their spell slot; the
  only idle motion is the current pip breathing on YOUR live turn. Mocked from the same
  constants in PIL before shipping (crossed swords were too busy as the tiny fight marker).
  Hero panels show energy as text only (the
  energy dot row was removed as clutter). A pulsing violet "OPPONENT IS SEARCHING
  THEIR DECK..." plate shows while the opponent owes a tutor pick. Top-left **augment chip**
  ("AUGMENTS · YOU n · OPP m"): hovering it drops a fixed-size (`AugmentBox*`) scrollable
  box listing both players' augments; it stays open while hovering chip or box.
- **Announcements are queued** (`BoardView.Announce`): "COMBAT", "YOUR TURN" / "PLAYER N'S
  TURN" and match-event banners play strictly one at a time, in order, with a short gap —
  never overlapping. In animated batches the event banner is raised by the animator in
  sequence (after the fight, before its effects), and the combat summary line is written
  after the fight plays (`Enqueue(events, afterFight)`). The shop/augment screen waits for
  `AnnouncementsBusy` to clear before opening.

### Board animations (`Client/View/BoardAnimator.cs`)
Event batches are **played out**, not snapped to. `GameController.HandleEvents` hands a
batch to `BoardAnimator.Enqueue` when `IsWorthAnimating` (and no shop/augment is
open); otherwise it redraws instantly as before. Per batch:
1. **Old board** (before the redraw), walking the events in order: "COMBAT" popup,
   each **volley** (all swings of one lane + round, `VolleyEnd`) lunging together with
   all its hits landing at once, overkill's excess as orbs hopping front guy → back guy →
   hero, one after another ("OVERKILL", `OverkillSpilledEvent`), hit flash + floating damage/heal/buff
   numbers, hero jolt, deaths fade and tip over, **every spell** (both players)
   flies from the caster's hand to the left of the lanes with a line + ring on its
   target (`SpellCastEvent.DefinitionId`/targets), and **goldgen** (a coin arcs from
   the guy to its hero: `GoldGainedEvent.SourceCardId`).
2. **Redraw** (the real one, `GameController.RedrawNow`).
3. **New board**: put-on-top/bottom cards fly to the deck tagged TOP/BOTTOM, discards
   lift and fade, draws/tutors fly in from the deck (the opponent's as backs, plus a
   "TUTORED A CARD" tag), conjures fly in from mid-board, own plays pop into the slot,
   the opponent's fly in from their hand, cards shuffled into a deck (Clutter) land on
   the pile.
Rules (all knobs are `const`s at the top of the class):
- The state is already final; animation is display only, so it's online-safe by
  construction (the guest animates the same events it receives).
- While busy: board clicks are blocked (`BoardView.SetInputBlocked`), turn actions
  are refused (`GameController.Animating`, in `RejectDuringNewTurnPause`), and any
  `Redraw()` is **deferred** to the end (`RequestRedraw`). The new-turn countdown,
  "YOUR TURN" popup and the interlude countdown wait for it too.
- Views are found by instance id (`BoardView.FindCardView`, filled each redraw);
  cards leaving a hand are lifted onto the fx layer (`StealCardView`) **before** the
  redraw destroys them. Every tween is null-safe against destroyed views.
- Backlog: queued batches play `BacklogSpeedUp`× faster; combats with many swings
  speed up (`RelaxedSwingCount`/`MaxCombatSpeedUp`). A **watchdog** (15 s) cancels and
  redraws, so the board can't stick. `Cancel()` on leaving the match / new match.
- Adding an animation: emit (or enrich) an event in Core — positional fields are
  appended with defaults so old call sites compile — handle it in `PlayOnOldBoard`
  (needs the pre-change views) or `PlayOnNewBoard` (needs the result), add it to
  `IsWorthAnimating`, and bump `NetProtocol.Version`.

## Conventions

- Match the existing style: generous `///` summaries explaining *why*, plain-English
  inline comments, `const` knobs at the top of a class labelled "easily changeable".
- Every state mutation emits an event; client effects key off state/events, not timers.
- New MonoBehaviours go in their own file named after the class.
- Don't commit unless asked; the user commits themselves.
