# Friend-triggered deliveries

**Stores** lets a friend reserve explicitly offered items and request delivery to one of their AutoRetainer characters. Update both PCs to 0.9.8.1 or later. Internet access is sufficient; this uses a temporary authenticated HTTPS mailbox, not LAN pairing or port forwarding.

The pages are **Shop** (browse and request), **My stock** (configure and publish supplies), **People & PCs** (connections, invitations and permissions), **Activity** (incoming deliveries, your requests and receipts), and **Invoices** (issued and owed invoices). The current delivery is visible on every page. Detailed explanations live behind the **i** buttons.

## Invite your friend

1. On the client with your owner credential, open **Stores → People & PCs → Friends**. Choose **Invite friend**, enter their name, then **Create invitation** and **Copy code**. Send it privately. Keep owner and publisher codes private. The code stays available under **Show code actions** until dismissed.
2. Your friend installs/updates Ashe's Trader, opens **Stores → People & PCs → Store connections**, pastes the code and chooses **Connect code**. Clients with no owner access open this connection form directly. New invitations show no stock until you choose item access.
3. Choose **Choose friend's access** in the invitation dialog, or select them in **Friends**. Beside a supplier, use **Choose access** or **Edit access**. Choose **View only** or **Can request**, select items, and **Save access**. Existing grants require a review before **Apply changes**. **All current and future items** explicitly includes later additions. Search and matching-only selection preserve hidden selections. Existing grants are unchanged until edited. See [hosted stores and item permissions](hosted-stores.md).

The friend needs AutoRetainer, Allagan Tools, Lifestream and vnavmesh installed and working for automatic delivery, travel and retainer deposits. Refresh their AutoRetainer roster so the intended receiving character is listed. Keep its cached inventory available in Allagan Tools, and use a recipient that can reach the selected meeting territory. No owner credential, publisher credential, Cloudflare account, or LAN pairing is needed on their PC. Both games must be running for delivery; catalogue viewing works while the supplier is offline.

## Supplying PC

1. Keep this PC's existing publisher credential in Stores. Each supplying PC needs its own publisher credential.
2. Open **My stock → Providers** and select provider characters. Search and world groups help find characters; bulk selection applies to matching rows. The supply profile name is in **Settings**.
3. In **Items & prices**, add items and select Normal or HQ. Each item uses all selected providers by default; select its row to choose a smaller set. Enter a **Hold** quantity to keep personal stock, and optionally set a unit price. In **Settings**, record an outdoor meeting spot with a main aetheryte, then **Review & publish changes**. The meeting world is chosen automatically. Allagan Tools supplies carried and retainer stock; publication does not log in characters. Missing caches block publication.
4. Use **Manage who can request** to go directly to **People & PCs** and grant a specific friend access to a supplying PC. New friends see no items until you choose their access.
5. Enable **Allow deliveries while this PC is idle** in My stock. Publication alone does not enable game actions. Keep the game and plugin running.

No saved transfer job or recipient is needed to configure supplies. Draft selections are saved independently and do not change the published profile until you publish again. Existing profiles carry over, including item-specific providers and meeting points; missing Hold values default to 0. Requests with existing reservations must finish or be cancelled before replacing stock. Supply settings are independent on each client. **Refresh counts** and automatic stock refresh use the last published selection and holds without applying draft edits.

### Personal stock holds

**Hold** is a minimum to retain across an item's selected providers on this supplying client, not an amount to keep on every character. Normal and HQ are independent. For example, 5,000 cached items with a 1,000 hold publishes 4,000; 700 already reserved for requests leaves 3,300 available. Items whose stock is at or below their hold are omitted from the published offer. A hold larger than current stock does not generate a request to restock it.

Hold edits are local drafts until **Review & publish changes** succeeds. The review lists old and new amounts. Other supplying clients keep their own holds; set them separately. Available counts and automatic refresh continue using confirmed published settings. The request service subtracts reservations after the hold, so reserved quantities are not deducted twice.

Delivery planning applies the published hold to the current discovered provider stock and reports a shortfall if there is less surplus than the original request. Smaller providers are retained first where possible to reduce visits. Execution also checks existing carried-stock observations before sending; it does not add scans between trades. Unobserved changes in cached storage remain a limitation, so a cache estimate cannot guarantee an exact live balance after unrelated manual actions.

The **Not published**, **Unpublished changes**, and **Published** badges describe your stock selection. Shop uses this single publication. There is no separate catalogue editor or mode. Legacy catalogue data is retained for older clients, but does not grant request permission or contribute to this Shop.

## Friend's PC

1. Connect the reader code in **Stores → People & PCs**. No owner/publisher credential or Cloudflare account is needed.
2. Open **Shop**, select the store, then choose a supplying client if there is more than one. A **View only** label means the owner has allowed browsing but not requests.
3. Enter quantities within the displayed availability and click **Choose recipient & review**. Refresh AutoRetainer characters if needed, choose the receiving character, review the item totals, then click **Reserve stock & request delivery**. Activity opens for the request. If refreshed stock is lower than your quantities, adjust them or use **Use available quantities** before submitting.
4. This authorizes the selected character's login, travel, receipt and retainer deposits for these item types. Optionally check **Enable AutoRetainer Multi Mode on this PC when finished**; it starts unchecked. It never authorizes sending the recipient's items away or controlling other characters.

One request is allowed per reader invitation at a time, up to 50 item/quality lines. One supplying PC handles one active delivery at a time. A request uses one supplying PC and one recipient; request another publisher separately afterward. It does not gather stock from all of the owner's PCs into a three-PC delivery. This first version uses carried bags and retainers; saddlebag packing is disabled only for friend sessions.

