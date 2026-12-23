using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using SplRedline.Core.Workflow;

namespace SplRedline.Core.Evidence;

public sealed class EvidenceStore(string connectionString)
{
    public async Task<EvidenceDocument> GetAsync(int labelVersionId, string userId, CancellationToken ct = default)
    {
        await using var db = new SqlConnection(connectionString);
        try
        {
            using var grid = await db.QueryMultipleAsync(new CommandDefinition(
                "dbo.usp_EvidenceBundle_Get",
                new { LabelVersionId = labelVersionId, UserId = userId },
                commandType: CommandType.StoredProcedure,
                cancellationToken: ct));
            var snapshot = new EvidenceSnapshot(
                await grid.ReadSingleAsync<EvidenceHeaderRow>(),
                (await grid.ReadAsync<EvidenceSectionRow>()).ToArray(),
                (await grid.ReadAsync<EvidenceSectionRow>()).ToArray(),
                (await grid.ReadAsync<EvidenceSignatureRow>()).ToArray(),
                (await grid.ReadAsync<EvidenceTransitionRow>()).ToArray(),
                (await grid.ReadAsync<EvidenceAuditRow>()).ToArray());
            return EvidenceDocumentFactory.Create(snapshot);
        }
        catch (SqlException ex) when (WorkflowException.IsRule(ex))
        {
            throw WorkflowException.FromRule(ex);
        }
    }
}
