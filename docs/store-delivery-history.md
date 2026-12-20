# Store delivery progress and history

Open **Stores → Activity** and select an order. The detail view has its own **Items** and **History** tabs; **Back to orders** returns to the existing search and filters.

## Item amounts

- **Requested** is the original reservation.
- **Confirmed** counts deliveries recorded by the supplier. A dash means no usable evidence has arrived, not zero delivered.
- **Remaining** includes work still to do and any unverified movement. When a final receipt is saved, this becomes **Shortfall**.
- The saved timestamp describes a cloud checkpoint, not a live inventory check. Updates can arrive after the in-game trade.

An interrupted trade is not silently counted as delivered. Its warning remains distinct from confirmed quantities. The final receipt takes precedence over a provisional checkpoint. If the saved evidence is invalid, quantities remain unknown instead of falling back to an older, possibly misleading snapshot.

An ended delivery can still be invoiced for its confirmed partial successes. **Create invoice for this delivery** appears only when a final receipt has positive confirmed deliveries and the request remains uninvoiced. No active-progress checkpoint is an invoice, and this does not change the existing one-invoice-per-request protection.

## Ending an active delivery

On a participating client, **End delivery…** asks for confirmation and saves the stop intent. Remaining transfers must not restart. The detail view distinguishes:

- **Ending delivery** — the request is saved; both clients have yet to acknowledge stopping.
- **Waiting for recipient** or **Waiting for supplier** — one client stopped and the other still needs to report back.
- **Finalizing delivery** — both stopped; the supplier is saving the final receipt and settling the reservation.

An offline client cannot acknowledge that it stopped. Its saved stop request is picked up when it reconnects. Until settlement, the reserved stock stays reserved. The action is available only for the order currently assigned to this participating client; viewing a shared order on another owner client does not grant control of that client's game session.

## History

History shows the latest 40 shared milestones, newest first, in pages of ten. Each entry identifies the supplier, recipient, or store. **Issues & recovery only** includes both a problem and its recorded resolution. Repeated status updates are coalesced by the store.

Older orders may have only a final receipt. The supplier's local **Past Trades** remains available for local detail. This feature covers store deliveries; ordinary trusted-client and LAN transfers keep their existing local workflow.

## Rollout and validation (0.13.0.0)

Apply catalogue migration `0010_delivery_control.sql` before deploying the Worker, then update both delivery clients. Roster protocol 9 identifies clients that understand the durable control flow; an older client is asked to update before new delivery work is dispatched. A saved stop is observed even while the request is deliberately paused. Ordinary transfer pairing is unchanged.

The local `friend-transfers.json` retains an immutable pending checkpoint until its exact revision is acknowledged. The supplier saves the initial cloud run identity before its first workflow command, then publishes changed progress in the background at roughly five-second intervals. Control polling is independent of gameplay pause. Missing credentials, conflicting journal evidence and failed persistence block further dispatch; they never authorize replay or invent a stopped acknowledgment. The `FriendCloud` diagnostic line includes synchronization state and acknowledgment timestamps, without credentials.

Validation: 1,430 C# tests, 67 real-SQLite service tests and six native dispatch checks passed. Focused production-linked cases cover sequential/offline acknowledgments, paused requests, lost upload responses, reloads, native idle checks, terminal cleanup and failed local saves. Native production-rendered UI fixtures cover light/dark, narrow/wide, large text and 150% scale; four order-detail mouse interaction checks and twenty Ledger editor checks passed. These are automated/fixture checks, not live in-game validation.

First live check: update both clients, request a small known quantity, confirm saved quantities in Activity, then end a partially completed request with the other client disconnected. Its stop should remain pending until that client returns, without restarting the delivery. Check that the final invoice contains only the confirmed amount. Preserve diagnostics from both clients if the saved status or quantities disagree.
