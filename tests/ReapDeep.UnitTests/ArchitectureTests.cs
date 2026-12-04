using System.Text.RegularExpressions;

namespace ReapDeep.UnitTests;

public partial class ArchitectureTests
{
    static readonly string Root = FindRoot();

    static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ReapDeep.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }

    static readonly string[] DataAccessSuffixes = ["Repository.cs", "Store.cs", "Transaction.cs"];
    static readonly string[] SqlFolders = [Path.Combine("ReapDeep.Analytics", "Sql"), "ReapDeep.Migrations"];
    static readonly string[] StarRocksAccess = [Path.Combine("ReapDeep.QueryApi", "Infrastructure", "StarRocksClient.cs")];

    static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    [Fact]
    public void Sql_lives_only_in_repositories_stores_transactions_and_the_sql_builders()
    {
        var offenders = SourceFiles()
            .Where(f =>
            {
                var relative = Path.GetRelativePath(Path.Combine(Root, "src"), f);
                return !DataAccessSuffixes.Any(s => f.EndsWith(s, StringComparison.Ordinal))
                       && !SqlFolders.Any(d => relative.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                       && !StarRocksAccess.Contains(relative);
            })
            .Where(f => SqlPattern().IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(Root, f))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void The_sql_check_recognizes_statements_but_not_prose() =>
        Assert.Equal([true, true, true, true, false, false],
            new[] { "SELECT id FROM t", "INSERT INTO t VALUES (1)", "UPDATE t SET a = 1", "DELETE FROM t", "Select a project first", "an update to the settings" }
                .Select(s => SqlPattern().IsMatch(s)));

    [GeneratedRegex(@"\b(SELECT\s+[\w*(""]|INSERT\s+INTO\s|UPDATE\s+\w+\s+SET\s|DELETE\s+FROM\s)")]
    private static partial Regex SqlPattern();
}
