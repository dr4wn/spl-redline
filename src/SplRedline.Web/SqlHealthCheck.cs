using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace SplRedline.Web;

// Exercise a required procedure so readiness covers migrations and the execute-only runtime grant, not just TCP login.
public sealed class SqlHealthCheck(string connectionString) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            await using var db = new SqlConnection(connectionString);
            await db.OpenAsync(ct);
            await using var cmd = new SqlCommand("dbo.usp_Product_List", db)
            {
                CommandType = System.Data.CommandType.StoredProcedure,
                CommandTimeout = 5,
            };
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            return HealthCheckResult.Healthy();
        }
        catch (SqlException ex)
        {
            return HealthCheckResult.Unhealthy("SQL readiness check failed", ex);
        }
    }
}
