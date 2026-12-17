using Dapper;
using DbUp;
using Microsoft.Data.SqlClient;

namespace SplRedline.Core.Database;

public static class Migrator
{
    public const string AppRole = "app_executor";

    // needs an admin connection; the app login it creates can only EXECUTE procs
    public static void Run(string adminConnectionString, string? appLogin = null, string? appPassword = null)
    {
        EnsureDatabase.For.SqlDatabase(adminConnectionString);

        var result = DeployChanges.To.SqlDatabase(adminConnectionString)
            .WithScriptsEmbeddedInAssembly(typeof(Migrator).Assembly, name => name.Contains(".Sql."))
            .WithTransactionPerScript()
            .LogToConsole()
            .Build()
            .PerformUpgrade();
        if (!result.Successful)
            throw new InvalidOperationException($"Migration failed in {result.ErrorScript?.Name}.", result.Error);

        if (appLogin is not null && appPassword is not null)
            EnsureAppLogin(adminConnectionString, appLogin, appPassword);
    }

    static void EnsureAppLogin(string adminConnectionString, string login, string password)
    {
        // QUOTENAME returns null past 128 chars, which would silently build an empty statement
        if (login.Length is 0 or > 128 || password.Length is 0 or > 128)
            throw new ArgumentException("App login and password must be 1-128 characters.");
        if (string.Equals(login, AppRole, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"App login can't be named {AppRole}, that is the role name.");

        using var db = new SqlConnection(adminConnectionString);
        db.Execute("""
            DECLARE @sql nvarchar(max) =
                CASE WHEN SUSER_ID(@login) IS NULL THEN N'CREATE LOGIN ' ELSE N'ALTER LOGIN ' END
                + QUOTENAME(@login) + N' WITH PASSWORD = ' + QUOTENAME(@password, '''') + N', CHECK_POLICY = ON;';
            EXEC (@sql);

            IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = @login AND type IN ('S', 'U', 'E'))
            BEGIN
                SET @sql = N'CREATE USER ' + QUOTENAME(@login) + N' FOR LOGIN ' + QUOTENAME(@login) + N';';
                EXEC (@sql);
            END

            IF IS_ROLEMEMBER(@role, @login) = 0
            BEGIN
                SET @sql = N'ALTER ROLE ' + QUOTENAME(@role) + N' ADD MEMBER ' + QUOTENAME(@login) + N';';
                EXEC (@sql);
            END
            """, new { login, password, role = AppRole });
    }
}
