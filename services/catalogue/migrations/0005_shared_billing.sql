-- A publisher proves possession of an owner-authorized device-link credential.
-- Revoking the link removes the shared scope; reader invitations never grant it.
CREATE TABLE billing_devices (
 source_id TEXT PRIMARY KEY REFERENCES sources(id) ON DELETE CASCADE,
 link_id TEXT NOT NULL REFERENCES device_links(id) ON DELETE CASCADE,
 peer_id TEXT NOT NULL,
 UNIQUE(link_id, peer_id)
);
