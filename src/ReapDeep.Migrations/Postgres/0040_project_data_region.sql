ALTER TABLE projects ADD COLUMN data_region TEXT NOT NULL DEFAULT 'eu' CHECK (data_region IN ('eu', 'us'));

CREATE OR REPLACE FUNCTION projects_data_region_immutable() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'data_region cannot be changed';
END;
$$;

CREATE TRIGGER projects_data_region_immutable
BEFORE UPDATE OF data_region ON projects
FOR EACH ROW WHEN (OLD.data_region IS DISTINCT FROM NEW.data_region)
EXECUTE FUNCTION projects_data_region_immutable();
