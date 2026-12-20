# Ashe private catalogue service

One Cloudflare Worker and D1 database can host the original store plus up to 20 invitation-only stores. The public plugin repository contains code only; deployments, credentials, published inventory and production configuration are separate. The service has no public catalogue endpoint or open registration. `/health` exposes only the service name/version. All `/v1/*` endpoints require bearer authentication. See [hosted store setup, item permissions and maintenance](../../docs/hosted-stores.md).

## Local development

Use Node 24 or later. Run `npm ci`, then `npm test`. Tests execute the production SQL against a real in-memory SQLite database (including JSON queries). `npx wrangler dev` provides a local Worker/D1 environment; apply migrations locally with `npx wrangler d1 migrations apply ashe-private-catalogue --local`.

## Deploy a new hosting service

Ordinary store owners do not need these steps: they redeem a host-issued store invitation inside the plugin. These instructions are for a separate service operator.

1. Authenticate the official Wrangler CLI to your account. Scope access to account/user read, Worker/script write and D1 write. Keep credentials outside the repository.
2. Create a D1 database. Copy `wrangler.jsonc` to ignored `wrangler.production.json`, set the database ID and account ID. Use a distinct Worker/database name if hosting more than one store. Keep the request rate-limit binding enabled.
3. Apply migrations with `npx wrangler d1 migrations apply ashe-private-catalogue --remote --config wrangler.production.json`.
4. Deploy with `npm run deploy`. Use the resulting HTTPS root URL.
5. Run `node scripts/bootstrap.mjs https://YOUR-WORKER.workers.dev/` once. It creates private local owner material and initialization SQL. Import `private/bootstrap.sql` using `wrangler d1 execute ... --remote --config wrangler.production.json --file private/bootstrap.sql`. Cloudflare's import handles the transaction. Re-running initialization against an existing store fails rather than replacing the owner's key.
6. Encode the owner JSON as `ashe-store:v1:` followed by standard base64 of its UTF-8 JSON. Connect it in the plugin. Keep the code private, or provision the encrypted credential file locally. Do not put it in logs, screenshots, the public repository or a release ZIP.
7. `node scripts/smoke.mjs` verifies a new empty deployment with artificial stock and temporary credentials, cleaning them up in `finally`. It reads only `private/owner.json`; do not use it on a store containing real stock because it asserts the final catalogue is empty.

The owner material under `private/` is sensitive. After setup, keep an encrypted offline backup and remove plaintext bootstrap material. Rotate a lost owner credential through the authenticated Cloudflare database console/CLI using a newly generated 256-bit key and SHA-256 hash; never store the plaintext key in D1.

## API and limits

Apply `0003_friend_orders.sql` before deploying 0.7.0. The new transfer endpoints require existing catalogue authentication plus explicit per-reader/per-publisher grants. They do not turn reader codes into publisher or trusted-device credentials. The `TRANSFER_LIMITER` binding permits bounded active-delivery polling separately from catalogue reads.

- `GET/PUT/DELETE /v1/transfers/grants`: owner manages request permissions.
- `GET/PUT /v1/transfers/offer`: publisher reads/replaces its offer with revision checks; reserved stock prevents replacement.
- `GET /v1/transfers/offers`: readers see only granted profiles and unreserved counts.
- `GET/POST /v1/transfers/orders`: scoped list or atomic, idempotent stock reservation (maximum 20 queued/active per publisher; one per reader).
- `POST /v1/transfers/orders/:id/claim`: supplying publisher claims a queued request with recent recipient presence; only one active per source.
- `POST .../presence`: the requesting reader advertises readiness and reads state.
- `POST .../exchange`: active participants exchange bounded messages. Readers cannot send game commands, and neither direction permits private inventory sync. Messages are deleted after acknowledged receipt; unacknowledged messages remain for recovery until settlement.
- `POST .../cancel`: cancel queued requests, releasing their reservation.
- `POST .../finish`: publisher settles an active request and writes an opaque JSON receipt string (preserving 64-bit identifiers). Its entire reservation is consumed conservatively, once; refresh stock after partial results.

Requests and receipts are hosted privately in D1. Selected character identities and game commands/results pass through the authenticated HTTPS mailbox during delivery. This is separate from the LAN-only trusted-device metadata endpoints below. No new grants or game automation are enabled by deploying the service. See [friend delivery setup and limitations](../../docs/friend-deliveries.md).

Apply migration `0002_devices.sql` before deploying 0.6.1. Device trust uses separate credentials/tables; catalogue readers and publishers cannot create or use device links.

- `POST /v1/device-links`: owner creates a coordinator credential and a ten-minute one-use invitation (maximum eight links).
- `POST /v1/device-links/redeem`: invitation claims exactly one worker identity atomically and returns its own device credential.
- `GET/PUT /v1/device-link`: linked devices read rendezvous metadata/update presence; only the coordinator can update a private IPv4 endpoint.
- `DELETE /v1/device-link`: either linked device revokes the entire pair.

No inventory or command relay is hosted by these endpoints. Device tokens cannot call the catalogue endpoints, and store tokens cannot act as a paired device. Cloud outages do not disable an already trusted local pairing; revocations are learned on successful authenticated service polls.

