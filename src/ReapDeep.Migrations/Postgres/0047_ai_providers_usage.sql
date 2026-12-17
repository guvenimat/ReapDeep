ALTER TABLE organization_ai ADD COLUMN provider TEXT NULL;

CREATE TABLE ai_usage_tasks (
    project_id            BIGINT  NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    day                   DATE    NOT NULL,
    task                  TEXT    NOT NULL,
    provider              TEXT    NOT NULL,
    model                 TEXT    NOT NULL,
    calls                 INT     NOT NULL DEFAULT 0,
    failed_calls          INT     NOT NULL DEFAULT 0,
    cache_hits            INT     NOT NULL DEFAULT 0,
    input_tokens          BIGINT  NOT NULL DEFAULT 0,
    cached_input_tokens   BIGINT  NOT NULL DEFAULT 0,
    output_tokens         BIGINT  NOT NULL DEFAULT 0,
    cost_micro_usd        BIGINT  NOT NULL DEFAULT 0,
    PRIMARY KEY (project_id, day, task, provider, model)
);
