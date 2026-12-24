# What's New

Oldest first. For how things work today, see `CLAUDE.md`.

## `8d636b7` — card pipeline skeleton

- Cards are authored as JSON in `Assets/GameData/`, not clicked together in Unity.
- `tools/cards.py` creates, edits and validates them; `Cards ▸ Pipeline ▸ Import All` bakes them.

## `a73f394` — "mvp": the game is playable

- Local hot-seat: open `Assets/Scenes/Game.unity` and press Play.
- 22 cards across 5 archetypes, with placeholder art and borders.
- 18 data-driven ability keywords in `abilities.json`.
- Lane combat with overkill, kill rewards and bounty. First NUnit test suites.

## `15a19dc` — combat bookkeeping fixes

- Thorns can no longer steal kill credit.
- Mutual kills pay both sides.
- One armour system (`defend`) and one lane-placement path.

## Prefab builder restored

- `Cards ▸ Setup ▸ Build Default Card Prefab` rebuilds the card's look from code.

## Unreleased — basic online play

- Host or join from the main menu; the host runs the game for both players.
- JSON over TCP. The host sends the full game state, so it isn't safe against a cheating client.

## Unreleased — pack system v2 (slots, filters, per-slot stock)

- Packs are written in `tools/packs/catalog.py` and compiled to C#. No Import All.
- A pack is a list of slots, each with a card filter, rarity weights and a keep mode.
- Missing content is reported instead of quietly replaced with a lower rarity.
- Pack prices are computed from the cards inside, per hero.
- New GUI: Pack Studio (`python tools/pack_editor.py`).
- Not wired yet: `docs/PACKS_TOWIRE.md`.

## Unreleased — shop v2 (packs only, authored lineup, slot effects)

- The shop sells packs only; single-card offers are gone. Deck thinning stays.
- The lineup is authored with `set_shop(...)` and rolled per player on each visit.
- Stock and rerolls belong to the shop slot, not the pack.
- Effects can add stock or rerolls, make a slot free, reroll it or raise its tier. Nothing in
  the game grants these yet; try them with F1 ▸ SHOP SLOTS.
- New shop screen: one shelf of packs with a details card on hover. `NetProtocol.Version` 15.

## Unreleased — who can be offered a card

- New `archetypeMatch` on cards: `"All"` (default) needs every listed class, `"Any"` needs one.
- Empty-deck draws, random starter decks and conjures now stick to your hero's cards. They
  were the source of off-class cards.
- `heroes: [...]` shares a card between named heroes and overrides its classes.
- `Colorless` padding removed from 22 cards (no change in who gets them).
- Pack slots can filter by how a card is shared (`sharing_any`).
- Pack Studio shows how many cards each slot can roll, in red when there are none.
- Both studios have searchable dropdowns.
- The menu and draft say which hero each player has. F1 ▸ Who am I? lists a player's card pool.

## Unreleased — online play over Unity Relay, and hardening

- Friends on other networks join with a short code: no port forwarding, encrypted. Needs the
  project linked to Unity Cloud with Relay and Authentication on.
- LAN games still appear in the list, and typing an address still works.
- Double-clicking End Phase as the guest no longer skips the spell phase.
- Reconnecting works straight away. Clicks show immediately, and ping sits next to MENU.
- A stuck connection can't freeze the host, a modified guest can't restart the match or use dev
  tools, and builds with different packs can't join each other.
- `NetProtocol.Version` 18: both players need this build.

## Unreleased — five new packs, and a smaller shop

- The shop shows the Free Pack and four other packs, random and all different, and never one
  with no cards for your hero.
- **Cheap Pack**: 50 gold, better odds than the Free Pack.
- **All-Rare Pack**: 4 Rares. **Spell Pack**: 4 spells.
- **Big Cards Pack**: 3 cards costing 5+ energy; repeats allowed.
- **Tribal Pack**: 3 cards of one random tribe. Only Oceanlord (Aquatic) sees it today.
- F1 ▸ ADD PACK TO SHOP adds any pack for free, the Test Pack included, or opens it 1000 times
  and reports the odds.
- New pack field `one_tribe=`. No Import All needed, but both players need the same build.

## Unreleased — twelve Assassin cards

