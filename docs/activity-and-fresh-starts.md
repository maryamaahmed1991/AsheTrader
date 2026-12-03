# Activity and fresh starts (0.10.0.0)

## Ending and starting transfers

End job is available while running or paused. Confirming it cancels all remaining deliveries, preserves confirmed receipts and uncertain evidence, and prevents delayed commands or responses from restarting the old job. It does not finish leftover relay cargo, reconcile old movements, or enable AutoRetainer Multi as a completion action.

A new job uses its selected providers and current Allagan Tools caches, followed by the existing execution checks. Inventory already moved remains where it is; include a former relay as a provider if the new job should collect its cargo. Deliver-amount targets apply to the new job, so repeating a fixed quantity can deliver that quantity again. Use restock-to-total targets when the intention is a final stock level.

The coordinator retains a stop request until the paired worker acknowledges that its previous actions have stopped. The ended job remains ended while disconnected. A new run may wait for this acknowledgment and normal client readiness, but no old-job inventory reconciliation occurs. Both clients need protocol 7 (0.10.0.0). An older client receives a pause request and must be updated before a fresh job can proceed.

`ended-transfers` stores the terminal run evidence and command IDs that must never execute again. Worker records remain intact; cancellation never fabricates a zero-movement result. End intent is persisted before stopping actions, and startup recovers that intent if interrupted before the main run checkpoint was saved.

## Persistence and pacing

`worker-journal.json` is read as the legacy baseline. Updated/new operations are atomically persisted separately under `worker-records`, with existing write-through and conflicting-writer checks. Storage/trade intent and result checkpoints remain durable. A failed checkpoint still stops automation.

On a copied journal containing 7,859 records (about 17 MB), 20 changed-record saves measured approximately 85.5 ms median for rewriting the full history versus 4.0 ms for the new record writer. This isolates persistence cost, not game round-trip speed. Preparation also avoids saving identical status text every frame. Native purchase/trade confirmations and movement verification are unchanged.

Preserve the baseline plus both new directories in backups. Old plugin versions ignore the new format; do not downgrade and resume an active installation.

## Preview and timeline

Generate / refresh preview reads both clients' cached inventories without logging characters in or moving items. It shows funded routes, combined item lines, potential relay choices, collection worlds/DCs, cache retrieval age and shortages. Capacity hints and inventory caches are estimates, not reservations. Execution can choose differently as live capacity and travel state change.

Timeline shows working, waiting, automatically recovering, paused, attention and terminal milestones. It retains the latest 1,000 entries, filters by source/search/highlights, and opens the underlying workspace. It observes existing store data refreshes and adds no network polling. Shared store activity is therefore only as current as the store services; this is not a cross-client log collector. Older requests without a completion timestamp use their creation time on first observation.

Notifications are local Dalamud popups and default off. Completion, attention/shortfall and invoice/payment-ready notices are individually configurable. Startup history is not announced again. A broken timeline file disables history writing without affecting gameplay journals.

## Verification and limits

- 1,208 automated tests and six native dispatch checks passed before packaging; the packaged build is checked again by Build.ps1.
- Regression coverage includes ending with unresolved storage/relay cargo, ignoring delayed responses, no resume after reload, fresh stock for a subsequent run, persistence compatibility/conflicts, direct and relay previews, mixed-item route aggregation, preview invalidation and timeline deduplication/retention.
- Production ImGui panels rendered against sample data at 880×620 and 1080×760/800, plus 1320×930 at 150% scale, including 1,000 timeline entries. These are offscreen fixtures, not live game screenshots; item icons are placeholders in the fixture only.
- Two-client stop acknowledgment and actual trade cadence still require an in-game test. Test with both clients updated; end a run and start a new one, then confirm the old commands do not resume. Compare several successive trade windows and capture diagnostics if the gap persists.
