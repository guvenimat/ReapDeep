using System.Globalization;

namespace ReapDeep.Destinations;

public static class BigQuerySqlStore
{
    public static string DeleteEvents(BigQueryConfig config, string table) =>
        $"DELETE FROM {BigQueryTables.TableRef(config.ProjectId, config.Dataset, table)} WHERE project_id = @p AND DATE(timestamp) = @d";

    public static string InsertEvents(BigQueryConfig config, string target, string staging) =>
        $"INSERT INTO {BigQueryTables.TableRef(config.ProjectId, config.Dataset, target)} SELECT * FROM {BigQueryTables.TableRef(config.ProjectId, config.Dataset, staging)}";

    public static string DeletePersons(BigQueryConfig config, string table) =>
        $"DELETE FROM {BigQueryTables.TableRef(config.ProjectId, config.Dataset, table)} WHERE project_id = @p";

    public static string InsertPersons(BigQueryConfig config, string target, string staging) =>
        $"INSERT INTO {BigQueryTables.TableRef(config.ProjectId, config.Dataset, target)} SELECT * FROM {BigQueryTables.TableRef(config.ProjectId, config.Dataset, staging)}";

    public static BigQueryQueryParameter Project(long projectId) =>
        new("p", new BigQueryParameterType("INT64"), new BigQueryParameterValue(projectId.ToString(CultureInfo.InvariantCulture)));

    public static List<BigQueryQueryParameter> DeleteEventsParameters(long projectId, DateOnly day) =>
    [
        Project(projectId),
        new("d", new BigQueryParameterType("DATE"), new BigQueryParameterValue(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))),
    ];
}
