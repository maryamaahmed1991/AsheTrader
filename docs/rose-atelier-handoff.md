# Rose Atelier — UI implementation handoff

Use this document when another chat extends Ashe’s Trader or applies the same design approach to a second Dalamud plugin. Rose Atelier is the user-approved direction, implemented in **0.12.0.0** and refined in **0.12.1.0**. It supersedes the older slate/sidebar visual direction in `ui-design.md`; existing product behavior is preserved.

## Start here

Read `MainWindow.cs`, `WorkspaceShell.cs`, and the `TraderStyle`, `TraderComponents`, `TraderVisuals`, `TraderSummary`, and `TraderFonts` files under `src/AsheTrader/Windows`. Read the panel you will change and its backing service before moving controls. Preserve selection IDs, disabled conditions, confirmations, queued actions and persisted preferences. Do not turn a visual redesign into a service rewrite.

The local checkout is `C:/Users/Bahaa/Documents/Codex/2026-11-08/oka/outputs/AsheTrader`. Repository: https://github.com/maryamaahmed1991/AsheTrader. Stack: C#, .NET 10, Dalamud API 15 and native ImGui. The installed SDK is under `%APPDATA%/XIVLauncher/addon/Hooks/dev`. The renderer used in this environment reports ImGui 1.88; verify APIs against the actual installed bindings. Modern online examples using `ImGuiChildFlags` do not compile here.

## The approved visual direction

Warm rose-tinted light canvas, white work surfaces, rounded pills, one confident primary action and large readable information. The user's in-game review requested clearer delineation: use visible warm charcoal outlines and small shadows for major surfaces. Keep table separators quieter than control boundaries. Use restrained color: the accent identifies selection/action; green identifies gains/success, red losses/errors, amber attention/treasure valuation, blue information. Include a label or sign; color alone never carries meaning. Keep help behind (i) controls. Critical warnings, permission consequences, stale data, progress and errors remain visible.

Dark mode is equally supported. Existing dark/accent/text-size/contrast preferences are preserved; first-time defaults are light, Rose accent and Comfortable text. Do not reset someone’s settings to force the new look. Mascots remain in optional help popups.

### Tokens and typography

| Token | Light | Dark |
| --- | --- | --- |
| Canvas | approximately `#FCF8FA` | `#211B21` |
| Surface | white | `#302730` |
| Elevated/input | `#F8F2F5` | `#3B2F39` |
| Primary text | `#352A35` | `#F7EDF4` |
| Secondary text | `#736170` | `#C8B6C4` |
| Rose accent | `#9B416B` | `#F0A8C7` |

The C# tokens are authoritative. Avoid hardcoded colors in feature panels. Accent, text and semantic colors adapt to dark mode; high contrast strengthens secondary text and boundaries. Enabled text/token checks cover light/dark surfaces, selected fills and all five accent buttons (minimum measured ratio 4.54:1). This is a token check, not a certification of the entire application.

Body font sizes are 18/20/23 px for Standard/Comfortable/Large. Section headings are 1.2× body, page titles 1.5×, display totals 1.75×. These are **separately rasterized managed fonts**, not stretched body glyphs. `TraderFonts` owns and disposes handles; MainWindow pushes the body font and wires scoped delegates. Use `using (TraderStyle.PushHeadingFont?.Invoke())` for local hierarchy. Never reduce data below the chosen body size to make a layout fit.

Spacing follows 4/8/12/16/20/24 logical units. Controls are normally at least 36 logical units high, radius 12; major surfaces radius 20. Use `TraderStyle.Px` exactly once. It combines the text-size ratio and Dalamud UI scale. Text measurements and `GetContentRegionAvail()` are already pixels; do not scale them again.

## Information architecture and components

