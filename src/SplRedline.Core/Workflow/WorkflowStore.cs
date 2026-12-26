using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using SplRedline.Core.Data;
using SplRedline.Core.Diff;
using SplRedline.Core.Spl;

namespace SplRedline.Core.Workflow;

public sealed record WorkflowHeader(int LabelVersionId, string Status, string CreatedBy, string CreatedByName,
    int? BasedOnVersionId, int? BasedOnSplVersion, bool RequiresReview, string CurrentHash, bool StoredHashMatches,
    string? ChangeTitle, string? Justification, bool IsSynthetic);

public sealed record SignatureRow(long SignatureId, string UserId, string UserDisplayName, string Meaning,
    string ContentHash, DateTime SignedUtc, bool MatchesContent);

public sealed record TransitionRow(string? FromStatus, string ToStatus, string UserId, string UserName, string? Reason, DateTime OccurredUtc);

public sealed record WorkflowInfo(WorkflowHeader Header, IReadOnlyList<SignatureRow> Signatures, IReadOnlyList<TransitionRow> Transitions);

public sealed record OpenChange(int LabelVersionId, string Title, string Product, string Author,
    DateTime CreatedUtc, bool IsSynthetic, string Stage);
public sealed record ChangeActivity(int LabelVersionId, string Title, string Actor, string ActionName,
    DateTime OccurredUtc, bool IsSynthetic);
public sealed record Dashboard(IReadOnlyList<OpenChange> Open, IReadOnlyList<ChangeActivity> Recent);

public sealed record AuditRow(long AuditEventId, DateTime OccurredUtc, string UserId, string UserName,
    string EntityType, int EntityId, string Action, string? Detail, bool IsSynthetic);

// rule failures from procs (THROW 504xx) carry their HTTP status, 403 404 409 422
public sealed class WorkflowException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;

    public static bool IsRule(SqlException ex) => ex.Number is 50403 or 50404 or 50409 or 50422;
    public static WorkflowException FromRule(SqlException ex) => new(ex.Number - 50000, ex.Message);
}

public sealed class WorkflowStore(string connectionString)
{
    readonly LabelReadStore _read = new(connectionString);

    public Task<Dashboard> DashboardAsync(CancellationToken ct = default) =>
        Run(async db =>
        {
            using var grid = await db.QueryMultipleAsync(Proc("dbo.usp_Dashboard", new { }, ct));
            return new Dashboard((await grid.ReadAsync<OpenChange>()).ToList(),
                (await grid.ReadAsync<ChangeActivity>()).ToList());
        });

    public Task<int> CreateDraftAsync(Guid setId, string userId, string title, string justification, CancellationToken ct = default) =>
        Run(db => db.QuerySingleAsync<int>(Proc("dbo.usp_Draft_Create",
            new { SetId = setId, UserId = userId, Title = title, Justification = justification }, ct)));

    public Task<string> UpdateSectionAsync(int labelVersionId, int labelSectionId, string editedXml, string expectedHash, string userId,
        CancellationToken ct = default)
    {
        string xml, text;
        try { (xml, text) = SplParser.ParseFragment(editedXml); }
        catch (FormatException ex) { throw new WorkflowException(422, ex.Message); }
        return Run(db => db.QuerySingleAsync<string>(Proc("dbo.usp_Draft_UpdateSection", new
        {
            LabelVersionId = labelVersionId, LabelSectionId = labelSectionId, ContentXml = xml, ContentText = text,
            ExpectedHash = Hash(expectedHash), UserId = userId,
        }, ct)));
    }

    // dose changes are found here; the proc adds high-risk section changes itself
    public async Task SubmitAsync(int labelVersionId, string userId, string expectedHash, CancellationToken ct = default)
    {
        var draft = await _read.GetVersionAsync(labelVersionId, ct) ?? throw new WorkflowException(404, "Label version not found.");
        var info = await GetAsync(labelVersionId, ct);
        var baseVersion = info?.Header.BasedOnVersionId is int b ? await _read.GetVersionAsync(b, ct) : null;
        if (baseVersion is null)
            throw new WorkflowException(409, "Only drafts based on an Effective label can be submitted.");
        var requiresReview = LabelDiff.Compare(baseVersion.Sections, draft.Sections).RequiresReview;
        await Exec("dbo.usp_LabelVersion_Submit",
            new { LabelVersionId = labelVersionId, UserId = userId, ExpectedHash = Hash(expectedHash), RequiresReview = requiresReview }, ct);
    }

