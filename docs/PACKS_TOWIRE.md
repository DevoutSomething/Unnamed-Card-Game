# Packs — not wired yet

The authoring model accepts these, but the game doesn't act on them. Using them is safe; they do
nothing until wired. How packs work: [MAKING_PACKS.md](MAKING_PACKS.md). Numbers are kept because
code comments refer to them.

| # | Thing | What exists | What's missing |
|---|---|---|---|
| 3 | **Player tags** | `requires_tags_all`, `requires_tags_any` | `Player.Tags`, tags derived each shop (behind, win streak, low health, `hero_<id>`), a registry of what each tag does, `grantsTags` on augments. `ShopRoller.IsOfferable` skips the check until then |
| 4 | **Effect granters** | `ShopSlotEffects`, `Player.PackStockBonus`, `Player.ShopRerollBonus` | No spell, ability or augment calls them; only F1 ▸ SHOP SLOTS |
| 7b | **Per-slot discount** | `MakeFree` | A price modifier on `PackStockEntry` and a `PackPricing` hook |
| 8b | **Rerolling a card in an open pack** | `rerollable` on a pack `Slot` | Never read. (Shop slot rerolls work.) |
| 9 | **Keep modes in the UI** | All roll and price correctly | Everything shows as plain ticking |
| 10 | **Non-card slots** | `gold=`, `augment=`, `max_energy=`, `pack=` | The resolver hands nothing out |
| 11 | **Granting packs outside the shop** | `Amount`, `PackFilter` | `GrantPack(selector, mode, destination)`: next shop (`Player.PendingPacks`) or open now (pauses the turn, with a force-resolve timer) |
| 12 | **Transmute reveal** | Rolls correctly | `PackTransmutedEvent` + animation |
| 13 | **Animations** | `idle_anim`, `hover_anim`, `open_anim`, `transmute_anim` | A registry of named effects; only the rip plays |
| 14 | **Pack art** | `art=` | The shop loads art by pack id, and a missing picture shows a flat tile |
| 17 | **Pack Studio edits the shop** | A save preserves `set_shop(...)` | The lineup is edited by hand in `catalog.py` |

**Put off on purpose:** pity systems (use a guaranteed-rarity slot), lane-reroll slots,
instant-speed play, subclasses, and an economy retune now that card offers are gone.
