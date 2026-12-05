CREATE TABLE destinations (
    id                  BIGSERIAL    PRIMARY KEY,
    project_id          BIGINT       NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    name                TEXT         NOT NULL,
    type                TEXT         NOT NULL CHECK (type IN ('webhook', 'kafka', 's3')),
    status              TEXT         NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'paused', 'failing')),
    config              JSONB        NOT NULL CHECK (jsonb_typeof(config) = 'object'),
    secret_ciphertext   TEXT,
    event_names         TEXT[],
    last_error          TEXT,
    last_error_at       TIMESTAMPTZ,
    last_delivered_at   TIMESTAMPTZ,
    delivered_events    BIGINT       NOT NULL DEFAULT 0 CHECK (delivered_events >= 0),
    failing_since       TIMESTAMPTZ,
    test_requested_at   TIMESTAMPTZ,
    last_test_result    TEXT,
    last_test_at        TIMESTAMPTZ,
    created_by          BIGINT       REFERENCES users(id) ON DELETE SET NULL,
    created_at          TIMESTAMPTZ  NOT NULL DEFAULT now(),
    updated_at          TIMESTAMPTZ  NOT NULL DEFAULT now(),
    CHECK (event_names IS NULL OR cardinality(event_names) BETWEEN 1 AND 50)
);

CREATE INDEX destinations_project ON destinations (project_id, created_at DESC);
CREATE INDEX destinations_active ON destinations (status) WHERE status IN ('active', 'failing');

CREATE TABLE destination_exports (
    destination_id  BIGINT      NOT NULL REFERENCES destinations(id) ON DELETE CASCADE,
    day             DATE        NOT NULL,
    status          TEXT        NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'running', 'done', 'failed')),
    rows            BIGINT      NOT NULL DEFAULT 0 CHECK (rows >= 0),
    bytes           BIGINT      NOT NULL DEFAULT 0 CHECK (bytes >= 0),
    object_key      TEXT,
    attempts        INT         NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    error           TEXT,
    started_at      TIMESTAMPTZ,
    finished_at     TIMESTAMPTZ,
    lease_until     TIMESTAMPTZ,
    next_attempt_at TIMESTAMPTZ,
    PRIMARY KEY (destination_id, day)
);

CREATE INDEX destination_exports_due ON destination_exports (status, next_attempt_at)
    WHERE status IN ('pending', 'failed');
