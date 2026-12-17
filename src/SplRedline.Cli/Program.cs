using System.Data;
using Dapper;
using SplRedline.Core.Database;
using SplRedline.Core.Import;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using SplRedline.Core.Auth;

const string usage = """
    usage:
      spl-redline migrate                 needs SPLREDLINE_ADMIN_CS, optional SPLREDLINE_APP_LOGIN + SPLREDLINE_APP_PASSWORD
      spl-redline import <setid>          needs SPLREDLINE_APP_CS
      spl-redline versions <setid>        needs SPLREDLINE_APP_CS
      spl-redline user add <name> <display name> [role ...]
                                          password from stdin, needs SPLREDLINE_APP_CS
      spl-redline user grant <name> <role>
      spl-redline user revoke <name> <role>
    roles: Author, Reviewer, QAApprover, Admin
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