- `GET /v1/catalogue`: owner, publisher or reader. Aggregated NQ/HQ stock and publication timestamps only.
- `GET /v1/manage`: owner. Sources and revocable credential metadata (no plaintext secrets).
- `POST /v1/keys`: owner. Create reader/publisher; the new 256-bit secret is returned once.
- `DELETE /v1/keys/:id`: owner. Revoke; publisher removal also deletes its stock.
- `GET /v1/source`: publisher. Current revision and store-specific HMAC salt.
- `PUT /v1/source`: publisher. Replace its complete snapshot at the expected revision.
- `DELETE /v1/source`: publisher. Clear its stock at the expected revision.

Up to eight publishers, 100 reader invitations, 500 opaque inventory owners and 5,000 stock entries per publisher; maximum request body 512,000 bytes. Credentials are hashed with SHA-256 (high-entropy tokens, not passwords). The snapshot replacement is a single conditional SQL statement that checks revision, current authorization, and overlapping inventory owners across sources. Cross-PC overlaps fail instead of double-counting or preferring whichever stale cache uploaded last. Unknown payload fields are discarded.

All responses use `Cache-Control: no-store`, no CORS headers are enabled, clients refuse redirects, and server errors do not include request bodies, tokens or SQL. Worker observability logging is disabled. Cloudflare still handles infrastructure metadata under the account's service terms. Built-in rate limiting is approximate per Cloudflare location, not a strict global quota; Free-plan limits remain applicable.

## Unified Shop (0.9.8.0)

Apply `0009_shop_permissions.sql` before deploying. `/v1/transfers/shop` reads the same offered stock and reservations for request-enabled friends, view-only friends, and owner/publisher previews. Item grants filter stock, prices and breakdowns. Owners preview all their store suppliers; publishers preview only their own source. `canRequest` is explicit in the Shop response. Missing mode rows preserve existing request grants; new view-only grants never authorize orders, claims or delivery communication. Older grant editors that omit `canRequest` preserve the saved mode. Legacy `/v1/transfers/offers` excludes view-only grants. The old catalogue API remains for backward compatibility, but updated clients do not browse or refresh its separate stock selection.

Hosted stores upgrade schema 8 to 9 additively on access; newly invited stores include the table. No existing grant or stock is rewritten.

## Durable store delivery control (0.13.0.0)

Apply `0010_delivery_control.sql` before deploying the Worker, then update both delivery clients. Invited stores upgrade additively to schema 10 on access. Ordinary trusted-client and LAN transfers keep their existing behavior.

- `GET /v1/transfers/orders/:id/control`: read saved run identity, stop intent, each client's stopped acknowledgment, confirmed progress, and the latest 40 lifecycle/status events. It returns the current order state even before its first checkpoint.
- `POST .../progress`: the supplying publisher sends `{runId, jobId, sequence, receipt, hasUncertain, status?}`. Bind the run before dispatching its first game command. Sequence numbers increase; replaying the exact same sequence and receipt is idempotent. Confirmed item quantities cannot decrease, exceed the request, or switch runs. `receipt` remains an exact JSON string so 64-bit identifiers retain precision. Checkpoints are not invoices or evidence that an offline client stopped.
- Optional `status` is `{kind, detail}`: `working`, `waiting`, `recovering`, or `attention`, with at most 240 characters of plain user-facing text. Do not send raw logs, URLs, or credentials. Identical states are coalesced; same-kind detail changes are limited to one event per 30 seconds.
- `POST .../stop`: either original participant sends `{}` to persist stop intent. The supplier binds its ended journal with `{runId, jobId, peerId, commands}`; `peerId` must be the order's recipient client and command IDs are stored in sorted order. Queued requests cancel immediately. For an active request, intent alone retains stock reservations and waits for actual local cleanup. A supplier that has never started/bound a run can send `{notStarted:true}` to cancel before execution.
- `POST .../stopped`: each participant independently sends `{runId, jobId}` only after its matching local actions have stopped. It must match the supplier's saved stop record. Acknowledgments persist across disconnects and do not require both clients online together.
- `POST .../finish`: a stopped controlled run requires both saved acknowledgments. Its terminal receipt must preserve all confirmed checkpoint quantities. Final partial deliveries remain invoiceable once, for their confirmed quantities only; uncertain movement is never added to those quantities. The entire reservation is still conservatively consumed until the supplier republishes fresh stock.

All mutations use compare-and-swap checks inside atomic D1 batches. Stop blocks new gameplay mailbox messages and removes queued gameplay messages; teardown messages remain available. Clients must also honor stop state before starting/replaying local work because an already delivered command cannot be recalled by the server. Completed requests are never reopened by a delayed stop or checkpoint.

Control reads, stopping, acknowledgments, progress, and settlement remain available when a hosted store reaches its daily allowance. Authentication and per-credential rate limits still apply. Removing an offer grant does not strand cleanup by the original participants; revoking their actual credentials still denies access. Both the requester order list and the owner's shared billing activity include saved control/progress/history. No new ordinary-pair control endpoint is introduced.
