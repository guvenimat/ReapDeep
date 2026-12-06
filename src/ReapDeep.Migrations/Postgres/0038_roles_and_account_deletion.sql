ALTER TABLE organization_members DROP CONSTRAINT organization_members_role_check;

UPDATE organization_members SET role = 'editor' WHERE role = 'member';

ALTER TABLE organization_members
    ADD CONSTRAINT organization_members_role_check
    CHECK (role IN ('owner', 'admin', 'editor', 'viewer'));

ALTER TABLE organization_members
    ADD COLUMN all_projects BOOLEAN NOT NULL DEFAULT true;

ALTER TABLE organization_members
    ADD CONSTRAINT organization_members_owner_admin_all_projects
    CHECK (role NOT IN ('owner', 'admin') OR all_projects);

CREATE TABLE member_projects (
    organization_id BIGINT NOT NULL,
    user_id         BIGINT NOT NULL,
    project_id      BIGINT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    PRIMARY KEY (user_id, project_id),
    CONSTRAINT member_projects_membership_fkey
        FOREIGN KEY (organization_id, user_id)
        REFERENCES organization_members(organization_id, user_id)
        ON DELETE CASCADE
);

CREATE INDEX member_projects_project_id ON member_projects (project_id);
CREATE INDEX member_projects_membership ON member_projects (organization_id, user_id);

ALTER TABLE projects
    ADD CONSTRAINT projects_organization_id_id_key UNIQUE (organization_id, id);

ALTER TABLE member_projects
    ADD CONSTRAINT member_projects_project_org_fkey
    FOREIGN KEY (organization_id, project_id)
    REFERENCES projects(organization_id, id)
    ON DELETE CASCADE;

ALTER TABLE api_keys
    DROP CONSTRAINT api_keys_created_by_fkey;

ALTER TABLE api_keys
    ADD CONSTRAINT api_keys_created_by_fkey
    FOREIGN KEY (created_by) REFERENCES users(id) ON DELETE SET NULL;

ALTER TABLE deletion_requests
    DROP CONSTRAINT deletion_requests_requested_by_fkey;

ALTER TABLE deletion_requests
    ADD CONSTRAINT deletion_requests_requested_by_fkey
    FOREIGN KEY (requested_by) REFERENCES users(id) ON DELETE SET NULL;