- Persistent horizontal navigation: Transfers, Inventory, Stores, Fuel, Ledger. More contains Utilities, Timeline, Connections and Settings. Narrow layouts show a named workspace selector. Search/Ctrl+K reaches every route. Route IDs and previous subpages are retained.
- Page heading and emergency Stop all stay at the shell level. A panel should not repeat the page title.
- `PageHeader` places short view selectors in the true horizontal center, with equal space reserved on both sides for the title and trailing actions. If the measured controls cannot fit, they move to a centered next row. Width arguments are physical pixels. Use `TabsWidth` or `SegmentedWidth`, and `Tabs(..., bottomSpacing: false)` inside headers. Preserve help and Stop all at every supported size.
- `Outline` is the visible edge token; `Border` is the quieter table/separator token. Native frames have a one-logical-unit outline (1.5 in higher contrast). Do not double-draw borders around native buttons. Transparent navigation controls opt out; selected pills keep an accent outline. `SurfaceShadow` is supplementary, never the only boundary. Dark mode uses a lighter edge rather than black.
- Standard frame padding is derived from the selected body font and 36-unit control height. Dropdowns and adjacent action buttons should share top and bottom edges; do not reintroduce fixed six-unit vertical padding in individual panels.
- Use one primary working surface for a related region. `BeginSurface`/`EndSurface` are auto-height using a single-column table and draw channels compatible with these ImGui bindings. **Never nest surfaces**, always call EndSurface even if BeginSurface is false, and never early-return across an open scope. Surfaces use the parent scroll; they are not independent scroll containers.
- `PrimaryButton`, `SecondaryButton`, `DangerButton`, `ActionButton` preserve native keyboard/mouse and disabled behavior. Custom drawing decorates the native hit target. Labels wrap when necessary. Keep short visible verbs with icons; icon-only controls need tooltips.
- `Tabs` use selected pills and collapse to a selector if labels cannot fit. `Segmented` provides short choices. Do not create a bespoke styling system for each panel.
- `NextAction(label)` wraps toolbars based on measured space. Do not assume a chain of SameLine controls fits at Large text.
- `FieldLabel` places labels above full-width inputs. Input fill differs from the surrounding white surface. Avoid trailing labels that can disappear offscreen.
- `Toggle` includes its full wrapped label in the native hit target.
- `Guide`/`Help` provide on-demand explanation. `StatusLine`, `Badge`, `Loading`, `EmptyState`, and `UiTone.Progress` distinguish states. Animate only actual pending work.
- `SummaryBubble` uses prominent rasterized numbers; only the primary summary receives the accent surface. Values remain readable when a smaller font tier is needed.
- Saved Ledger lists are a single dropdown plus Edit. List management belongs in a bounded modal with a visible Save & use / Cancel footer. Edit copies the lists; changing names, filters or deleting drafts does not affect live preferences until Save. Recorded history is independent of these view filters.
- Ledger unit values are exact-item prices within each saved list. The fourth Watched items summary values net observed changes only, separately from actual gil and treasure holdings. Its four columns wrap to two or one at narrow widths. The list editor paginates item values, stages price edits with the rest of the list, and keeps validation beside its fixed footer even when an invalid field is hidden by scrolling or another draft list.
- Use `DataTable`, stable row IDs, frozen headers and right-aligned amounts. Large sources need pagination or virtualization, cached filtering/sorting and bounded item texture loads. Secondary details stack or move into selected-row details at narrow widths.
- Confirm destructive/irreversible operations with the target and consequences. Do not add confirmation to harmless browsing or reversible selection.

## Workflow invariants

Gil on hand excludes treasure NPC value. Ledger changes are observed cache deltas, not an exact transaction journal or profit calculation. Preserve opening/baseline adjustments, source coverage, retained histories and every item detail even when the compact table hides columns.

Inventory results aggregate per item; locations aggregate per character with optional storage drill-down. Saved lists, both-client totals, stale/partial cache disclosure and selected detail remain available.

Store drafts are distinct from published stock. Provider filtering must never deselect hidden characters. Friend permissions, request caps, checkout review, invoice totals and mannequin operations retain their service guards. Do not infer a permission from visibility alone.

