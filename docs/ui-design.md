> Current visual system: [Rose Atelier handoff](rose-atelier-handoff.md) and [0.12.0.0 review](rose-atelier-review.md). The records below describe earlier iterations.

# Visual interaction refresh — 0.9.2.0

The audit found that repeated subtitles, text-only actions, radio lists and sentence-based totals made the product require too much reading. The information architecture and operational safeguards remain in place; this pass changes the visual interaction layer across all major areas.

References revisited on 1 December 2026:

- [Linear's redesign](https://linear.app/now/how-we-redesigned-the-linear-ui): clear application chrome, consistent alignment and less competing explanatory content.
- [NN/g: Icon Usability](https://www.nngroup.com/articles/icon-usability/): icons improve recognition when familiar; retain short visible labels for actions rather than making users guess.
- [NN/g: Progressive Disclosure](https://www.nngroup.com/articles/progressive-disclosure/): make the primary task visible and reveal instructions and advanced details on request.

## Applied system

`TraderVisuals` supplies a single scalable line-icon family, native-behavior action buttons, choice controls, numbered setup steps, metric summaries, participant activity, help popups, accent swatches and a loading indicator. `TraderStyle` owns the neutral/slate surface hierarchy and semantic tokens. `TraderComponents` owns tabs, search, toggles and empty states. No extra icon font or texture pack is required. Existing game item icons remain cached through `ItemIcons`.

| Area | Visual changes |
| --- | --- |
| Shell | Compact branded sidebar, consistent icons, accent selection rail, icon page heading and connection indicator; contextual header help retained. |
| Transfers | Numbered recipient/provider/meeting setup, icon actions throughout jobs/schedules/history/manual trading, visual sender/receiver summaries and item icons in activity. |
| Inventory | Search affordance, compact saved-list actions, loading indicator, full-label toggle hit target, visual selected-item count and a purposeful empty state. |
| Stores | Icon tabs/actions, request/catalogue choices, provider/item/publish steps, friend/client invitations and permission mode selectors. Existing permission confirmations and draft/published distinction remain. |
| Invoices | Separate delivery, unpaid-invoice and gil metrics; shared action styling for billing and mannequin setup. |
| Fuel | Buyer/purchased/stored summaries, distinct automatic/house/caretaker controls and budget modes, route help on demand, visible invalid destination warnings. |
| Utilities | Selected-character metric, recognizable queue controls and retained eligibility/error information. |
| Connections | Same/separate-PC choices, coordinator/worker choices, client summaries and setup instructions in help. |
| Settings | Named accent swatches with selected checkmark; whole toggle labels are clickable. |

Instructional copy moves to explicitly labeled help controls. Errors, incomplete counts, access restrictions, confirmation consequences and recovery state remain visible. Choice states use shape/border/text as well as color. Native ImGui buttons still perform hit testing, keyboard navigation and disabled handling; custom drawing is only presentation. Large data sources retain existing pagination, caches and bounded icon loading. Loading motion is confined to actual pending inventory/store reads.

## Verification and limits

- 1,170 core regression tests and six native dispatch checks passed; release build has no warnings/errors.
- Native ImGui interaction checks passed for icon-action activation, disabled actions, clicking a toggle's label, and numbered step selection.
- Rendered component/shell fixtures for eight areas at 1180×820, 880×620 and 150% scale. These use sample bodies/data and are not screenshots of live gameplay.
- Also rendered the production local-client and store people/permission/hosting panels with fixture services at normal, narrow and 150% sizes. Checked clipping, selected states, disabled actions and readable help affordances.
- Small layouts stack metrics/steps and use the existing compact tab selector. Long data panels remain scrollable. This is not an exhaustive in-game font/texture or workflow test; user verification in Dalamud remains necessary.
- No changes to transfer, stock, invoice, scheduling, purchase or network services. Existing configurations and pending jobs remain compatible.

---
# Workspace UI design — 0.8.0.0

## Audit and hierarchy

The previous eleven-entry sidebar mixed daily operations with setup. Transfer jobs, review, progress, schedules and receipts occupied separate top-level destinations. Advanced combined character management, manual trading and preferences. Several pages repeated large headings, cards and explanatory paragraphs before exposing their main controls. Growing stock and history lists performed filtering/grouping or receipt parsing every frame.

| Workflow | New location | Preserved capabilities and adjustments |
| --- | --- | --- |
| Automated transfers | Transfers / Jobs | Recipients and their items, item-specific providers, recipient/item priorities, quantities and HQ, meeting point, storage routes, retainer selection, automatic relay information. Three setup steps; Review & run stays available above them. |
| Launch and monitor | Transfers / Review & run, Activity | Assignment summary, readiness blockers, cached-only checks, queued starts, completion handoff, progress, diagnostics and reconciliation. Emergency Stop all stays in the header. |
| Recurring work | Transfers / Schedules | One-off/daily/weekly timings, zones, catch-up behavior, pause/resume, edit/delete. Editor opens on demand; saved schedules are searchable, ordered by next run and paged. |
| Receipts | Transfers / History | Job, character and item search, issue-only filter, detailed item/recipient/storage totals, movements, notes and copied receipts. Cached filtering and 25-entry pages. |
| Manual transfers | Transfers / Manual | Target partner, receive mode, saved item lists, quantities/HQ and sending. Existing conflict locks retained. |
| Inventory lookup | Inventory | Comma-separated searches, saved searches, last-query restoration, source completeness, quantity sorting, copy, per-PC counts and item locations. Cached location grouping, 50-location pages and lazy item icons. |
| Private stores | Stores / Shop, My stock, People & PCs, Activity | Catalogue browsing, provider/item setup, publish, invitations, access grants, cart, request, reservation, delivery and receipts. Trimmed repeated headings; sorted/filtered/paged stock and cached receipt parsing. |
| Fuel | Fuel / Buyers, Destinations, Activity | World/FC grouping, buyer priority, automatic/caretaker/house destinations, access checks, budgets, storage, routes, overrides, queue/history and retry. Compact run controls, Run options popup, searchable destinations, cached previews. |
| Character tasks | Utilities | Questionable saddlebag quest selection and queue, requirements, skips, completion handoff and diagnostics. Searchable character/world table, 50-row pages, Select All/None. |
| PC setup | Connections / PCs & plugins | Trusted PCs, automatic reconnect/recovery, private inventory sync, invitations, manual LAN configuration, role/control permissions and plugin checks. Destructive forgetting is confirmed. |
| Character setup | Connections / Characters | AR import/refresh, add current character, account labels, service-account metadata and login. Search, sort and 50-row pages. |
| Local preferences | Settings | Accent, contrast, optional help illustrations, open-on-load, reload shared settings and recent local messages. |

## Reference interpretation

- [Linear's redesign](https://linear.app/now/how-we-redesigned-the-linear-ui): neutral application chrome, clear sidebar/header/content hierarchy and compact density. Removed repeated ornamental cards rather than increasing decoration.
- [Raycast](https://www.raycast.com/): a focused, searchable navigation palette. Ctrl+K is scoped to this plugin window; it navigates and never starts a game operation.
- [shadcn/ui](https://ui.shadcn.com/): consistent composed controls, muted surfaces, subtle borders and progressive disclosure; [data tables](https://ui.shadcn.com/docs/components/data-table) informed explicit filtering, ordering and pagination.
- [Material 3](https://m3.material.io/): semantic state colors and predictable control hierarchy.
- [Apple HIG](https://developer.apple.com/design/human-interface-guidelines/): familiar desktop navigation, visible feedback and contextual disclosure.
- [RebornMaterial](https://github.com/LTS-FFXIV/RebornMaterial): inspected native ImGui styling/scoping and navigation approaches. No source was copied and no dependency was introduced.

## Reusable system

`TraderStyle` owns neutral backgrounds, text, borders, accent presets, semantic success/warning/error/information colors, corner radii and logical dimensions. Spacing uses 4/8/12/16/24 increments. Plugin-scoped managed fonts provide 18/20/23 px body text (Standard/Comfortable/Large), with Comfortable as the default and headings at 120%. Dalamud builds the fonts with its configured default family, language glyphs and UI scale. Rows, controls, dialogs and responsive breakpoints scale with the text preference; each existing window size is preserved. Font handles are created once and disposed on unload, and scoped pushes restore the host font after rendering. All dimensions are converted through `Px` once.

`TraderComponents` supplies adaptive tabs, primary/secondary/destructive actions, search fields, toggles, tooltips, empty states, confirmation dialogs, common data-table flags and pagination. Tabs become a full-width picker when their labels do not fit. `UiTone` supplies status/progress treatments. Colors supplement explicit labels.

`WorkspaceShell` owns persistent major navigation and the searchable palette. `WorkspacePreferences` stores page/subpage selection, accent and contrast locally, with range validation for old or malformed settings. Panel fields retain searches, selected rows and editing state while navigating. Separate child IDs preserve scroll positions for distinct pages. Item Search also persists its query and shortcuts. Not every transient filter or scroll position is serialized across a complete plugin reload.

`BeginCard` is retained as a compatibility helper: ordinary sections now use scoped groups with light separators, while explicit-height detail panels remain bounded scrolling children. Theme styling uses a value-type scope. Push/pop counts and child/ID boundaries are balanced; common controls scope their own temporary styling. Game icons are lazily acquired through Dalamud's texture provider with a bounded cache; shared wrappers are never disposed by the UI.

## Rendering and behavior checks

- Release compilation against installed Dalamud API 15, with zero warnings/errors.
- Regression coverage includes persisted workspace restoration, malformed preferences and navigation terms, alongside the existing planning, transport, storage, scheduling and delivery suite.
- Native ImGui previews rendered production Store, Fuel, Item Search, Utilities, trusted-PC, schedule and history panels against fixture services; shared shell/components rendered separately. Sizes include 880×620, 1080×760/900, 1440×900/1000, 1100×775 at 125%, and 1320×930 at 150%.
- Reviewed setup, connected/offline, idle/running/paused, stock review and history layouts. Large-data fixtures include 10,003 search results, 2,500 utility characters and 1,000 receipts. Draws remain bounded by pages; filtering/grouping is reused until input or snapshots change where expensive.
- Clicked Go to and typed a search in the native harness; checked confirmation popup opening without dispatching the destructive action. Native rendering exposed an unmatched Fuel ID scope and an overflowing schedule field; both were corrected.
- Preview harness uses the installed native ImGui renderer, sample services, Segoe UI and a narrow input ABI adapter. Game textures are placeholders in fixtures. Previews are not screenshots of the live game and do not validate game operations, final game-font rendering, or every interaction.

## In-game acceptance pass

1. Resize from the minimum supported size to a large window at your normal Dalamud scale; repeat at a larger scale. Check the tab picker, sidebar scroll and access to bottom-of-page controls.
2. Open every main area, change subpages and filters, select a job/FC/item, then navigate away and back. Reload once to verify saved page, accent and contrast.
3. Use Go to and Ctrl+K with the window focused, then test Escape. Open contextual help and close it without changing the task.
4. Walk through existing job setup, Fuel buyer/destination selection and Store provider/item/publishing settings. Verify selections are intact. Starting work uses the same execution services as before.
5. Open an end/cancel/forget dialog and choose Cancel. Verify the queued work or pairing remains unchanged. Stop all must remain immediate.
6. Inspect long results and receipts, advance a page, and use the relevant sort/search controls. Check game item icons when textures have loaded.

No networking protocol, automation state machine, cloud catalogue API or saved job schema was changed for this redesign.

## Readability pass (0.11.2.0)

Settings → Appearance → Text size changes all workspaces, tables, menus and help popups. Existing configurations receive Comfortable automatically. Key figures and section headings use a separate rasterized heading font. Summary figures never shrink below body size to fit; narrow layouts wrap or stack instead. Sidebar footer space follows line metrics. The initial window size is 1240×860; existing saved window dimensions are retained.

Validation: 1,223 core tests and six native dispatch checks passed; release build has zero warnings/errors. Native ImGui previews cover light/dark Ledger, narrow and wide layouts, 150% UI scale, the Large text setting, and 1,906 items. Shared component sample screens cover Transfers, Inventory, Stores/invoices, Fuel, Utilities, Connections and Settings. These are sample-data renders, not in-game screenshots; game-font appearance and live interaction still need a user check.
