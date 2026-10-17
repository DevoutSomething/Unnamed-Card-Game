# Packs v2 — the wiring backlog

Everything the authoring model accepts that the **game does not act on yet**. Authoring any
of it today is safe; it simply does nothing until the line below is done.

Kept separate from `PACKS_DESIGN.md` (the decisions) and `MAKING_PACKS.md` (the manual)
so there is one list to burn down, and so nothing quietly stays inert because it was only
ever mentioned in a chat message.

| # | Thing | Where it lives now | What wiring it means | Phase |
|---|---|---|---|---|
| 3 | **Player tags** | `requires_tags_all`, `requires_tags_any`; `PackDefinition.RequiresTags*` | `Player.Tags`, derived tags each shop, the tag-effect registry, `grantsTags` on augments. `ShopRoller.IsOfferable` has the hook and deliberately skips the check until then | 4 |
| 4 | **Effect granters** | `Player.PackStockBonus`, `Player.ShopRerollBonus` and `PackStockEntry.RerollsLeft` all work; `ShopSlotEffects` does the acting | Nothing in the game raises any of them. A spell/ability/augment/tag has to call `ShopSlotEffects.*` or set the bonuses. F1 ▸ SHOP SLOTS does it by hand today | 4 |
| 7b | **Per-slot discount** | — | `MakeFree` exists; "packs cost 20% less" has nowhere to live. Needs a price modifier on `PackStockEntry` and a `PackPricing` hook | 4 |
| 8b | **Rerolling a card inside an open pack** | `slot.rerollable` on a PACK slot | Recorded and unread. Different thing from a SHOP slot reroll, which is done | 6 |
| 9 | **Keep modes in the UI** | all five roll correctly | `AUTO` / `PICK_1_OF(k)` / `AT_MOST(k)` / `EXACTLY(k)` still display as plain ticking | 6 |
| 10 | **Non-card slots** | `gold=`, `augment=`, `max_energy=`, `pack=` | The roller marks them; the resolver hands out nothing | 6 |
| 11 | **Grants** | `Amount` + `PackFilter` ready | `GrantPack(selector, mode, destination)`, `Player.PendingPacks`, `OPEN_NOW` turn pause + force-resolve timer | 7 |
| 12 | **Transmute reveal** | rolls correctly, emits nothing | `PackTransmutedEvent` + the morph animation | 8 |
| 13 | **Animations** | `idle_anim`, `hover_anim`, `open_anim`, `transmute_anim` | Named-effect registry; only the existing rip plays. (The shop tile's hover lift / shadow / glow IS built — that is not these.) | 8 |
| 14 | **Pack art fallback** | `art=` | A missing `pack_<art>.png` should fall back to a generated default, not a flat teal tile | 8 |
| 15 | **Fingerprint hashes packs** | — | `NetProtocol.Fingerprint` must cover the pack catalog AND the shop lineup, or two builds with different packs look compatible | 10 |
| 17 | **Pack Studio edits the shop** | `set_shop(...)` round-trips through `writer.py` | The GUI preserves the lineup across a save but can't edit it; the lineup is hand-edited in `catalog.py` | GUI |

## Done, don't re-litigate

- **Packs are model-priced.** `price = SUM(slotEV x realization(keep) x mult) x markup`,
  rounded to 25, where slotEV is the average `goldCost` of the cards a slot can actually
  roll. A slot with `hero_pool` prices **per hero**, so the same pack costs different
  heroes different amounts — intended. Only the free and test packs pin a price.
- **F1 dev panel simulates a pack 1000x** (`PackSimulator`): rarity spread, price vs
  worth, and every dead filter.
- **The shop sells packs only.** Card offers, `BuyCardCommand`, `CardBoughtEvent`,
  `CardZone.Shop` and `Player.ShopOffers` are gone. Deck thinning stays.
- **The lineup is authored and rolled**, not a constant: `set_shop(...)` →
  `PackCatalogGenerated.ShopSlots` → `ShopRoller.Roll` on shop entry. A slot naming a pack
  takes it or nothing; a pool slot rolls weighted by `shop_weight`, with unreachable tier
  weights dropped and reported. A slot that matches nothing is left out, never substituted.
- Shop lineup is **state** (`Player.PackStock`), and the view renders it. The view no longer
  decides which packs exist, so the two lists can't drift.
- Stock is **per slot**, with `PackStockBonus` on top. `stock=1` is now the rule for every
  pack; only the Test Pack is unlimited, and deliberately so.
- **Buying names the slot.** `BuyPackCommand.SlotIndex`; a stale click is refused, not
  redirected. `-1` = any slot with stock, for dev commands and tests.
- **Shop rerolls are per SLOT** (`PackStockEntry.RerollsLeft`, seeded from
  `ShopSlot.Rerolls` + `Player.ShopRerollBonus`), not one pool per player — that is what
  lets an effect target all slots, N random slots, or only the slots holding a certain
  kind of pack. Refused without spending a charge or any randomness when the slot has
  none left or no alternative pack; a successful reroll does not refill its own charge.
- **`ShopSlotEffects`** is the one place a lineup changes: AddStock / AddRerolls /
  MakeFree / Reroll / BumpTier, each driven by an `Amount` plus an optional `PackFilter`
  on the pack in the slot. Locked slots are skipped by all of them.
- Unreachable rarity weights renormalize and are reported **once per pack**, not per slot.
- Affordability is checked **before** rolling, so a rejected buy doesn't consume RNG.
- `NetProtocol.Version` is **15**.
