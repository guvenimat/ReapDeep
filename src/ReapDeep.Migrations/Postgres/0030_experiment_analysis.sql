ALTER TABLE experiments ADD COLUMN analysis JSONB NOT NULL DEFAULT '{}'::jsonb CHECK (jsonb_typeof(analysis) = 'object');
