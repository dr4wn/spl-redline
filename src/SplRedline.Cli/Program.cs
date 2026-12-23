using System.Data;
using Dapper;
using SplRedline.Core.Database;
using SplRedline.Core.Import;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using SplRedline.Core.Auth;
using SplRedline.Core.Evidence;
using SplRedline.Core.Simulation;

const string usage = """
    usage:
      spl-redline migrate                 needs SPLREDLINE_ADMIN_CS, optional SPLREDLINE_APP_LOGIN + SPLREDLINE_APP_PASSWORD
      spl-redline import <setid>          needs SPLREDLINE_APP_CS
      spl-redline import-dataset <name|all>
                                          imports every product in reference/datasets.json, needs SPLREDLINE_APP_CS
      spl-redline simulate <name|all> [--seed N] [--cycles N] [--parallel N]
                                          synthetic users run synthetic changes through the workflow, needs SPLREDLINE_APP_CS
      spl-redline versions <setid>        needs SPLREDLINE_APP_CS
      spl-redline evidence verify <bundle.zip>
                                          verifies an evidence bundle offline; no database or network needed
      spl-redline user add <name> <display name> [role ...]
                                          password from stdin, needs SPLREDLINE_APP_CS
      spl-redline user grant <name> <role>
      spl-redline user revoke <name> <role>
    roles: Author, Reviewer, QAApprover, Admin
    """;

static string Env(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : throw new InvalidOperationException($"{name} is not set.");

static HttpClient DailyMedHttp()
{
    var http = new HttpClient { BaseAddress = new Uri(DailyMedClient.BaseUrl), Timeout = TimeSpan.FromMinutes(2) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("spl-redline/0.1");
    return http;
}

// reference/datasets.json ships beside the binary
static List<(string Drug, Guid SetId)> Dataset(string name)
{
    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "reference", "datasets.json")));
    var sets = doc.RootElement.EnumerateObject().Where(p => !p.Name.StartsWith('_') && (name == "all" || p.Name == name)).ToList();
    if (sets.Count == 0)
        throw new ArgumentException($"No dataset {name}. Known: all, {string.Join(", ", doc.RootElement.EnumerateObject().Select(p => p.Name).Where(n => !n.StartsWith('_')))}.");
    return [.. sets.SelectMany(p => p.Value.EnumerateArray())
        .Select(e => (e.GetProperty("drug").GetString()!, e.GetProperty("setId").GetGuid()))];
}

