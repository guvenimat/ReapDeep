ALTER TABLE sessions ADD COLUMN organization_id BIGINT REFERENCES organizations(id) ON DELETE CASCADE;

CREATE INDEX ON organization_sso_domains (organization_id);
