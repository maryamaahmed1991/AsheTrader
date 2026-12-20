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
