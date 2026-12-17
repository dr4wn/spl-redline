using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.AspNetCore.Identity;
using SplRedline.Core.Auth;
using SplRedline.Core.Data;
using SplRedline.Core.Workflow;

namespace SplRedline.Core.Simulation;

public sealed record SimulationOptions(int Seed = 7, int Authors = 4, int Reviewers = 10, int QaApprovers = 3,
    int CyclesPerProduct = 4, int Parallelism = 8);

public sealed record SimulationResult(int Products, int Changes, int Actions, int SendBacks, int Rejected, int MadeEffective,
    int LeftOpen, int RefusedAsExpected, int DeadlockRetries, IReadOnlyList<string> Unexpected, TimeSpan Elapsed);

// synthetic users push synthetic changes through the same procs the app uses, products in parallel.
// every user it creates is flagged IsSynthetic, and every edit it makes says so in the label text itself
public sealed class WorkflowSimulator(string connectionString, UserManager<AppUser> users)
{
    public const string EditMarker = "Synthetic edit by the spl-redline simulator, not FDA labeling text";

    static readonly string[] Notes =
    [
        "Cite the clinical study that supports this wording.",
        "Align terminology with the Warnings and Precautions section before resubmitting.",
        "The added sentence buries the key instruction; split it.",
        "Check the cross-reference numbering after this edit.",
        "Justification does not say why this change is needed now.",
        "Wording conflicts with the patient information; reconcile both.",
        "Confirm with medical affairs before QA sign-off.",
        "Use the approved term from the style guide.",
    ];

    static readonly string[] RejectReasons =
    [
        "Not supported by current data; withdraw and resubmit with evidence.",
        "Superseded by a pending agency request; close this change.",
        "Scope too broad for one change; split into separate changes.",
    ];

    readonly WorkflowStore _flow = new(connectionString);
    readonly LabelReadStore _read = new(connectionString);

    public async Task<SimulationResult> RunAsync(IReadOnlyList<Guid> setIds, SimulationOptions o, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        var authors = await EnsureUsersAsync("author", "Author", Roles.Author, o.Authors);
        var reviewers = await EnsureUsersAsync("reviewer", "Reviewer", Roles.Reviewer, o.Reviewers);
        var qa = await EnsureUsersAsync("qa", "QA Approver", Roles.QAApprover, o.QaApprovers);

        var t = new Tally();
        await Parallel.ForEachAsync(setIds, new ParallelOptions { MaxDegreeOfParallelism = o.Parallelism, CancellationToken = ct },
            async (setId, token) =>
            {
                // per-product seed, so a run is repeatable whatever the thread interleaving
                var rng = new Random(unchecked(o.Seed * 31 + setId.GetHashCode()));
                var product = new ProductRun(this, setId, rng, authors, reviewers, qa, t, token);
                for (var cycle = 1; cycle <= o.CyclesPerProduct; cycle++)
                    if (!await product.CycleAsync(cycle, last: cycle == o.CyclesPerProduct))
                        break;
            });

        return new SimulationResult(setIds.Count, t.Changes, t.Actions, t.SendBacks, t.Rejected, t.MadeEffective, t.LeftOpen,
            t.RefusedAsExpected, _flow.DeadlockRetries, [.. t.Unexpected], clock.Elapsed);
    }

    async Task<string[]> EnsureUsersAsync(string key, string label, string role, int count)
    {
        var ids = new string[count];
        for (var i = 0; i < count; i++)
        {
            var name = $"sim-{key}-{i + 1:00}";
            var user = await users.FindByNameAsync(name);
            if (user is null)
            {
                // nobody signs in as a simulated user, so the password is random and thrown away
                user = new AppUser { UserName = name, DisplayName = $"Sim {label} {i + 1:00}", IsSynthetic = true };
                Check(await users.CreateAsync(user, $"Sim-{Guid.NewGuid():N}A1!"));
                Check(await users.AddToRoleAsync(user, role));
            }
            else if (!user.IsSynthetic)
                throw new InvalidOperationException($"{name} exists and is not a synthetic user.");
            ids[i] = user.UserId;
        }
        return ids;
    }

    static void Check(IdentityResult r)
    {
        if (!r.Succeeded) throw new InvalidOperationException(string.Join(" ", r.Errors.Select(e => e.Description)));
    }

    sealed class Tally
    {
        public int Changes, Actions, SendBacks, Rejected, MadeEffective, LeftOpen, RefusedAsExpected;
        public readonly ConcurrentQueue<string> Unexpected = new();
    }