    public Task SignReviewAsync(int labelVersionId, string userId, string expectedHash, CancellationToken ct = default) =>
        Exec("dbo.usp_LabelVersion_SignReview", new { LabelVersionId = labelVersionId, UserId = userId, ExpectedHash = Hash(expectedHash) }, ct);

    public Task ApproveAsync(int labelVersionId, string userId, string expectedHash, CancellationToken ct = default) =>
        Exec("dbo.usp_LabelVersion_Approve", new { LabelVersionId = labelVersionId, UserId = userId, ExpectedHash = Hash(expectedHash) }, ct);

    public Task SendBackAsync(int labelVersionId, string userId, string reason, CancellationToken ct = default) =>
        Exec("dbo.usp_LabelVersion_SendBack", new { LabelVersionId = labelVersionId, UserId = userId, Reason = reason }, ct);

    public Task RejectAsync(int labelVersionId, string userId, string reason, CancellationToken ct = default) =>
        Exec("dbo.usp_LabelVersion_Reject", new { LabelVersionId = labelVersionId, UserId = userId, Reason = reason }, ct);

    public Task MakeEffectiveAsync(int labelVersionId, string userId, DateOnly? effectiveDate, CancellationToken ct = default) =>
        Exec("dbo.usp_LabelVersion_MakeEffective", new
        {
            LabelVersionId = labelVersionId, UserId = userId,
            EffectiveDate = effectiveDate?.ToDateTime(TimeOnly.MinValue),
        }, ct);

    public async Task<WorkflowInfo?> GetAsync(int labelVersionId, CancellationToken ct = default)
    {
        try
        {
            return await Run(async db =>
            {
                using var grid = await db.QueryMultipleAsync(Proc("dbo.usp_LabelVersion_GetWorkflow", new { LabelVersionId = labelVersionId }, ct));
                return new WorkflowInfo(
                    await grid.ReadSingleAsync<WorkflowHeader>(),
                    (await grid.ReadAsync<SignatureRow>()).ToList(),
                    (await grid.ReadAsync<TransitionRow>()).ToList());
            });
        }
        catch (WorkflowException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public Task<IReadOnlyList<AuditRow>> ListAuditAsync(string userId, long? beforeId, int take, CancellationToken ct = default) =>
        Run<IReadOnlyList<AuditRow>>(async db => (await db.QueryAsync<AuditRow>(Proc("dbo.usp_AuditEvent_List",
            new { UserId = userId, BeforeId = beforeId, Take = take }, ct))).ToList());

    static byte[] Hash(string? hex)
    {
        try
        {
            if (hex is { Length: 64 })
                return Convert.FromHexString(hex);
        }
        catch (FormatException) { }
        throw new WorkflowException(422, "Content hash is missing or malformed.");
    }

    Task Exec(string proc, object args, CancellationToken ct) => Run(db => db.ExecuteAsync(Proc(proc, args, ct)));

    const int DeadlockVictim = 1205, MaxRetries = 3;
    int _deadlockRetries;

    // deadlock victims retried by this store since it was created; the simulator reports it
    public int DeadlockRetries => _deadlockRetries;

    async Task<T> Run<T>(Func<SqlConnection, Task<T>> action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await RunOnce(action);
            }
            // each proc is one XACT_ABORT transaction, so a victim committed nothing and the call can run again
            catch (SqlException ex) when (ex.Number == DeadlockVictim && attempt < MaxRetries)
            {
                Interlocked.Increment(ref _deadlockRetries);
                await Task.Delay(Random.Shared.Next(10, 60) * (attempt + 1));
            }
        }
    }

    async Task<T> RunOnce<T>(Func<SqlConnection, Task<T>> action)
    {
        await using var db = new SqlConnection(connectionString);
        try
        {
            return await action(db);
        }
        catch (SqlException ex) when (WorkflowException.IsRule(ex))
        {
            throw WorkflowException.FromRule(ex);
        }
        // UX_LabelVersion_OneOpen lost a race with another draft
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            throw new WorkflowException(409, "A change is already open for this product.");
        }
    }

    static CommandDefinition Proc(string name, object args, CancellationToken ct) =>
        new(name, args, commandType: CommandType.StoredProcedure, cancellationToken: ct);
}
