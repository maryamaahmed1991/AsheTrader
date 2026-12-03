# Rose Atelier — implementation review, 0.12.1.0

The user selected Rose Atelier from five concepts. This pass translates that concept into the real C#/ImGui plugin, with shared styling and workflow-specific usability corrections.

## In-game feedback refinements — 0.12.1.0

- Ledger Items uses one dropdown and Edit. A staged list editor contains filters, naming, creation and confirmed deletion, with a pinned Save & use / Cancel footer. Cancel leaves preferences/history unchanged.
- Daily/Monthly is centered in Ledger's title row. Transfers, Fuel, Stores, Connections and Settings share the same measured, responsive page header. Long selectors move below the title on narrow windows; they never crowd Stop all.
- Summary bubbles, work surfaces and the navigation bar have visible warm charcoal outlines and a small shadow. Inputs and buttons have native outlines and matching heights. Selected navigation pills and provider rows have clearer boundaries; table dividers remain quieter.
- No service, database, accounting or task-dispatch changes. Current screenshot fixtures use sample data, not a live game session.

The Ledger list editor:

![Ledger list editor](images/rose-atelier-ledger-lists.png)

## Audit and changes

| Area | Problem found | Correction |
| --- | --- | --- |
| Shell | Permanent sidebar consumed precious table width; dense navigation competed with the task. | Full-width top navigation, More and compact selector, Ctrl+K retained, larger page title, unchanged route IDs. |
| Shared controls | Labels clipped at large text, small glyphs were enlarged for totals, inputs disappeared against white. | Native wrapped hit targets, actual rasterized heading/title/display fonts, visible tonal fields, named semantic colors. |
| Ledger | Totals lacked hierarchy and changed location between tabs; movement and detail fought for attention. | Persistent three-part summary, accent balance card, green/red movement strip, one rounded data region, focused observation/item details. |
| Inventory | Saved-list controls preceded search, and per-client/source data competed in narrow layouts. | Search-first toolbar, compact saved lists, roomy totals, a selected-character drill-down, secondary source details on demand. |
| Transfers / setup | Side-by-side selectors and long labels became cramped. | Adaptive recipient columns and rounded related-control groups; existing recipients/items/providers/meeting controls retained. |
| Transfers / review | Route and assignment tables delayed the launch decision. | Readiness and Start lead; assignments and route preview follow, with narrow layouts stacking nodes. |
| Transfers / activity | Participant and offer columns crowded smaller windows. | Stacked participant information at narrow sizes; visible run controls and meaningful status. |
| Transfers / schedules/history | Fixed fields and toolbars pushed dialog actions beyond view. | Labeled full-width inputs, adaptive time fields/footer, bounded history lists and wrapped details. |
| Transfers / manual | Unbounded item rows and trailing input labels were difficult to scan. | Bounded item/quantity/action table, search field and above-input labels; send/receive behavior preserved. |
| Stores / Shop | Long action/filter rows and unbounded basket text buried checkout. | Adaptive filters, labeled store/recipient/status, bounded basket table and reachable review controls. |
| Stores / My stock | Fixed row heights overlapped with Large text; short rosters wasted space. | Font-aware virtualized provider rows, measured action widths, available-height stock list and compact publishing header. |
| Stores / people/permissions | Toolbars and item names overflowed; critical permission states needed protection. | Wrapping actions and names, adaptive filters, retained review/save-failure/cancel behavior. |
| Stores / invoices/mannequins | Dense amount columns and setup forms competed with invoice detail. | Narrow quantity/details layouts, labeled setup help, bounded lists and preserved destructive/payment confirmations. |
| Stores / hosting | Trailing numeric labels and long action rows reduced clarity. | Above-field labels and adaptive actions. |
| Fuel | Fixed action widths and repeated route/storage explanations buried buyers. | Run summary and estimate close to Start, adaptive budget/destination controls, related company surface, contextual help. |
| Utilities | Roster identity and state competed at narrow widths. | Adaptive columns, clearer selected summary, reachable queue options, preserved eligibility and start guards. |
| Timeline | Long title/status/account rows clipped. | Responsive data hierarchy and wrapped action rows. |
| Connections | Role/location and invitation controls assumed ample width. | Wrapping choices, above-field labels, concise recovery help; first-run wizard preserved. |
| Characters | Five columns required horizontal scrolling. | Three-column compact form retains character/world/AR metadata, account label and login action. |
| Settings | Appearance controls were visually disconnected and explanation-heavy. | One appearance surface, text-size and accent choices, dark/contrast toggles, contextual guidance. |

## Native previews

These are screenshots of native ImGui production panels with sample data and fixture services, **not screenshots of live FFXIV**. Item textures may be placeholders. The shell and font configuration are reproduced by the harness.

![Ledger](images/rose-atelier-ledger.png)

![Inventory](images/rose-atelier-inventory.png)

![Fuel](images/rose-atelier-fuel.png)

![My stock providers](images/rose-atelier-providers.png)

## Verification

**0.12.1.0 refinement validation:** 1,223 Core tests and six native dispatch checks passed. Eleven native Ledger editor interaction checks cover save, update, cancel, duplicate names, deletion and preserved history. Six shared-control interaction checks include centered header alignment and clickable Stop all at narrow fallback widths. The current Ledger, Fuel and provider images above were refreshed from native fixtures; the Inventory image shows the preceding layout pass. Visual review covered light/dark, high contrast, minimum windows, Large text and 150% scale. Final release build completed with zero warnings or errors.

**0.12.0.0 baseline validation:** 1,223 Core tests and all six native dispatch checks passed; the Release ZIP built successfully. The sandboxed test host could not establish its local connection; the identical compiled tests passed outside the sandbox. NuGet’s online audit metadata was also checked with network access; no package version change was needed. Native fixture review covered normal/minimum windows, Large text, light/dark, 125–150% scale, scrolled views and large lists. Permission tests verify review-before-save, retained selections after a failed save and no save on Cancel. Wizard tests verify Exit/reopen state. Enabled-text token checks cover 56 foreground/background combinations; all meet 4.5:1, lowest 4.54:1.

No game actions were executed. Live Dalamud fonts, actual item icons, controller navigation and every possible data-dependent branch remain a user test. No backend/service/schema behavior is intentionally changed. Pairing, ownership, permissions, completion options, transaction evidence and confirmations remain in place.

For in-game review, open Ledger and Stores first, resize to minimum, switch text size to Large, then compare light/dark. Check Fuel buyers and a Transfer review before running a task. Existing preferences are retained; choose More → Settings → Appearance → Use default appearance to restore the Rose defaults.
