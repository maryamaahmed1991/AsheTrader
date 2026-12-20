# Ledger

## Getting started

1. Update both of your paired clients. Allagan Tools and AutoRetainer must be available on each client.
2. Open Ledger. Recording is enabled by default. Initial complete cached character/retainer inventories become opening stock; no character logins or game actions are performed.
3. Choose Daily or Monthly, a date, and all tracked accounts or a single account. Dates use this computer's local timezone. The period includes its starting midnight and excludes the next day/month's midnight.
4. Overview shows gil holdings, observed gil change, treasure value and selectable observations. Items shows current quantity, net change, gains, losses, opening stock and baseline adjustments. NQ/HQ remain separate.
5. In Items, use the dropdown to switch saved lists or show All items. **Edit** opens the list editor: choose an existing list or **New list**, set its name and comma-separated partial item names, then **Save & use**. You can edit several lists before saving; **Cancel** discards all changes. **Delete list** asks for confirmation and takes effect only after saving. Lists are local shortcuts over the complete recorded history; none of these operations resets or limits recording.
6. Inside **Edit → Item values**, set an optional **Gil / unit** for each matching item. Partial search terms resolve to exact items, each with its own price. Save the list to update the fourth **Watched items** summary.

## Watched-item valuation (0.13.0.0)

The **Watched items** summary estimates the selected saved list's net item changes for the selected day/month and account scope:

`estimated gil = sum((observed gains − observed losses) × saved gil per unit)`

Opening stock, coverage adjustments and current holdings are not earnings and are excluded. The estimate uses the same observed item changes and internal-transfer rules as the Items table. Positive values are green; negative values are red. It is separate from actual gil, treasure holdings, store prices and invoices, and is not realized profit.

Prices belong to a specific saved list and exact item ID; NQ and HQ share that item's price. Two lists may price the same item differently. Blank means unpriced, while `0` explicitly values the item at zero. The summary identifies unpriced observed items rather than silently treating them as a complete valuation. Selecting All items or an unsaved custom filter does not apply a saved list's prices. Hover the summary for the full amount, pricing coverage and calculation rules; select an item to see its unit value and estimated net value.

**Save & use** applies all staged list and price edits; **Cancel** discards them. Invalid values keep Save disabled with an explanation in the fixed footer, including when the invalid field is on another page or draft list. **Discard invalid values** reverts those inputs to their last valid draft values. Deleting a list removes its prices only after confirmation and Save. Editing a list's query retains prices for temporarily hidden items so restoring the filter restores its valuation. Changing prices revalues past periods with the current saved prices; prices are not a dated market-price history. Lists and prices remain local configuration and are not sent to friends, stores or the paired client's Ledger.

The valuation uses exact integer arithmetic, including totals beyond 64-bit range. Very large summary amounts use compact scientific notation; the full exact amount remains in the tooltip. Item matching and valuation are cached between relevant changes, and the editor renders at most 20 item rows per page.

Validation for this addition: 15 focused Core tests cover day/month and account scope, internal-transfer netting, baseline exclusion, exact-item matching, HQ pricing, explicit zero versus unpriced, persistence, independent lists and overflow. Twenty native modal checks cover pricing Save/Cancel, validation across draft lists, list switching and deletion. Native sample-data renders were inspected in light/dark, small windows, Large text, 150% UI scale and a 1,905-item price catalogue. Live game font/texture rendering remains an in-game check.

## Accounting rules

