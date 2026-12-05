ALTER TABLE destinations DROP CONSTRAINT destinations_type_check;

ALTER TABLE destinations
    ADD CONSTRAINT destinations_type_check
    CHECK (type IN ('webhook', 'kafka', 's3', 'clickhouse', 'bigquery'));

ALTER TABLE destinations
    ADD COLUMN persons_synced_at TIMESTAMPTZ NULL;

ALTER TABLE destination_exports
    ADD COLUMN manual BOOLEAN NOT NULL DEFAULT false;
