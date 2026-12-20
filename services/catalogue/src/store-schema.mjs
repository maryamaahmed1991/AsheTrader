// Store schema 10. Tested against store migrations; hosting tables stay global.
export const storeSchema = `CREATE TABLE store (id INTEGER PRIMARY KEY CHECK(id=1), name TEXT NOT NULL, salt TEXT NOT NULL);
CREATE TABLE sources (
 id TEXT PRIMARY KEY, label TEXT NOT NULL, revision INTEGER NOT NULL DEFAULT 0,
 snapshot TEXT NOT NULL DEFAULT '{"owners":[]}', published_at TEXT
);
CREATE TABLE credentials (
 id TEXT PRIMARY KEY, hash TEXT NOT NULL UNIQUE, role TEXT NOT NULL CHECK(role IN ('owner','publisher','reader')),
 label TEXT NOT NULL, source_id TEXT REFERENCES sources(id), created_at TEXT NOT NULL
);

-- Device trust is separate from catalogue reader/publisher permissions.
CREATE TABLE IF NOT EXISTS device_links (
 id TEXT PRIMARY KEY, host_peer TEXT NOT NULL, host_name TEXT NOT NULL,
 host_hash TEXT NOT NULL UNIQUE, guest_peer TEXT, guest_name TEXT, guest_hash TEXT UNIQUE,
 invite_hash TEXT UNIQUE, invite_expires TEXT NOT NULL,
 address TEXT NOT NULL DEFAULT '', port INTEGER NOT NULL DEFAULT 0,
 host_seen TEXT, guest_seen TEXT
);

CREATE TABLE transfer_offers (
 source_id TEXT PRIMARY KEY REFERENCES sources(id) ON DELETE CASCADE,
 revision INTEGER NOT NULL DEFAULT 0, enabled INTEGER NOT NULL DEFAULT 0,
 label TEXT NOT NULL, peer_id TEXT NOT NULL, items TEXT NOT NULL DEFAULT '[]', updated_at TEXT NOT NULL
);
CREATE TABLE transfer_grants (
 reader_id TEXT NOT NULL REFERENCES credentials(id) ON DELETE CASCADE,
 source_id TEXT NOT NULL REFERENCES sources(id) ON DELETE CASCADE,
 PRIMARY KEY(reader_id,source_id)
);
CREATE TABLE transfer_orders (
 id TEXT PRIMARY KEY, source_id TEXT NOT NULL REFERENCES sources(id) ON DELETE CASCADE,
 reader_id TEXT NOT NULL,
 host_peer TEXT NOT NULL, guest_peer TEXT NOT NULL, recipient TEXT NOT NULL, items TEXT NOT NULL,
 state TEXT NOT NULL CHECK(state IN ('queued','active','completed','cancelled')),
 created_at TEXT NOT NULL, guest_seen TEXT, receipt TEXT, ended_at TEXT
);
CREATE UNIQUE INDEX one_active_transfer_per_source ON transfer_orders(source_id) WHERE state='active';
CREATE INDEX transfer_order_queue ON transfer_orders(source_id,state,created_at);
CREATE INDEX transfer_order_source_history ON transfer_orders(source_id,created_at);
CREATE INDEX transfer_order_reader_history ON transfer_orders(reader_id,created_at);
CREATE TABLE transfer_messages (
 sequence INTEGER PRIMARY KEY AUTOINCREMENT, order_id TEXT NOT NULL REFERENCES transfer_orders(id) ON DELETE CASCADE,
 sender TEXT NOT NULL, message_id TEXT NOT NULL, payload TEXT NOT NULL,
 UNIQUE(order_id,sender,message_id)
);

CREATE TABLE price_book (id INTEGER PRIMARY KEY CHECK(id=1), revision INTEGER NOT NULL DEFAULT 0, items TEXT NOT NULL DEFAULT '[]');
INSERT INTO price_book(id) VALUES(1);
ALTER TABLE transfer_orders ADD COLUMN prices TEXT NOT NULL DEFAULT '[]';
CREATE TABLE invoices (
 id TEXT PRIMARY KEY, reader_id TEXT NOT NULL, friend_label TEXT NOT NULL,
 created_at TEXT NOT NULL, lines TEXT NOT NULL, total INTEGER NOT NULL,
 request_ids TEXT NOT NULL, fingerprint TEXT NOT NULL, paid INTEGER NOT NULL DEFAULT 0,
 paid_at TEXT, revision INTEGER NOT NULL DEFAULT 1, note TEXT NOT NULL DEFAULT ''
);
CREATE TABLE invoice_requests (request_id TEXT PRIMARY KEY,
 source_id TEXT NOT NULL, invoice_id TEXT NOT NULL REFERENCES invoices(id));
CREATE INDEX invoice_reader ON invoices(reader_id,created_at);
CREATE TABLE listing_profiles (
 id TEXT PRIMARY KEY, source_id TEXT NOT NULL REFERENCES sources(id) ON DELETE CASCADE,
 peer_id TEXT NOT NULL, character_id TEXT NOT NULL, label TEXT NOT NULL, profile TEXT NOT NULL, updated_at TEXT NOT NULL
);
CREATE TABLE invoice_listings (
 id TEXT PRIMARY KEY, invoice_id TEXT NOT NULL REFERENCES invoices(id),
 profile_id TEXT NOT NULL, source_id TEXT NOT NULL, profile TEXT NOT NULL,
 amount INTEGER NOT NULL, state TEXT NOT NULL CHECK(state IN ('queued','active','created','attention','cancelled')),
 created_at TEXT NOT NULL, updated_at TEXT NOT NULL, detail TEXT NOT NULL DEFAULT '', claim_id TEXT
);

CREATE UNIQUE INDEX live_invoice_listing ON invoice_listings(invoice_id) WHERE state!='cancelled';

-- A publisher proves possession of an owner-authorized device-link credential.
-- Revoking the link removes the shared scope; reader invitations never grant it.
CREATE TABLE billing_devices (
 source_id TEXT PRIMARY KEY REFERENCES sources(id) ON DELETE CASCADE,
 link_id TEXT NOT NULL REFERENCES device_links(id) ON DELETE CASCADE,
 peer_id TEXT NOT NULL,
 UNIQUE(link_id, peer_id)
);

-- Existing readers retain their catalogue scope until their permissions change.
-- New readers are restricted; catalogue visibility follows granted items.
CREATE TABLE reader_visibility (
 reader_id TEXT PRIMARY KEY REFERENCES credentials(id) ON DELETE CASCADE,
 restricted INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE grant_items (
 reader_id TEXT NOT NULL, source_id TEXT NOT NULL, items TEXT NOT NULL,
 PRIMARY KEY(reader_id,source_id),
 FOREIGN KEY(reader_id,source_id) REFERENCES transfer_grants(reader_id,source_id) ON DELETE CASCADE
);

-- Advisory availability only. Stock reservations and claims remain authoritative.
CREATE TABLE IF NOT EXISTS supplier_status (
 source_id TEXT PRIMARY KEY REFERENCES sources(id) ON DELETE CASCADE,
 state TEXT NOT NULL CHECK(state IN ('ready','busy','disabled')),
 seen_at TEXT NOT NULL
);

-- Missing rows preserve existing request grants. Viewing never grants delivery control.
CREATE TABLE IF NOT EXISTS grant_modes (
 reader_id TEXT NOT NULL, source_id TEXT NOT NULL,
 can_request INTEGER NOT NULL CHECK(can_request IN (0,1)),
 PRIMARY KEY(reader_id,source_id),
 FOREIGN KEY(reader_id,source_id) REFERENCES transfer_grants(reader_id,source_id) ON DELETE CASCADE
);

-- Durable order control is independent of the transient delivery mailbox.
-- Stop intent alone never releases active stock or asserts that a client stopped.
CREATE TABLE IF NOT EXISTS transfer_control (
 order_id TEXT PRIMARY KEY REFERENCES transfer_orders(id) ON DELETE CASCADE,
 revision INTEGER NOT NULL DEFAULT 0, mutation_id TEXT,
 run_id TEXT, job_id TEXT, stop_requested_at TEXT, stop_requested_by TEXT,
 stop_payload TEXT, host_stopped_at TEXT, guest_stopped_at TEXT,
 progress_sequence INTEGER NOT NULL DEFAULT 0, progress_at TEXT,
 progress_receipt TEXT, progress_uncertain INTEGER NOT NULL DEFAULT 0,
 last_uncertain_progress TEXT, events TEXT NOT NULL DEFAULT '[]'
);
`;
