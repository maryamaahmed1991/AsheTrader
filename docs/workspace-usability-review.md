> Current visual system: [Rose Atelier handoff](rose-atelier-handoff.md) and [0.12.0.0 review](rose-atelier-review.md). The records below describe earlier iterations.

# Workspace usability review — 0.9.9.0

## Goals

Make the next action obvious, keep useful lists in view, preserve operational information, and use the existing neutral theme, restrained accent, icon buttons and contextual help consistently. This builds on the prior My Stock and People & PCs reviews; it does not replace their workflows.

## Review by workspace

| Workspace / subsection | Finding and correction |
| --- | --- |
| Transfers / Jobs / recipients | Keep recipient-first item assignments. More available-height space for the recipient list; item icons and smaller remove actions reduce visual competition. |
| Transfers / Jobs / providers | Hidden, fixed-height selection required excessive scrolling. Always-visible searchable table, All/Selected/Not selected filter, matching-only selection, client/world columns and 50-row pages. Sort roster at most once per second. Hidden selections are retained. |
| Transfers / Jobs / meeting and options | Job name is visible across setup. Next-step actions and final Review & run form a clear progression. Existing meeting rules, relay help and deletion confirmation retained. |
| Transfers / Review & run | Assignment summary is bounded and paginated so large jobs do not create an indefinitely tall launch page. Existing checks, warnings, completion actions and launch behavior retained. |
| Transfers / Activity | Searchable bounded recent-message list. Full Copy diagnostics remains available; filtering affects display only. Run controls, recovery and progress stay visible. |
| Transfers / Schedules | Editing no longer expands the list into a long form. Viewport-bounded dialog, scrolling fields and pinned save/cancel controls. Job selection, date/time/zone, recurrence and catch-up semantics retained. |
| Transfers / History | Replace a stack of expandable headings with a searchable, paged receipt table and one selected detail. All items, recipients, movements, notes and copied receipts remain accessible. |
| Transfers / Manual | Separate Send items and Receive items, with target requirement and disabled-state guidance. Existing list editing and transfer behavior retained. |
| Inventory / search and saved lists | Keep saved queries, sorting, aggregation by character and loading/error states. Source/cache details move into a popup. Narrow layouts use a full-width locations drill-down with Back to results; wide layouts keep the split view. Search, sorting and page survive returning. |
| Stores / Shop | Use remaining space for stock. Distinguish loading from no stock; checkout and stale-data restrictions remain. |
| Stores / My Stock / Items, Providers, Settings | Reviewed the recent default/custom assignments, large world-grouped provider list, draft/published state and publishing controls. Retained that design and its matching-only selections; no new setup guide or duplicate catalogue path introduced. |
| Stores / People & PCs | Reviewed Friends, Supplying clients, Store connections and Hosting from 0.9.8.1. Retained the split access pane, permission editor, named confirmations and focused invitation dialogs. |
| Stores / Activity | Available-height request table with explicit Close details. Filters, incoming/outgoing distinction and invoice shortcuts retained. |
| Stores / Invoices / issued and owed | Bounded lists reserve room for the selected invoice; explicit close-detail actions. Payment status confirmation names the friend and amount. Existing travel, listing, paid/unpaid and copy actions remain. |
| Stores / Invoices / create | Start with a searchable friend selector, then readable delivery rows. Show items and invoiced state without nested accordions. Select uninvoiced is explicitly limited to 100; selection review names the selected friend. |
| Stores / Invoices / payment setup | Registration is a focused viewport-bounded dialog; completion returns to visible registration progress. Existing seller ownership, payment rules, duplicate handling and remove-registration restrictions retained. |
| Fuel / Buyers | Run controls precede the buyer list, options open on demand. Existing world/FC grouping, automatic destinations, route eligibility and affordable-fuel estimate retained. |
| Fuel / Destinations | Add-house form in a dedicated dialog. Search has a no-matches state. Saved/imported houses and caretaker rules retained. |
| Fuel / Activity and History | Dedicated History tab with buyer/company/world search. Run controls on Buyers and Activity only; diagnostic action on Activity. Existing receipts and retry-skipped behavior retained. |
| Utilities | More space for searchable roster; selected-only filter, matching-only bulk actions and readable progress column. Queue options and diagnostics disclosed on demand. Blocked start explains requirements or conflicting tasks. Outer scrolling protects controls in short windows. |
| Connections / PCs & plugins | Pairing, Plugins & roster, Storage and Advanced are separate sections. First-run/reopen wizard stays available. |
| Connections / Storage | Replace every-character accordions with one searchable selector. Saddlebag, bell destination and permitted-retainer controls remain together for the selected character. |
| Connections / Characters | Responsive import/add actions, concise account help and existing searchable/sortable paged roster. |
| Settings | Appearance, Behavior and Local messages separated. Accent, contrast, help illustrations, startup, reload and diagnostic messages retained. |

## Shared implementation

Reusable toolbar wrapping, bounded list heights, above-field labels and viewport-aware dialog sizing live in TraderComponents. Colors, spacing and icons use the existing system. Connection, settings, manual and invoice subviews persist in WorkspacePreferences, with normalization for old/invalid configurations. Lists use pagination or existing virtualization; no game or service calls were added to rendering.

## Verification

- Native ImGui fixture renders cover normal, minimum 880×620 and 125–150% scale layouts, including schedules, transfer history, inventory, store checkout, invoices, registration, fuel and utilities. Some compact store fixtures also exercise 800-pixel widths.
- Large-data fixtures cover 2,500 characters, 1,000 transfer receipts and 600 invoices. Native button interactions verify matching-only select/clear retains hidden provider selections.
- Schedule and mannequin dialogs inspected at minimum size; primary/cancel controls remain reachable. Search empty states, paused/skipped runs, stale Shop data and selection/details layouts reviewed.
- Configuration serialization tests cover the added subsection state and invalid-value normalization. All 1,194 core tests and six native dispatch checks passed. The Release package built with zero warnings/errors.
- These are offscreen native ImGui renders with sample services, not live gameplay screenshots. Fixture item symbols substitute for game textures. The installed native preview library does not render every punctuation glyph identically to current Dalamud. Actual game fonts, controller navigation and end-to-end live actions still need in-game confirmation.
- Backend, pairing, transfer, travel, purchases, stock authorization, invoice totals and listing execution were not changed. Utilities adds a UI start guard for an already-running manual trade or mannequin task.