    sealed class ProductRun(WorkflowSimulator sim, Guid setId, Random rng, string[] authors, string[] reviewers, string[] qa,
        Tally t, CancellationToken ct)
    {
        T Pick<T>(T[] from) => from[rng.Next(from.Length)];
        bool Chance(double p) => rng.NextDouble() < p;

        async Task<string> Hash(int id) => (await sim._flow.GetAsync(id, ct))!.Header.CurrentHash;

        async Task Act(Func<Task> action)
        {
            await action();
            Interlocked.Increment(ref t.Actions);
        }

        // the database must refuse this; anything else is a finding
        async Task Probe(string what, int status, Func<Task> action)
        {
            try
            {
                await action();
                t.Unexpected.Enqueue($"{setId}: {what} was allowed");
            }
            catch (WorkflowException ex) when (ex.Status == status)
            {
                Interlocked.Increment(ref t.RefusedAsExpected);
            }
        }

        // false stops further cycles for this product (open change left on purpose, or product not usable)
        public async Task<bool> CycleAsync(int cycle, bool last)
        {
            var author = Pick(authors);
            int draft;
            try
            {
                draft = await sim._flow.CreateDraftAsync(setId, author, $"Synthetic change {cycle}", Justification(cycle), ct);
            }
            catch (WorkflowException ex) when (ex.Status is 404 or 409)
            {
                return false; // no Effective label, or a change is already open
            }
            Interlocked.Increment(ref t.Changes);
            Interlocked.Increment(ref t.Actions);

            for (var round = 0; ; round++)
            {
                await EditAsync(draft, author, cycle, round);
                await Act(async () => await sim._flow.SubmitAsync(draft, author, await Hash(draft), ct));

                var needsReview = (await sim._flow.GetAsync(draft, ct))!.Header.RequiresReview;
                string? reviewer = null;
                if (needsReview)
                {
                    if (Chance(0.15))
                        await Probe("author signing the review of their own change", 403,
                            async () => await sim._flow.SignReviewAsync(draft, author, await Hash(draft), ct));
                    reviewer = Pick(reviewers);
                    if (round < 3 && Chance(0.45))
                    {
                        await SendBackAsync(draft, reviewer);
                        continue;
                    }
                    await Act(async () => await sim._flow.SignReviewAsync(draft, reviewer, await Hash(draft), ct));
                }

                if (last && Chance(0.25)) return Open();

                var approver = Pick(qa);
                if (Chance(0.1))
                {
                    await Act(() => sim._flow.RejectAsync(draft, approver, Pick(RejectReasons), ct));
                    Interlocked.Increment(ref t.Rejected);
                    return true;
                }
                if (round < 3 && Chance(0.2))
                {
                    await SendBackAsync(draft, approver);
                    continue;
                }
                if (reviewer is not null && Chance(0.15))
                    await Probe("reviewer approving a change they reviewed", 403, async () => await sim._flow.ApproveAsync(draft, reviewer, await Hash(draft), ct));
                await Act(async () => await sim._flow.ApproveAsync(draft, approver, await Hash(draft), ct));

                if (last && Chance(0.25)) return Open();
                await Act(() => sim._flow.MakeEffectiveAsync(draft, approver, null, ct));
                Interlocked.Increment(ref t.MadeEffective);
                return true;
            }
        }

        bool Open()
        {
            Interlocked.Increment(ref t.LeftOpen);
            return false;
        }

        async Task SendBackAsync(int draft, string who)
        {
            await Act(() => sim._flow.SendBackAsync(draft, who, Pick(Notes), ct));
            Interlocked.Increment(ref t.SendBacks);
        }

        // first round touches a high-risk section most of the time, so review rules get exercised
        async Task EditAsync(int draft, string author, int cycle, int round)
        {
            var sections = (await sim._read.GetVersionAsync(draft, ct))!.Sections
                .Where(s => s.ContentXml.Contains("</paragraph>", StringComparison.Ordinal)).ToList();
            var risky = sections.Where(s => s.IsHighRisk).ToList();
            var pool = risky.Count > 0 && (round > 0 || Chance(0.65)) ? risky : sections;
            if (pool.Count == 0) throw new InvalidOperationException($"{setId}: no editable paragraph.");
            var s = pool[rng.Next(pool.Count)];
            var at = s.ContentXml.IndexOf("</paragraph>", StringComparison.Ordinal);
            var xml = s.ContentXml.Insert(at, $" [{EditMarker}, change {cycle} round {round + 1}.]");
            await Act(async () => await sim._flow.UpdateSectionAsync(draft, s.LabelSectionId, xml, await Hash(draft), author, ct));
        }

        static string Justification(int cycle) =>
            $"Synthetic data generated by the spl-redline workflow simulator (cycle {cycle}). Not a real labeling change.";
    }
}
