# Connection setup wizard

New installations open the wizard on their first visit to **Connections**. Existing paired installations keep the normal screen. **Setup wizard** at the top of Connections opens it whenever needed; **Exit wizard** remembers dismissal without forgetting a pairing. An unfinished wizard also remembers its step across reloads.

1. **Location:** choose separate PCs on the same reachable network, or two game instances on one PC. Same-PC instances require separate Dalamud configuration folders.
2. **Role:** choose **Manage jobs here** on the coordinator and **Follow my other client** on the worker. Give each client a recognizable name.
3. **Connect:** use LAN/local pairing, or a trusted-client invitation. For direct pairing, start the coordinator, copy its pairing key to the worker, then find/select the coordinator. LAN has an advanced address fallback. For invitations, the coordinator needs store owner access; generate an invitation and paste it into the worker's wizard. Friend/store publisher invitations are different credentials.
4. **Checks:** review local AutoRetainer, Lifestream, vnavmesh and Allagan Tools availability, and both rosters. Enable coordinator control on the worker to permit jobs. Checks read caches and import character data; they do not switch characters or start game operations. Check both clients, since plugin availability is local.
5. **Ready:** finish, browse inventory, or go to transfer setup. Finishing alone does not start a job or change AR Multi mode.

Existing pairing and active jobs constrain which settings can change. The wizard never silently replaces a remembered peer. Normal Connections settings remain available after exiting, including confirmed forgetting of an old pairing.

# Fuel estimate

Under **Start fuel run**, the preview shows **estimated purchase / credit maximum**, in tanks and stack equivalents. The maximum uses selected, configured FCs' cached balances at 100 credits per tank, after credit reserves. Shared FC balances are counted once, using the newest available observation. Skipped buyers do not contribute.

Estimated purchases additionally apply buyer thresholds and targets and cached additional space in carried inventory and enabled retainers. Stack equivalents use the item's actual stack size and include partial stacks. Missing snapshots show **Unknown**, with missing-cache counts in contextual help. This is a planning estimate; live credits, access, inventory changes and storage availability can change the result. The purchase workflow still checks the actual shop price and inventory.

Only selected buyers' inventory caches are read, at most once per 30 seconds per buyer/storage setting, on the framework thread. Calculations reuse these snapshots and refresh after setup changes without logging into any characters. Fuel runs do not use saddlebags.

## Verification

- 1,179 core regression tests and six native dispatch checks pass; release build has no warnings or errors.
- Persistence tests cover first visit, existing-pair migration, dismissal, completion, reopening, reloads and malformed preferences.
- Estimate tests cover shared FC balances, reserves, targets, deposit-disabled capacity, newest FC observations, missing caches, skipped buyers and empty/zero-credit queues.
- Native ImGui fixtures render the production wizard and estimate at 900×660, 650×560 and 990×840 at 150% scale. Wizard details scroll independently of the navigation footer. Fixtures use sample services and do not validate live pairing or game execution.
