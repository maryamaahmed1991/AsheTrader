# Multiple FFXIV instances on one PC

Version 0.9.1.0 adds an explicit same-computer connection flow. Earlier versions
already had a loopback-capable transport, but discovery and setup assumed LAN PCs.

## Setup

1. Run each game with its own XIVLauncher/Dalamud configuration folder. Configure
   AutoRetainer for the account in that game and keep its Allagan Tools cache ready.
   Do not clone Ashe's Trader settings, credentials or journals into another instance.
2. Update Ashe's Trader in both game instances. Open **Connections** and select
   **Same PC · multiple game instances** in both.
3. Give each instance a distinct name, such as Main Account and Second Account.
4. In the first instance choose **Coordinator · create jobs here**, click
   **Start local coordinator**, then **Copy pairing key**.
5. In the second instance choose **Worker · follow the coordinator**, paste the
   key, and click **Connect to this instance** beside the first instance's name.
6. Enable **Allow the coordinator to run jobs on this client** on the worker.
   Refresh both rosters. Keep automatic connection enabled after pairing.
7. Build and run a transfer on the coordinator as usual.

Existing store-backed trusted invitations also work: select Same PC on both
instances before creating/joining the trusted invitation. Store credentials are
not needed for the direct local pairing flow. Disconnect before changing between
Same PC and Separate PCs; finish active/queued jobs first. The trusted peer identity
and key are retained when changing the connection location.

## What is independent

Each instance has its own peer identity, saved jobs, schedules, fuel queue, utility
queue, AutoRetainer IPC, pairing credentials and trade journals. Only the selected
two instances take part in a transfer. Several independent pairs can coexist; a
single transfer still cannot span three or more clients. One client cannot be a
worker for multiple coordinators at once.

Stores still label publishers as PCs. Treat each game instance as a separate
publisher: use **Add my other PC** to give it its own publisher invitation, then
configure and publish its own providers. Each publisher counts toward the store's
PC allowance. Do not import the same publisher credential into both clients.
Friend-triggered requests continue using their existing hosted transport even
when both games happen to be on the same computer.

Both games must remain running and receive framework updates while in the
background. Extremely low background frame rates can slow automation. This update
does not change game or third-party plugin settings.

## Isolation and recovery

Local coordinators bind only to IPv4 loopback, with a port allocated by the OS.
Same-user discovery stores only a name, peer ID, PID, port, connection state and
timestamp under LocalAppData/AsheTrader/LocalClients. It contains no pairing keys,
store credentials, inventory or gameplay commands. Hints expire after 20 seconds;
identity is still verified by the normal authenticated handshake. On reconnect,
workers look up their remembered peer's current port rather than trusting an old
port. Local discovery works across separate Dalamud configuration folders for the
same operating-system user. Different OS users need Separate PCs/LAN mode.

The plugin refuses to load a second instance that shares an active configuration
directory or copied peer identity, before starting its services. Close the duplicate,
set up a fresh Ashe's Trader configuration for the second instance and invite/pair
it normally. Never erase an unfinished journal to resolve an identity conflict.
Independent configurations do not merge or migrate existing jobs.

## First live test

Use two inexpensive item types and small quantities. Check that the names and
character rosters belong to the intended accounts, only those game windows move,
AR Multi pauses on both instances and the result appears in Past Trades. Disconnect
and reconnect while idle to verify the remembered pairing. Restart the coordinator
and confirm that the worker reconnects despite the changed listening port. Saved
ordinary transfer jobs retain the existing explicit-resume behavior after reload.

Automated coverage checks independent loopback pairs, credential authentication,
discovery expiry/malformed files, duplicate configuration/identity exclusion and
lease release. Live in-game multibox testing remains necessary.