- Guys: **Dart Thrower**, **Crimson Informant**, **Bloodbound Killer**, **Skittish Cutthroat**,
  **Reckless Duelist**, **Shadow Broker**, **Looming Death**, **Guildmaster**, **Vengeful Revenant**.
- Spells: **Ritual Dagger**, **Crimson Bargain**, **Night of Knives** (which makes the
  **Hired Blade** token).
- **Slumbering Giant** now gets its +5 attack when it *takes* damage, not when it deals it.
- Ritual Dagger asks which of your guys to sacrifice after you pick its target. Esc, right click
  or CANCEL backs out for free.
- Needs **Import All**. `NetProtocol.Version` 19: both players need this build.

## Unreleased — card art: skins, full arts, readable cards

- Cards show their abilities as keywords ("Defend 1", "Pierce"), then any other text, then flavor
  text in italics. They write themselves from the ability data, so they can't be out of date.
- Hovering a card shows its stats, text and ability names beside it. Click it to keep that open,
  then click an ability to see what it does. Right-click where a click already picks the card.
- **Skins** (`skins.json`): an art can change a card's name and flavor text, belong to one hero,
  use another layout, and leave out text painted into the picture. The real name always shows
  too, and rules never change. First one: a Berserker's Zap is called **Rend**.
- Two full-art layouts: `fullart` (tall picture) and `fullcard` (the picture is the whole card).
- Art is cropped around a focus point, never stretched.
- Frame colour always means rarity (Legendary is gold); the five class frames are gone. The Rare
  Pack is blue.
- Card Studio edits skins, previews the crop and asks before replacing real art. `cards.py art`
  lists what still needs drawing.
- The Priest is the Blood Mage again. The Rend card is gone (a copy of Zap); the Berserker starts
  with Zap, which every hero can now get.
- Needs **Import All** on both machines. `NetProtocol.Version` is unchanged.

## Unreleased — new menus, Collection and Heroes screens

- **Main menu**: the title in the middle and three big buttons: Play, Collection, Heroes.
- **Collection**: every card, with search and filters. Click a card to choose its art, for all heroes
  or just one. A hero's own version of a card is on by default and can be switched off.
- **Heroes**: each hero's summary, tags, starter deck and skins, and who you play as by default.
- **Lobbies**: heroes are picked from a dropdown. Local Match now has its own lobby; online, you are
  always on the left. Both players see each other's arts and hero skins.
- **Energy** is a large orb beside your hand.
- `heroes.json` has `summary`, `tags` and `skins`; hero pictures go in `Assets/Resources/UI/heroes/`.
- Needs **Import All**, and both players need this build: `NetProtocol.Version` is now 20.

## Unreleased — after-combat effects, real armour, fewer keywords

- Gold, growth, healing, Dark Pact, bleed and Dividends all happen right after each combat, for
  both players at once. Growth used to come before the fight, the rest at the start of a turn.
- **Defend** reduces all damage to that guy: spells, Volcanic Vent, thorns and Guy Damage too.
- **Lifesteal** heals your hero, not the guy.
- Removing a card in the shop costs 25, then 30, 35... It was 5, 10, 15. It resets each visit.
- Only basic abilities are keywords on a card: Defend, Thorns, Dodge, Overkill, Pierce, Precision,
  Double Tap, Lifesteal and Instakill. Every other ability is written out as a sentence.
- **Night of Knives** is now called **Blades from the Dark** (its id is still `night_of_knives_01`).
- Fixed Blades from the Dark doing nothing, and **Ritual Dagger** not asking for a sacrifice. Their
  imported assets had lost the setting in a merge; Import All puts it back.
- Needs **Import All**. `NetProtocol.Version` 21: both players need this build.

## Unreleased — 4 lanes, Shadow Step, Legbreaker, Bountiful, Lucky

- The board has 4 lanes instead of 5.
- New cards: **Shadow Step** (Assassin spell, 2 energy: move one of your guys to an empty slot and
  draw) and **Legbreaker** (Common Bruiser, 4 energy, 5/3, Blood Price 3).
- The Thief has a new starter deck.
- New event, **Bountiful**: both players open a free Legendary Pack on the spot. The match waits until
  both are done, or 60 seconds.
- New augment, **Lucky** (Epic): better cards are twice as likely in every pack you open. The lowest
  rarities pay for it. The shop shows your real odds, and prices don't change.
- Needs **Import All**. `NetProtocol.Version` 22: both players need this build.
