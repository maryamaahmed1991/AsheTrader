-- The original store retains its tables, URLs and credentials. Hosted stores use
-- isolated table namespaces in this same D1 database; only the root owner hosts.
CREATE TABLE hosted_stores (
 id TEXT PRIMARY KEY, label TEXT NOT NULL, name TEXT NOT NULL DEFAULT '',
 state TEXT NOT NULL CHECK(state IN ('invited','active','suspended','revoked')),
 invite_hash TEXT NOT NULL UNIQUE, expires_at TEXT NOT NULL, created_at TEXT NOT NULL,
 redeemed_at TEXT, owner_hash TEXT, publisher_hash TEXT,
 max_publishers INTEGER NOT NULL DEFAULT 2 CHECK(max_publishers BETWEEN 1 AND 8),
 max_readers INTEGER NOT NULL DEFAULT 10 CHECK(max_readers BETWEEN 1 AND 100),
 max_queued INTEGER NOT NULL DEFAULT 5 CHECK(max_queued BETWEEN 1 AND 20),
 daily_requests INTEGER NOT NULL DEFAULT 100000 CHECK(daily_requests BETWEEN 1000 AND 1000000),
 schema_version INTEGER NOT NULL DEFAULT 7
);
CREATE TABLE hosting_usage (
 store_id TEXT NOT NULL REFERENCES hosted_stores(id), day TEXT NOT NULL,
 requests INTEGER NOT NULL DEFAULT 0, rows_read INTEGER NOT NULL DEFAULT 0,
 rows_written INTEGER NOT NULL DEFAULT 0,
 PRIMARY KEY(store_id,day)
);
CREATE TRIGGER hosted_store_limit BEFORE INSERT ON hosted_stores
 WHEN (SELECT count(*) FROM hosted_stores WHERE state!='revoked')>=20
 BEGIN SELECT RAISE(ABORT,'Hosted store limit reached'); END;
