ALTER TABLE event_definitions ADD COLUMN description TEXT NOT NULL DEFAULT '';

ALTER TABLE property_definitions
    ADD COLUMN description TEXT NOT NULL DEFAULT '',
    ADD COLUMN observed_types TEXT[] NOT NULL DEFAULT '{}';

UPDATE property_definitions SET observed_types = ARRAY[property_type] WHERE property_type IS NOT NULL;

ALTER TABLE projects ADD COLUMN sensitive_data_scan BOOLEAN NOT NULL DEFAULT true;

CREATE TABLE sensitive_data_findings (
    id              BIGSERIAL    PRIMARY KEY,
    project_id      BIGINT       NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
    scope           TEXT         NOT NULL CHECK (scope IN ('event', 'person')),
    property        TEXT         NOT NULL,
    kind            TEXT         NOT NULL CHECK (kind IN ('email', 'phone', 'national_id', 'card')),
    example_event   TEXT         NOT NULL,
    hits            BIGINT       NOT NULL,
    first_seen_at   TIMESTAMPTZ  NOT NULL,
    last_seen_at    TIMESTAMPTZ  NOT NULL,
    UNIQUE (project_id, scope, property, kind)
);

CREATE INDEX sensitive_data_findings_project ON sensitive_data_findings (project_id, last_seen_at DESC);
