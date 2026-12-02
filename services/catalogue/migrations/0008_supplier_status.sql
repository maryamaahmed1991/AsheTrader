-- Advisory availability only. Stock reservations and claims remain authoritative.
CREATE TABLE IF NOT EXISTS supplier_status (
 source_id TEXT PRIMARY KEY REFERENCES sources(id) ON DELETE CASCADE,
 state TEXT NOT NULL CHECK(state IN ('ready','busy','disabled')),
 seen_at TEXT NOT NULL
);
