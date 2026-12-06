ALTER TABLE scim_users DROP COLUMN active;
ALTER TABLE scim_users ADD COLUMN all_projects BOOLEAN NOT NULL DEFAULT true;
ALTER TABLE scim_users ADD COLUMN project_ids BIGINT[] NOT NULL DEFAULT '{}';
