CREATE TABLE ingest_requests (
    project_id    BIGINT      NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    key           TEXT        NOT NULL CHECK (length(key) BETWEEN 1 AND 200),
    status        TEXT        NOT NULL CHECK (status IN ('pending', 'done')),
    accepted      INT,
    rejected      INT,
    duplicates    INT,
    created_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    completed_at  TIMESTAMPTZ,
    PRIMARY KEY (project_id, key)
);
CREATE INDEX ingest_requests_created ON ingest_requests (created_at);
