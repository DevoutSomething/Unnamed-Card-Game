# Packs v2 — the wiring backlog

Everything the authoring model accepts that the **game does not act on yet**. Authoring any
of it today is safe; it simply does nothing until the line below is done.

Kept separate from `PACKS_DESIGN.md` (the decisions) and `MAKING_PACKS.md` (how to author)
so there is one list to burn down, and so nothing quietly stays inert because it was only
ever mentioned in a chat message.

| # | Thing | Where it lives now | What wiring it means | Phase |
|---|---|---|---|---|
| 3 | **Player tags** | `requires_tags_all`, `requires_tags_any`; `PackDefinition.RequiresTags*` | `Player.Tags`, derived tags each shop, the tag-effect registry, `grantsTags` on augments. Gate pack availability on them | 4 |
| 4 | **`PackStockBonus` granters** | `Player.PackStockBonus` (works) | Nothing raises it yet. Needs the effect plumbing from #3 | 4 |
| 5 | **Shop lineup from `ShopSlot`** | `set_shop(...)`, `ShopSlot`, `PackFilter` (modelled, unread) | `StockShopPacks` rolls the lineup from the authored shop slots instead of listing every pack. Unlocks pack pools per slot and the same pack in two slots | 5 |
| 6 | **Remove card offers** | — | Shop sells packs only; 6 slots, slot 1 free | 5 |
| 7 | **Slot effects** | `Amount` (works, uncalled) | "add stock to 2 random slots", "bump every slot a tier", "reroll one slot". Needs #5 to have slots to act on | 5 |
| 8 | **Shop + slot rerolls** | `slot.rerollable`, `ShopSlot.Rerollable` | Nothing grants a reroll | 5 |
| 9 | **Keep modes in the UI** | all five roll correctly | `AUTO` / `PICK_1_OF(k)` / `AT_MOST(k)` / `EXACTLY(k)` still display as plain ticking | 6 |
| 10 | **Non-card slots** | `gold=`, `augment=`, `max_energy=`, `pack=` | The roller marks them; the resolver hands out nothing | 6 |
| 11 | **Grants** | `Amount` + `PackFilter` ready | `GrantPack(selector, mode, destination)`, `Player.PendingPacks`, `OPEN_NOW` turn pause + force-resolve timer | 7 |
| 12 | **Transmute reveal** | rolls correctly, emits nothing | `PackTransmutedEvent` + the morph animation | 8 |
| 13 | **Animations** | `idle_anim`, `hover_anim`, `open_anim`, `transmute_anim` | Named-effect registry; only the existing rip plays | 8 |
| 14 | **Pack art fallback** | `art=` | A missing `pack_<art>.png` should fall back to a generated default, not a blank tile | 8 |
| 15 | **Fingerprint hashes packs** | — | `NetProtocol.Fingerprint` must cover the pack catalog, or two builds with different packs look compatible | 10 |
| 16 | **`stock=1` becomes universal** | `rare`/`legendary`/`test` carry `stock=None` | Delete those three overrides when #5 lands — they exist only to preserve pre-v2 behaviour | 5 |

## Done, don't re-litigate

- **Packs are model-priced.** `price = SUM(slotEV x realization(keep) x mult) x markup`,
  rounded to 25, where slotEV is the average `goldCost` of the cards a slot can actually
  roll. A slot with `hero_pool` prices **per hero**, so the same pack costs different
  heroes different amounts — intended. Only the free and test packs pin a price.
- **F1 dev panel simulates a pack 1000x** (`PackSimulator`): rarity spread, price vs
  worth, and every dead filter.

- Shop lineup is **state** (`Player.PackStock`), and the view renders it. The view no longer
  decides which packs exist, so the two lists can't drift.
- Stock is **per slot**, with `PackStockBonus` on top.
- Unreachable rarity weights renormalize and are reported **once per pack**, not per slot.
- Affordability is checked **before** rolling, so a rejected buy doesn't consume RNG.
- `NetProtocol.Version` is **13**.
