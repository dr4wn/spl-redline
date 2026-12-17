using SplRedline.Core.Data;
using SplRedline.Core.Diff;

namespace SplRedline.Web;

public static class Api
{
    public sealed record SectionDiffDto(string Kind, string MatchedBy, string Title, string? OldTitle, int? OldSectionId, int? NewSectionId,
        bool IsHighRisk, IReadOnlyList<DiffToken> Tokens, DoseChange? Doses);

    public sealed record DiffDto(VersionHeader From, VersionHeader To, bool NoTextChange, bool HashesMatch, bool RequiresReview,
        IReadOnlyList<string> ReviewReasons, IReadOnlyList<SectionDiffDto> Sections);

    public static void MapApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/products", (LabelReadStore store, CancellationToken ct) => store.ListProductsAsync(ct));

        api.MapGet("/products/{setId:guid}", async (Guid setId, LabelReadStore store, CancellationToken ct) =>
            await store.GetProductAsync(setId, ct) is { } p ? Results.Ok(p) : Results.NotFound());

        api.MapGet("/products/{setId:guid}/versions", async (Guid setId, LabelReadStore store, CancellationToken ct) =>
            await store.ListVersionsAsync(setId, ct) is { } v ? Results.Ok(v) : Results.NotFound());

        api.MapGet("/versions/{id:int}", async (int id, LabelReadStore store, CancellationToken ct) =>
            await store.GetVersionAsync(id, ct) is { } v ? Results.Ok(v) : Results.NotFound());

        // unchanged sections are left out unless includeUnchanged=true
        api.MapGet("/diff", async (int from, int to, bool? includeUnchanged, LabelReadStore store, CancellationToken ct) =>
        {
            var (c, error) = await Comparison.LoadAsync(store, from, to, ct);
            if (error == Comparison.Error.NotFound) return Results.NotFound();
            if (error == Comparison.Error.DifferentProducts)
                return Results.Problem("Both versions must belong to the same product.", statusCode: StatusCodes.Status422UnprocessableEntity);

            var sections = c!.Diff.Sections
                .Where(s => includeUnchanged == true || s.Kind != ChangeKind.Unchanged)
                .Select(s => new SectionDiffDto(s.Kind.ToString(), s.MatchedBy.ToString(), s.Title, s.TitleChanged ? s.Old!.Title : null,
                    s.Old?.LabelSectionId, s.New?.LabelSectionId, s.IsHighRisk, s.Tokens, s.Doses))
                .ToList();
            return Results.Ok(new DiffDto(c.From, c.To, c.Diff.NoTextChange, c.HashesMatch, c.Diff.RequiresReview, c.Diff.ReviewReasons, sections));
        });
    }
}
