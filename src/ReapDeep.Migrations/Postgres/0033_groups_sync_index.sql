CREATE INDEX groups_unsynced ON groups (updated_at) WHERE synced_at IS NULL OR synced_at < updated_at;