static int Flag(string[] args, string name, int fallback)
{
    var i = Array.IndexOf(args, name);
    if (i < 0) return fallback;
    return i + 1 < args.Length && int.TryParse(args[i + 1], out var v) && v > 0 ? v : throw new ArgumentException($"{name} needs a positive number.");
}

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
            using var http = DailyMedHttp();
            var importer = new LabelImporter(new DailyMedClient(http), Env("SPLREDLINE_APP_CS"));
            var r = await importer.ImportAsync(SetIdArg(args), "system:cli-import");
            Console.WriteLine($"job {r.ImportJobId}: imported {r.ImportedVersions.Count} [{string.Join(", ", r.ImportedVersions)}], already present {r.SkippedVersions.Count}");
            return 0;
        }

        case "import-dataset" when args.Length == 2:
        {
            using var http = DailyMedHttp();
            var importer = new LabelImporter(new DailyMedClient(http), Env("SPLREDLINE_APP_CS"));
            var failed = 0;
            foreach (var (drug, setId) in Dataset(args[1]))
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var r = await importer.ImportAsync(setId, "system:cli-import");
                    Console.WriteLine($"{drug}: imported {r.ImportedVersions.Count}, already present {r.SkippedVersions.Count} ({clock.Elapsed.TotalSeconds:0.0}s)");
                }
                // one bad label should not stop the rest; the import job row records the error
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or InvalidDataException or FormatException or SqlException)
                {
                    failed++;
                    Console.Error.WriteLine($"{drug}: failed: {ex.Message}");
                }
            }
            return failed == 0 ? 0 : 1;
        }

        case "simulate" when args.Length >= 2:
        {
            var s = new ServiceCollection();
            s.AddLogging();
            s.AddSplRedlineIdentity(Env("SPLREDLINE_APP_CS"));
            await using var sp = s.BuildServiceProvider();
            await using var scope = sp.CreateAsyncScope();
            var options = new SimulationOptions(Seed: Flag(args, "--seed", 7), CyclesPerProduct: Flag(args, "--cycles", 4),
                Parallelism: Flag(args, "--parallel", 8));
            var sim = new WorkflowSimulator(Env("SPLREDLINE_APP_CS"), scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>());
            var r = await sim.RunAsync([.. Dataset(args[1]).Select(d => d.SetId)], options);
            Console.WriteLine($"""
                {r.Products} products, {r.Changes} synthetic changes, {r.Actions} workflow actions in {r.Elapsed.TotalSeconds:0.0}s ({r.Actions / r.Elapsed.TotalSeconds:0} actions/s, {options.Parallelism} in parallel)
                sent back {r.SendBacks}, rejected {r.Rejected}, made Effective {r.MadeEffective}, left open {r.LeftOpen}
                rule probes refused as expected: {r.RefusedAsExpected}, allowed when they should not be: {r.Unexpected.Count}
                deadlock victims retried: {r.DeadlockRetries}
                """);
            foreach (var u in r.Unexpected) Console.Error.WriteLine($"unexpected: {u}");
            return r.Unexpected.Count == 0 ? 0 : 1;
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

        case "evidence" when args is ["evidence", "verify", var path]:
        {
            var result = EvidenceArchive.Verify(path);
            foreach (var check in result.Checks) Console.WriteLine($"PASS: {check}");
            foreach (var error in result.Errors) Console.Error.WriteLine($"FAIL: {error}");
            Console.WriteLine($"LIMIT: {EvidenceFormat.VerificationScope}");
            if (result.Success && result.Document is { } document)
                Console.WriteLine($"Verified change {document.Change.ChangeRequestId}, label version {document.Change.LabelVersionId}, SHA-256 {document.Target.CalculatedContentHash}.");
            return result.Success ? 0 : 1;
        }

        case "user" when args.Length >= 3:
            return await UserCommand(args[1..]);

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

static async Task<int> UserCommand(string[] a)
{
    var s = new ServiceCollection();
    s.AddLogging();
    s.AddSplRedlineIdentity(Env("SPLREDLINE_APP_CS"));
    await using var sp = s.BuildServiceProvider();
    await using var scope = sp.CreateAsyncScope();
    var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

    IdentityResult result;
    switch (a[0])
    {
        case "add" when a.Length >= 3:
        {
            // check roles first so a typo does not leave a user with no roles
            if (a[3..].FirstOrDefault(r => !Roles.All.Contains(r)) is { } bad)
                throw new ArgumentException($"Unknown role {bad}.");
            var user = new AppUser { UserName = a[1], DisplayName = a[2] };
            result = await users.CreateAsync(user, ReadPassword());
            foreach (var role in a[3..])
                if (result.Succeeded)
                    result = await users.AddToRoleAsync(user, role);
            break;
        }
        case "grant" or "revoke" when a.Length == 3:
        {
            var user = await users.FindByNameAsync(a[1]) ?? throw new ArgumentException($"No active user {a[1]}.");
            result = a[0] == "grant" ? await users.AddToRoleAsync(user, a[2]) : await users.RemoveFromRoleAsync(user, a[2]);
            break;
        }
        default:
            throw new ArgumentException("Unknown user command.");
    }

    if (!result.Succeeded)
        throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
    Console.WriteLine("ok");
    return 0;
}

// piped input for scripts, no echo at a terminal
static string ReadPassword()
{
    if (Console.IsInputRedirected)
        return Console.ReadLine() ?? "";
    Console.Error.Write("password: ");
    var pw = new System.Text.StringBuilder();
    for (var k = Console.ReadKey(intercept: true); k.Key != ConsoleKey.Enter; k = Console.ReadKey(intercept: true))
        if (k.Key == ConsoleKey.Backspace) { if (pw.Length > 0) pw.Length--; }
        else if (!char.IsControl(k.KeyChar)) pw.Append(k.KeyChar);
    Console.Error.WriteLine();
    return pw.ToString();
}
