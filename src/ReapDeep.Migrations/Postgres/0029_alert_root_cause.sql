ALTER TABLE alerts ADD COLUMN root_cause_dimensions JSONB NOT NULL DEFAULT '[]'::jsonb;

CREATE TABLE alert_root_causes (
    alert_event_id BIGINT PRIMARY KEY REFERENCES alert_events(id) ON DELETE CASCADE,
    project_id     BIGINT NOT NULL,
    status         TEXT NOT NULL CHECK (status IN ('ready', 'unsupported', 'failed')),
    result         JSONB,
    error          TEXT,
    created_at     TIMESTAMPTZ NOT NULL DEFAULT now()
);
