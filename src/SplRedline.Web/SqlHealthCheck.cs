using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace SplRedline.Web;

// SELECT 1 needs no table rights, so it works under the EXECUTE-only app login
public sealed class SqlHealthCheck(string connectionString) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            await using var db = new SqlConnection(connectionString);
            await db.OpenAsync(ct);
            await using var cmd = new SqlCommand("SELECT 1", db) { CommandTimeout = 5 };
            await cmd.ExecuteScalarAsync(ct);
            return HealthCheckResult.Healthy();
        }
        catch (SqlException ex)
        {
            return HealthCheckResult.Unhealthy("SQL Server unreachable", ex);
        }
    }
}