## Stock and execution

- Requests cannot exceed published available stock. The service reserves quantities atomically and subtracts queued/active reservations from availability. Concurrent requests cannot claim the same published quantity. Changed stock or permissions cause a refresh prompt rather than an oversized order.
- Published stock is a cache estimate with a timestamp, not a live inventory guarantee. If stock changes outside the plugin after publication, the existing transfer planner delivers what remains and records a shortfall; it never expands the requested amount.
- Both participants wait for other plugin jobs. The supplier disables AR Multi on both delivery PCs, waits for current AR work, then runs the existing multi-item transfer workflow. It collects the selected items from the selected providers and deposits on the recipient as space is needed. Successful completion enables AR Multi on the supplier; the recipient's saved checkbox controls its own handoff.
- Saved trusted-PC pairing is retained while the friend connection temporarily occupies the workflow. It reconnects afterward according to the previous auto-connect setting. Private trusted-PC inventory synchronization is disabled during friend delivery; the friend session exchanges only selected character information and delivery commands/results.
- A completed reservation is conservatively consumed in full, even after partial delivery. Refresh the supplying profile from Allagan Tools after the run to offer any leftovers again. This avoids advertising stale stock immediately after a delivery.

## Pauses and receipts

Queued requests can be cancelled from either side. **End delivery** on the supplying PC stops remaining work and archives the run; it does not perform an inventory reconciliation or resume that run. The clients must acknowledge stopping before its final receipt can be published. Confirmed progress is retained and uncertain outcomes remain in the history for inspection. Settlement conservatively consumes the reservation; refreshing the supplier's published counts makes leftover stock available again.

Unpaused, unfinished requests recover automatically after temporary interruptions and plugin reloads. They retain the same request and journal; both clients must be ready, AR Multi is disabled, and current AR work is allowed to finish before reconciliation. Retries back off from 5 to 60 seconds. An uncertain submission retries its original request ID, and a lost server claim acknowledgment restores the same reserved request. Both games and plugins must be running for execution to continue.

Explicit **Pause delivery** and **Stop all** suppress gameplay recovery, including after reload; use **Continue delivery** on the client that was paused when ready to continue. Continuing on one client does not clear the other client's deliberate pause. Invalid inventory evidence, unreadable progress or revoked credentials still require attention. **Check submission** remains available for deliberately paused submissions to check whether the server accepted them before clearing the draft.

From 0.12.2.2, the supplier can automatically reconnect an **ended** delivery solely to exchange its stop acknowledgment and publish its receipt, even while ordinary gameplay recovery is disabled. It does not relog characters, change AR Multi, or retry item movements. Other local tasks still take priority. If the receiving client was explicitly paused and then reloaded, **Continue delivery** there reconnects it so it can receive the supplier's end message. Update both clients. **Ending delivery** and **Finalizing** show this cleanup; **Retry finalization** appears only after a failure requiring attention. Once the old request closes, make a new request for remaining items. Do not delete journals or manually edit the request state.

From 0.12.2.1, preparation can automatically close an idle top-level retainer list left open at the summoning bell. It waits for both automation plugins to be idle with AR Multi off, uses the existing list-close action, and observes the list and bell interaction clearing before continuing. It does not dismiss retainer inventories, dialogue, quantity inputs, trades or confirmations. Closing is limited to three attempts within twenty seconds; a blocked or unsuccessful cleanup puts the request in Attention rather than repeating indefinitely. Update both delivery clients for the structured attention response. An explicit pause still requires **Continue delivery** after updating.

The supplier's **Past Trades** contains the full local receipt, including confirmed movements. The hosted receipt and the recipient's Past Trades contain item totals, requested quantities, final delivered quantities, shortfalls and outcome. Hosted receipts omit individual movement rows to keep large runs bounded. **Stores → Activity** also shows completed results, with separate **Supplying from this PC** and **My requests** lists. A failed or ended job does not automatically enable AR Multi.

Revoking request permission cancels queued requests and stops communication for an active delivery. Active reservations remain held until the supplier settles them. Do not revoke a live delivery as a routine cancellation; end it and let its receipt settle first. Reader codes are bearer credentials: use a separate invitation per friend, and keep owner/publisher credentials private.

## First live test

Use one provider, one recipient and two inexpensive item types, with small counts. Confirm:

1. An ordinary reader sees no requestable profile until permission is granted.
2. The request refuses a quantity above stock and reduces available stock when accepted.
3. AR Multi stops on both PCs, the correct characters meet, and both item types are delivered during the visit.
4. AR Multi returns on the supplier and only on an opted-in recipient; both PCs receive a receipt, and the supplying PC reconnects to its usual trusted PC.
5. A queued cancellation restores availability. Refresh the profile after the completed test.
6. A brief disconnection recovers automatically with correct delivered totals. An explicit pause stays paused, including after plugin reload, until continued.
7. End a test request while disconnected, then reload both clients. The supplier reconnects for stop acknowledgment and receipt settlement, without relogging, moving items or changing AR mode. If the recipient was explicitly paused, Continue there reconnects it. The receipt records an ended outcome and only confirmed delivery quantities. Refresh supplier counts, then submit a fresh request for any remainder.
8. With another local task running, the ended request waits without interrupting it. A mismatched stop archive or revoked credential shows Attention instead of repeating recovery messages. An unrelated pending stop must still block new work.

Tests cover server authorization, simultaneous stock reservations, replayed request IDs, revocation, mailbox message direction, receipt settlement and recipient command limits. Real game travel, trading and UI operation still require this live test. If it stops, copy Activity diagnostics from both participants; never include access codes.
