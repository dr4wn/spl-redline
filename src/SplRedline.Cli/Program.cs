using System.Data;
using Dapper;
using SplRedline.Core.Database;
using SplRedline.Core.Import;
using Microsoft.Data.SqlClient;

const string usage = """
    usage:
      spl-redline migrate                 needs SPLREDLINE_ADMIN_CS, optional SPLREDLINE_APP_LOGIN + SPLREDLINE_APP_PASSWORD
      spl-redline import <setid>          needs SPLREDLINE_APP_CS
      spl-redline versions <setid>        needs SPLREDLINE_APP_CS
    """;

static string Env(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : throw new InvalidOperationException($"{name} is not set.");

static Guid SetIdArg(string[] args) =>
    args.Length > 1 && Guid.TryParse(args[1], out var g) ? g : throw new ArgumentException("Expected a setid GUID.");

try
{
    switch (args.FirstOrDefault())
    {
        case "migrate":
            Migrator.Run(Env("SPLREDLINE_ADMIN_CS"),
                Environment.GetEnvironmentVariable("SPLREDLINE_APP_LOGIN"),
                Environment.GetEnvironmentVariable("SPLREDLINE_APP_PASSWORD"));
            return 0;

        case "import":
        {
            using var http = new HttpClient { BaseAddress = new Uri(DailyMedClient.BaseUrl), Timeout = TimeSpan.FromMinutes(2) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("spl-redline/0.1");
            var importer = new LabelImporter(new DailyMedClient(http), Env("SPLREDLINE_APP_CS"));
            var r = await importer.ImportAsync(SetIdArg(args), "system:cli-import");
            Console.WriteLine($"job {r.ImportJobId}: imported {r.ImportedVersions.Count} [{string.Join(", ", r.ImportedVersions)}], already present {r.SkippedVersions.Count}");
            return 0;
        }

        case "versions":
        {
            await using var db = new SqlConnection(Env("SPLREDLINE_APP_CS"));
            var rows = await db.QueryAsync("dbo.usp_LabelVersion_ListByProduct", new { SetId = SetIdArg(args) }, commandType: CommandType.StoredProcedure);
            Console.WriteLine($"{"spl",4}  {"status",-11} {"published",-10}  {"revision",-10}  {"sections",8}  sha256");
            foreach (var v in rows)
                Console.WriteLine($"{v.SplVersion,4}  {v.Status,-11} {v.PublishedDate:yyyy-MM-dd}  {v.EffectiveDate:yyyy-MM-dd}  {v.SectionCount,8}  {((string)v.ContentHash)[..16]}…");
            return 0;
        }

        default:
            Console.Error.WriteLine(usage);
            return 2;
    }
}
catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or SqlException or HttpRequestException)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}
