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