- All personal storage returned by the cache is eligible: carried bags, equipped gear, armoury, currencies, normal/premium saddlebags, and retainer bags, gear, currencies and market stock. Shared FC/housing, mail, inspect and transient UI containers are excluded. The plugin does not force unopened storage to refresh.
- A character family requires complete cached main bags and all retainers listed by AutoRetainer. Incomplete families retain their previous balances, or remain untracked if never observed. A character removed from the roster also retains its last known balance. Sources & recording lists these warnings.
- Collection is spread across framework updates, one detached IPC call per step. Two full cache reads must agree before committing a snapshot; changing caches are retried. Normal cadence is one minute plus scan/stabilization time. Read caches now requests an earlier read.
- New characters, storage or changed slot coverage trigger a baseline adjustment for the whole observation, conservatively avoiding false gains/losses when previously invisible stock moves into view. This can hide genuine simultaneous gains; baseline adjustments are displayed separately.
- Within one snapshot, personal-storage movements cancel. Combined account net totals cancel corresponding changes once both caches reflect them. Confirmed Ashe's Trader transfer receipts also remove matching incoming/outgoing quantities from combined gross gains/losses, only where both observations cover the receipt and both characters belong to distinct tracked sources. Deduplication and observed-quantity caps prevent double subtraction.
- Equal opposite changes without receipt evidence are not assumed to be transfers. A transfer detected on different sides of a day/month boundary may show a loss in one period and gain in the next. Single-account views intentionally show items entering/leaving that account.
- Gil is cached item 1 across personal currency containers, including retainers where available. It is not a live FC/company balance. Missing optional currency caches are not fetched by opening game UI.
- Treasures are the eight Salvaged / Extravagant Salvaged ring, bracelet, earring and necklace items, identified from the English game sheet with localized display names. Valuation uses the loaded item's NPC sale price, not market prices. Removed treasures are not assumed sold. Any actual sale proceeds reflected in cached gil are already included in gil changes; treasure holdings are not counted as extra income.
- The latest cached balances are not proof of current in-game stock. Retrieval timestamps are detection times, not underlying game-event times. No retroactive transaction reconstruction, activity-source attribution, market valuation or realized-profit calculation is claimed.

## Privacy, persistence and recovery

Each source writes immutable, sequenced observation files under its Dalamud plugin configuration directory's `ledger/<source-id>/` folder. Changed container snapshots and reconcilable deltas are saved atomically off the framework thread before becoming visible or shareable. Preserve this folder with settings when backing up. Corrupt or conflicting history disables new recording without overwriting the evidence or stopping game workflows.

Own-account pairing (roster protocol 8) exchanges missing sequences in bounded chunks. Serialization/deserialization and disk writes run off-thread; reconnect resumes after the last durable sequence. Friend-delivery connections are explicitly excluded in both send and receive paths, and nothing is published to the hosted catalogue or D1. Recording can be disabled under Sources & recording while retaining history and remote synchronization.

If both clients track any of the same character IDs, the combined view uses only this client's source to prevent double counting and displays a warning. Inspect either source separately with the account selector. Unpairing does not delete archived history; the default view includes this client and the currently configured own-account peer.

## Validation

- 1,223 core tests passed, including first baselines, daily/monthly/DST boundaries, inventory deltas, coverage changes, missing storage, transfers, HQ separation, saved-list persistence, archive reload/corruption/conflicts, and chunk identity/order/size validation.
- Native ImGui fixture renders inspected Overview, Items and Treasures at 1180×820/860; Items at 880×640 and 1320×960 with 150% UI scale; large dataset fixture has more than 1,900 item types and paginated rows. Fixtures use sample data and placeholder item icons, not live game screenshots.
- Live two-client cache timing and transport still require in-game validation. After updating both clients, establish baselines, wait through an ordinary transfer, and compare combined totals after both scans settle. Check a known gil change and a vendor sale of treasure. Switch saved lists and reload to verify preferences/history persist.
- No Worker deployment or database migration is needed.

## Appearance (0.11.1)

The default workspace uses a light neutral palette with a Rose accent. Settings → Appearance includes a saved Dark mode toggle and Use default appearance (light / Rose / normal contrast). Existing accent selections are preserved when upgrading; the reset action restores the mockup palette. Both themes apply to every workspace.

The Ledger has larger rounded balance summaries and pill-shaped period/view selectors. Opening, gained, lost/spent and current gil have their own tiles; coverage adjustments remain separate from earnings. Positive changes use green and a plus sign, negative changes use red and a minus sign, and zero/baselines remain neutral. This also applies to the item/treasure tables and observation details. Summary tiles wrap to two or one column on narrower windows and follow Dalamud UI scaling.

Validation: production ImGui components rendered with sample data in light/dark modes, narrow/wide windows, 150% scale and a 1,906-item fixture. Native fixtures exercise appearance controls and theme changes; live game rendering remains a user validation step. Recording, synchronization and accounting calculations are unchanged.