Transfer/Fuel/Utilities start/stop/resume and AR completion options keep existing dispatch semantics. Scheduling dialogs keep validation and Save/Cancel reachable. UI rendering must not issue network/game operations or silently change ownership/state.

## Repeatable review process

1. Audit each subsection: its primary task, next action, data needed for a decision, empty/loading/error state and advanced controls.
2. Sketch with the same real data across alternatives; obtain a direction before implementing a whole visual system.
3. Fix shared tokens/components first, then feature layouts. Preserve stable IDs and navigation/selection/filter state.
4. Render the **production panel** with representative sample services. Inspect 880×620, a normal desktop window, Large text, 125–150% UI scale, light and dark themes. Scroll long views and inspect dialog bottoms; do not just compile.
5. Exercise native controls: disabled action remains disabled, wrapped toggle labels click correctly, hidden provider selections survive filtering, cancelled dialogs do not save.
6. Check large datasets and repeated frames; no service calls or unbounded sorting added to Draw.
7. Review diff for accidental behavior changes, run required checks, package, then publish a versioned release. Change the installer feed only after the asset is present.
8. Report what was actually verified. Native fixtures are not live gameplay; keep the remaining in-game check explicit.

## Native preview tooling and gotchas

Local fixture projects live under `C:/Users/Bahaa/Documents/Codex/2026-11-08/oka/work/`: `ledger-preview`, `item-search-preview`, `fuel-queue-preview`, `utilities-preview`, `automation-preview`, `workspace-review-preview`, `my-stock-preview`, `store-usability-preview`, `people-ui-preview`, `invoice-preview`, `setup-preview`, `visual-ui-preview`. They are development tools outside the public plugin package.

Some harnesses link production files, others copy them and replace only `InputText` with `FixtureInput` for the native preview ABI. Refresh those copies before taking screenshots. Do not port fixture stubs or their input adapter into the plugin. Use Release/`BuildProjectReferences=false` once the Core output exists to avoid simultaneous fixture builds contending on shared files.

Multiple font sizes produce multiple atlas texture pages. The software renderer must load every `io.Fonts.Textures` page, assign its ID, and choose pixels by each draw command’s texture ID. Rendering every command with page zero produces broken glyphs that are not a production font bug. The Ledger and Inventory harnesses contain the corrected example. Use explicit glyph ranges for punctuation when loading Segoe UI. Dalamud provides the live game font and glyph handling.

Build/package: `./scripts/Build.ps1`. This runs Core tests and NativeChecks, builds Release and writes `artifacts/AsheTrader-<version>.zip`. The script deliberately places TEMP/TMP under artifacts so package moves stay in the permitted workspace. A direct build without this may hit a temp-file move permission error. No Cloudflare redeploy or database migration is needed for this UI-only change.

## Suggested prompt for another chat

> Read `docs/rose-atelier-handoff.md` and the current shared UI components before changing this plugin. Follow the approved Rose Atelier direction. Audit the relevant workflow, preserve its state and service guards, implement using shared components and rasterized font tiers, then render and inspect the production UI at normal/minimum sizes, Large text, 150% scale and both themes. Fix visual and interaction defects found during review, run the appropriate checks, and report the evidence and remaining live-test limits. Do not consider compilation alone completion.

## References and evidence

The direction adapts, rather than copies, [Linear’s hierarchy and alignment approach](https://linear.app/now/how-we-redesigned-the-linear-ui), [Apple’s typography guidance](https://developer.apple.com/design/human-interface-guidelines/typography), [Material’s typography system](https://m3.material.io/styles/typography/overview), [Raycast’s command-first interactions](https://www.raycast.com/), and [Shadcn’s consistent component vocabulary](https://ui.shadcn.com/). Native Dalamud/ImGui constraints remain authoritative.

See [the implementation audit and validation record](rose-atelier-review.md) and the native sample screenshots there. No claim of Apple/Google certification or exhaustive accessibility conformance is made.
