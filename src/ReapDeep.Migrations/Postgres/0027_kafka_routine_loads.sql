CREATE TABLE kafka_routine_loads (
    job            TEXT        PRIMARY KEY,
    settings_hash  TEXT        NOT NULL,
    updated_at     TIMESTAMPTZ NOT NULL DEFAULT now()
);
