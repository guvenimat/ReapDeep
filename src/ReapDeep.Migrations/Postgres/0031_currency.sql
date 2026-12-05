ALTER TABLE projects ADD COLUMN base_currency TEXT NULL CHECK (base_currency IS NULL OR base_currency ~ '^[A-Z]{3}$');

CREATE TABLE currency_rates (
    project_id  BIGINT         NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    currency    TEXT           NOT NULL CHECK (currency ~ '^[A-Z]{3}$'),
    rate        NUMERIC(20, 10) NOT NULL CHECK (rate > 0),
    updated_at  TIMESTAMPTZ    NOT NULL DEFAULT now(),
    PRIMARY KEY (project_id, currency)
);
