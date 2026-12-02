# Invitation-only hosted stores

Version 0.9.0.0 adds independent stores on one hosted service. Installing the
public plugin does **not** authorize store creation. Only the existing root
store owner can issue store-creation invitations.

## Approve a store owner

1. On the PC with your owner credential, open **Stores → People & PCs**.
2. Open **Hosting → Invite a store owner**.
3. Enter their name. Defaults are two supplying PCs, ten friends, five
   queued/active requests, and 100,000 authenticated API requests per UTC day.
   Expand **Adjust invitation limits** to change them.
4. Create and copy the invitation. Send it privately. It expires after seven
   days by default and can create only one store.

The recipient pastes it in **Stores → People & PCs → Store connections**, enters a store name, and
chooses **Create my store**. Their owner and first-PC publishing credentials are
generated and encrypted locally before setup contacts the service. They then
choose providers/items in **My stock** and invite their friends. They need no
Cloudflare account or database configuration.

If the response is interrupted, **Finish store setup** recovers the same store
using the saved identity. Do not delete the encrypted credential file during
setup. One PC can currently manage/supply one store while shopping at multiple
stores. The store selector shows names instead of identical hosting addresses.

## Decide which items a friend gets

1. Publish the supplying PC's delivery items in **My stock**.
2. Under **People & PCs → Friends**, create a friend invitation, copy its code, and choose **Choose friend's access**. Existing friends can be selected from the searchable list.
3. Beside the supplying client, choose **Choose access** or **Edit access**.
4. Choose **View only** or **Can request**, then **Only selected items** and check the items. Use **Save access**; existing grants show a review before **Apply changes**.

For example, Alice may see/request Coke and Hardened Sap from Main PC's ALT A
supply configuration, while Bob may also see/request Aqueous Whetstone. Item
quality is separate. Provider selection still belongs to the supplying PC's
My stock configuration; this is an item permission layer, not a second provider
roster per friend.

**Select matching** adds an explicit list of search matches; **Clear matching** removes only matches. Hidden selections are preserved. With an empty search, these apply to all listed items. Future items stay
hidden. **All current and future items** deliberately grants broader access.
**No access** removes that PC's grant. Shop visibility and request validation enforce the selections on the server. View-only grants cannot request or claim stock; older clients cannot bypass this.
New friends see no stock until granted access. Existing request grants stay unchanged on upgrade. Legacy catalogue-only readers need item grants for the unified Shop.

Changing to view-only cancels queued requests from that supplier. Changing selected items cancels incompatible queued requests and releases their
reservations. An active delivery must finish before its item selection changes.
Removing access entirely is immediate and stops active communication: end and
reconcile active deliveries before using that action.

## Hosting controls and limits

The administrator can revoke unused invitations, suspend/restore a store, and
adjust its allowances. Suspension blocks new publications, invitations, and
jobs; existing work can finish. Records are retained. Daily allowance exhaustion
blocks ordinary calls until the next UTC day or an allowance increase; delivery
settlement/cancellation and listing progress remain available. A limit can delay
an active workflow, so increase it before a planned large migration.

The pilot service supports 20 non-revoked hosted stores. Additional fixed
ceilings apply: eight publishers, 100 readers, 5,000 snapshot entries per PC,
50 delivery item lines, 5,000 stored delivery records, 5,000 invoices, 10,000
listing tasks, and 200 mannequin profiles per hosted store. History is never
automatically deleted to make space. Contact the host if a record limit is reached.

**Refresh hosted stores** shows accepted calls today and database rows read and
written by scoped store operations. It excludes some hosting/authentication
overhead and is not a bill estimate. Limits reduce usage; they do not guarantee
a maximum Cloudflare invoice. Infrastructure subscription, database storage and
unauthenticated traffic remain separate. Keep Cloudflare usage alerts enabled.

## Deployment and maintenance

Apply migrations through 0009 to the existing database before deploying the new
Worker. These are additive; the original store, URLs, credentials and records
remain intact. No production stock is uploaded by migration or registration.

Each invited store uses a generated relational table namespace in the **same D1
database**. This deliberately keeps the existing mature SQL workflows unchanged
while isolating every table, index and foreign key. Requests select a namespace
through `/stores/<32 lowercase hex characters>/`; credentials are authenticated
inside that namespace. Root credentials do not act as invited-store credentials.
The root-only hosting API controls invitations and limits, not store operations.

`store-schema.mjs` contains the store-only schema through version 9; hosting
tables remain global. Tests compare it to the migrations and verify every table
is covered by the SQL identifier mapper. Future store migrations must update the
schema and mapper, apply scoped migration statements to **all existing hosted
namespaces**, and advance their `schema_version` before changing the supported
version. Do not apply an ordinary root migration and assume hosted tables changed.
Do not remove table namespaces without an explicit backup/retention decision.
