-- Missing rows preserve existing request grants. Viewing never grants delivery control.
CREATE TABLE IF NOT EXISTS grant_modes (
 reader_id TEXT NOT NULL, source_id TEXT NOT NULL,
 can_request INTEGER NOT NULL CHECK(can_request IN (0,1)),
 PRIMARY KEY(reader_id,source_id),
 FOREIGN KEY(reader_id,source_id) REFERENCES transfer_grants(reader_id,source_id) ON DELETE CASCADE
);
