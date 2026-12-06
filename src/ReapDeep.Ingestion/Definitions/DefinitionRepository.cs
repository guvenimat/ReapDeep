using Dapper;
using Npgsql;

namespace ReapDeep.Ingestion.Definitions;

public sealed class DefinitionRepository(NpgsqlDataSource db, GroupsOptions options)
{
    public async Task WriteAsync(List<Definition> batch, IReadOnlyList<GroupSighting> groups)
    {
        var now = DateTime.UtcNow;
        var events = batch.Where(d => d.Key.Scope == DefinitionScope.Event).ToList();
        var properties = batch.Where(d => d.Key.Scope is DefinitionScope.EventProperty or DefinitionScope.PersonProperty).ToList();
        var groupTypes = batch.Where(d => d.Key.Scope == DefinitionScope.GroupType).ToList();

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        if (events.Count > 0)
            await conn.ExecuteAsync("""
                INSERT INTO event_definitions (project_id, name, first_seen_at, last_seen_at)
                SELECT p, n, @Now, @Now FROM unnest(@ProjectIds, @Names) AS u(p, n)
                WHERE EXISTS (SELECT 1 FROM projects WHERE id = u.p)
                ON CONFLICT (project_id, name) DO UPDATE SET last_seen_at = GREATEST(event_definitions.last_seen_at, EXCLUDED.last_seen_at)
                """, new
            {
                Now = now,
                ProjectIds = events.Select(e => e.Key.ProjectId).ToArray(),
                Names = events.Select(e => e.Key.Name).ToArray(),
            }, tx);

        if (properties.Count > 0)
        {
            var grouped = properties.GroupBy(p => (p.Key.ProjectId, p.Key.Scope, p.Key.Name))
                .Select(g => new
                {
                    ProjectId = g.Key.ProjectId,
                    Scope = g.Key.Scope == DefinitionScope.PersonProperty ? "person" : "event",
                    Name = g.Key.Name,
                    Types = string.Join(',', g.Select(p => p.Type).Where(t => t is not null).Distinct(StringComparer.Ordinal)),
                    Column = g.Select(p => p.Column).FirstOrDefault(c => c is not null),
                }).ToList();
            await conn.ExecuteAsync("""
                INSERT INTO property_definitions (project_id, scope, name, property_type, column_name, observed_types, last_seen_at)
                SELECT p, s, n, NULLIF(split_part(ty, ',', 1), ''), c,
                       CASE WHEN ty = '' THEN '{}'::text[] ELSE string_to_array(ty, ',') END, @Now
                FROM unnest(@ProjectIds, @Scopes, @Names, @Types, @Columns) AS u(p, s, n, ty, c)
                WHERE EXISTS (SELECT 1 FROM projects WHERE id = u.p)
                ON CONFLICT (project_id, scope, name) DO UPDATE SET
                    last_seen_at = GREATEST(property_definitions.last_seen_at, EXCLUDED.last_seen_at),
                    property_type = COALESCE(property_definitions.property_type, EXCLUDED.property_type),
                    column_name = COALESCE(property_definitions.column_name, EXCLUDED.column_name),
                    observed_types = CASE
                        WHEN cardinality(EXCLUDED.observed_types) = 0 THEN property_definitions.observed_types
                        ELSE (SELECT COALESCE(array_agg(DISTINCT t), '{}'::text[])
                              FROM unnest(property_definitions.observed_types || EXCLUDED.observed_types) AS u(t))
                    END
                """, new
            {
                Now = now,
                ProjectIds = grouped.Select(p => p.ProjectId).ToArray(),
                Scopes = grouped.Select(p => p.Scope).ToArray(),
                Names = grouped.Select(p => p.Name).ToArray(),
                Types = grouped.Select(p => p.Types).ToArray(),
                Columns = grouped.Select(p => p.Column).ToArray(),
            }, tx);
        }

        var groupProjects = groupTypes.Select(d => d.Key.ProjectId)
            .Concat(groups.Select(g => g.ProjectId)).Distinct().Order().ToList();
        foreach (var projectId in groupProjects)
            await conn.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@Key, 0))",
                new { Key = $"group-types:{projectId}" }, tx);

        if (groupTypes.Count > 0)
        {
            await conn.ExecuteAsync("""
                WITH candidates AS (
                    SELECT DISTINCT u.p, u.n
                    FROM unnest(@ProjectIds, @Names) AS u(p, n)
                    WHERE NOT EXISTS (
                        SELECT 1 FROM group_types gt WHERE gt.project_id = u.p AND gt.name = u.n)
                ), ranked AS (
                    SELECT p, n, row_number() OVER (PARTITION BY p ORDER BY n) AS rn FROM candidates
                )
                INSERT INTO group_types (project_id, name)
                SELECT p, n FROM ranked
                WHERE (SELECT count(*) FROM group_types gt
                       WHERE gt.project_id = ranked.p AND gt.deleted_at IS NULL) + ranked.rn <= @MaxTypes
                ON CONFLICT (project_id, name) DO NOTHING
                """, new
            {
                ProjectIds = groupTypes.Select(d => d.Key.ProjectId).ToArray(),
                Names = groupTypes.Select(d => d.Key.Name).ToArray(),
                MaxTypes = options.MaxTypes,
            }, tx);
        }

        if (groups.Count > 0)
        {
            await conn.ExecuteAsync("""
                INSERT INTO groups (project_id, group_type, group_key, properties, property_times, created_at, updated_at, last_seen_at, synced_at)
                SELECT p, t, k, '{}'::jsonb, '{}'::jsonb, @Now, @Now, @Now, NULL
                FROM unnest(@ProjectIds, @Types, @Keys) AS u(p, t, k)
                JOIN group_types gt ON gt.project_id = u.p AND gt.name = u.t AND gt.deleted_at IS NULL
                ON CONFLICT (project_id, group_type, group_key) DO UPDATE
                  SET last_seen_at = EXCLUDED.last_seen_at
                  WHERE groups.last_seen_at < @Cutoff
                """, new
            {
                ProjectIds = groups.Select(g => g.ProjectId).ToArray(),
                Types = groups.Select(g => g.GroupType).ToArray(),
                Keys = groups.Select(g => g.GroupKey).ToArray(),
                Now = now,
                Cutoff = now.AddHours(-1),
            }, tx);
        }

        await tx.CommitAsync();
    }
}
