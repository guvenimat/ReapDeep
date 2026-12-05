CREATE TABLE group_types (
    project_id BIGINT      NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    name       VARCHAR(40) NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    deleted_at TIMESTAMPTZ NULL,
    PRIMARY KEY (project_id, name)
);

CREATE TABLE groups (
    project_id     BIGINT       NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    group_type     VARCHAR(40)  NOT NULL,
    group_key      VARCHAR(200) NOT NULL,
    properties     JSONB        NOT NULL DEFAULT '{}',
    property_times JSONB        NOT NULL DEFAULT '{}',
    created_at     TIMESTAMPTZ  NOT NULL DEFAULT now(),
    updated_at     TIMESTAMPTZ  NOT NULL DEFAULT now(),
    last_seen_at   TIMESTAMPTZ  NOT NULL DEFAULT now(),
    synced_at      TIMESTAMPTZ  NULL,
    PRIMARY KEY (project_id, group_type, group_key),
    FOREIGN KEY (project_id, group_type) REFERENCES group_types(project_id, name) ON DELETE CASCADE
);

CREATE INDEX groups_updated ON groups (project_id, updated_at);
CREATE INDEX groups_last_seen ON groups (project_id, last_seen_at);

CREATE TABLE group_deletions (
    id           BIGSERIAL    PRIMARY KEY,
    project_id   BIGINT       NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    group_type   VARCHAR(40)  NOT NULL,
    group_key    VARCHAR(200) NULL,
    created_at   TIMESTAMPTZ  NOT NULL DEFAULT now(),
    processed_at TIMESTAMPTZ  NULL
);

CREATE INDEX group_deletions_pending ON group_deletions (created_at) WHERE processed_at IS NULL;
