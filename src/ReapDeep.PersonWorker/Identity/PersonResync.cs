using System.Globalization;

namespace ReapDeep.PersonWorker.Identity;

public static class PersonResync
{
    public static bool TryParseArgs(string[] args, out long? projectId)
    {
        projectId = null;
        if (args is not ["resync-persons", .. var rest]) return false;
        if (rest is ["--project", var id] && long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var p)) projectId = p;
        else if (rest.Length > 0) throw new ArgumentException("Usage: resync-persons [--project <id>]");
        return true;
    }

    public static async Task<int> RunAsync(string? connectionString, long? projectId)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("ConnectionStrings__Postgres is not set");
            return 1;
        }
        var (persons, distinctIds) = await PersonResyncRepository.QueueAsync(connectionString, projectId);
        var scope = projectId is { } id ? $"project {id}" : "all projects";
        Console.WriteLine($"Queued {persons} persons and {distinctIds} distinct ids of {scope} for StarRocks; the running person worker publishes them");
        return 0;
    }
}
