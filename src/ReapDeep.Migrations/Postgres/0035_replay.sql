ALTER TABLE projects
    ADD COLUMN replay_enabled BOOLEAN NOT NULL DEFAULT false,
    ADD COLUMN replay_sample_rate INT NOT NULL DEFAULT 100
        CHECK (replay_sample_rate BETWEEN 0 AND 100);

CREATE TABLE replay_sessions (
    project_id   BIGINT      NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    session_id   TEXT        NOT NULL CHECK (octet_length(session_id) BETWEEN 1 AND 200),
    distinct_id  TEXT        NOT NULL CHECK (octet_length(distinct_id) BETWEEN 1 AND 200),
    started_at   TIMESTAMPTZ NOT NULL,
    ended_at     TIMESTAMPTZ NOT NULL,
    chunk_count  INT         NOT NULL DEFAULT 0 CHECK (chunk_count >= 0),
    size_bytes   BIGINT      NOT NULL DEFAULT 0 CHECK (size_bytes >= 0),
    created_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
    deleted_at   TIMESTAMPTZ,
    PRIMARY KEY (project_id, session_id)
);

CREATE INDEX replay_sessions_project_started
    ON replay_sessions (project_id, started_at DESC)
    WHERE deleted_at IS NULL;

CREATE INDEX replay_sessions_project_distinct
    ON replay_sessions (project_id, distinct_id);

CREATE TABLE replay_chunks (
    project_id      BIGINT      NOT NULL,
    session_id      TEXT        NOT NULL,
    window_id       TEXT        NOT NULL CHECK (octet_length(window_id) BETWEEN 1 AND 64),
    seq             INT         NOT NULL CHECK (seq >= 0),
    size_bytes      INT         NOT NULL CHECK (size_bytes >= 0),
    first_timestamp BIGINT      NOT NULL,
    last_timestamp  BIGINT      NOT NULL,
    encoding        TEXT        NOT NULL CHECK (encoding IN ('gzip', 'none')),
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (project_id, session_id, window_id, seq),
    FOREIGN KEY (project_id, session_id)
        REFERENCES replay_sessions(project_id, session_id)
        ON DELETE CASCADE
);
