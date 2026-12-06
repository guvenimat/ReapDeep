ALTER TABLE projects ADD COLUMN retention_days INT NOT NULL DEFAULT 365 CHECK (retention_days IN (30, 90, 180, 365));

CREATE TABLE project_retention_runs (
    project_id     BIGINT PRIMARY KEY REFERENCES projects(id) ON DELETE CASCADE,
    deleted_before DATE NOT NULL,
    ran_at         TIMESTAMPTZ NOT NULL,
    last_error     TEXT
);
