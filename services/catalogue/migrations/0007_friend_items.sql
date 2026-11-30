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
