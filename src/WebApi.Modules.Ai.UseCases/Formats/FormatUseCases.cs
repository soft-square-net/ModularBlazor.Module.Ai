using System.Text.Json;
using System.Text.Json.Nodes;
using soft.square.net.WebApi.Modules.Ai.Core.FormatAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Formats;

/// <summary>
/// The body of <c>POST /formats/apply</c>: the suggestion to apply (<see cref="PatchId"/>), and optionally the trees and
/// title as the editor changed them (left out: as proposed).
/// </summary>
public sealed record FormatApplyRequest(string PatchId, JsonElement? Trees = null, IReadOnlyDictionary<string, string>? Title = null);

/// <summary>An applied format: the display saved as a draft (key, its version in DynamicFields) and the disposition recorded.</summary>
public sealed record FormatApplied(string FieldKey, string Key, int Version, string Disposition, int ChangedNodes);

/// <summary>
/// POST /formats/apply: save a created format as a DynamicFields display <b>draft</b>, as the caller (DynamicFields asks
/// for <c>dynamicfields.displays</c>). The trees are checked first (<see cref="IDisplayChecker"/>: DynamicFields' dry run, the SEO roles as errors,
/// against the kind's newest version): an invalid tree is never sent. DynamicFields' own check is the final word: its
/// refusal comes back as the issues, nothing saved. A display of that key that exists already is never overwritten
/// (409). Records the disposition: accepted (as proposed) or edited (with the number of nodes changed). Never publishes.
/// Only the user who asked for the format can apply it.
/// </summary>
public sealed record ApplyFormatCommand(FormatApplyRequest Request, CallerCredentials Caller) : ICommand<Result<FormatApplied>>;

public sealed class ApplyFormatHandler(IRepository<FormatProposal> proposals, IKindReader kinds, IDisplayCatalog displays, IDisplayChecker checker,
    IAccessScopes access, TimeProvider clock) : ICommandHandler<ApplyFormatCommand, Result<FormatApplied>>
{
    public async ValueTask<Result<FormatApplied>> Handle(ApplyFormatCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result<FormatApplied>.Unauthorized();
        var request = command.Request;
        if (string.IsNullOrWhiteSpace(request.PatchId)) return Result<FormatApplied>.Invalid(new ValidationError(nameof(request.PatchId), "Name the suggestion."));
        var proposal = await proposals.FirstOrDefaultAsync(new FormatProposalByPatchSpec(request.PatchId.Trim()), ct);
        if (proposal is null || proposal.UserId != me) return Result<FormatApplied>.NotFound($"Format suggestion '{request.PatchId}' was not found.");
        if (proposal.Disposition is FormatDispositions.Accepted or FormatDispositions.Edited)
            return Result<FormatApplied>.Conflict($"This format was applied already, as display '{proposal.DisplayKey}'.");

        JsonObject trees;
        try
        {
            trees = request.Trees is { ValueKind: JsonValueKind.Object } edited
                ? JsonNode.Parse(edited.GetRawText())!.AsObject()
                : JsonNode.Parse(proposal.ProposedTrees)!.AsObject();
        }
        catch (JsonException)
        {
            return Result<FormatApplied>.Invalid(new ValidationError("trees", "The trees are not JSON."));
        }
        if (trees.ToJsonString().Length > FormatProposal.MaxTreeLength)
            return Result<FormatApplied>.Invalid(new ValidationError("trees", "The trees are too large."));

        var title = request.Title is { Count: > 0 } t ? t : ProposalTitle(proposal);
        var titleIssues = title.Where(x => string.IsNullOrWhiteSpace(x.Value) || x.Value.Length > DisplayModel.TitleMaxLength)
            .Select(x => new ValidationError($"/title/{x.Key}", $"A title is 1 to {DisplayModel.TitleMaxLength} characters.")).ToList();
        if (title.Count == 0) titleIssues.Add(new ValidationError("/title", "A display's title, in at least one language."));
        if (titleIssues.Count > 0) return Result<FormatApplied>.Invalid(titleIssues);

        var kind = await kinds.GetAsync(proposal.PostKind, null, command.Caller, ct);
        if (kind is null) return Result<FormatApplied>.NotFound($"The post kind '{proposal.PostKind}' is not published in DynamicFields, or you may not see it.");
        var issues = (await checker.CheckAsync(kind, proposal.DisplayKey, title, trees, command.Caller, ct)).Where(i => !i.Warning).ToList();
        if (issues.Count > 0) return Result<FormatApplied>.Invalid([.. issues.Select(i => new ValidationError(i.Path, i.ToString(), null, ValidationSeverity.Error))]);

        var saved = await displays.SaveDraftAsync(kind.Key, proposal.DisplayKey, 0, title, trees, command.Caller, ct);
        if (saved.Conflict)
            return Result<FormatApplied>.Conflict($"Post kind '{kind.Key}' has a display '{proposal.DisplayKey}' already; ask for a new format, or change that display in DynamicFields.");
        if (!saved.Saved)
            return Result<FormatApplied>.Invalid([.. saved.Issues.Select(i => new ValidationError(i.Path, $"{i.Path}: {i.Message}", null, ValidationSeverity.Error))]);

        var changed = DisplayTreeCheck.Changed(JsonNode.Parse(proposal.ProposedTrees)!.AsObject(), trees);
        proposal.Apply(trees.ToJsonString(), changed, clock.GetUtcNow());
        await proposals.UpdateAsync(proposal, ct);
        return new FormatApplied(kind.Key, proposal.DisplayKey, saved.Version, proposal.Disposition, changed);
    }

    internal static IReadOnlyDictionary<string, string> ProposalTitle(FormatProposal proposal)
    {
        try
        {
            return JsonNode.Parse(proposal.Title) is JsonObject o
                ? o.Where(p => p.Value is JsonValue).ToDictionary(p => p.Key, p => p.Value!.GetValue<string>(), StringComparer.Ordinal)
                : new Dictionary<string, string>();
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>();
        }
    }
}

/// <summary>POST /formats/{patchId}/reject: the editor dismissed a created format (recorded for training).</summary>
public sealed record RejectFormatCommand(string PatchId) : ICommand<Result>;

public sealed class RejectFormatHandler(IRepository<FormatProposal> proposals, IAccessScopes access, TimeProvider clock) : ICommandHandler<RejectFormatCommand, Result>
{
    public async ValueTask<Result> Handle(RejectFormatCommand command, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 } me) return Result.Unauthorized();
        var proposal = await proposals.FirstOrDefaultAsync(new FormatProposalByPatchSpec(command.PatchId.Trim()), ct);
        if (proposal is null || proposal.UserId != me) return Result.NotFound($"Format suggestion '{command.PatchId}' was not found.");
        if (proposal.Disposition is FormatDispositions.Accepted or FormatDispositions.Edited)
            return Result.Conflict("This format was applied already; delete its display draft in DynamicFields instead.");
        proposal.Reject(clock.GetUtcNow());
        await proposals.UpdateAsync(proposal, ct);
        return Result.Success();
    }
}

/// <summary>
/// One created format in the training shape (F4): the kind and field version, the display key, the post's features
/// (numbers and buckets), the examples shown, what served it, whether it was valid, the trees proposed and saved, and
/// the editor's disposition. No post text and no user id.
/// </summary>
public sealed record FormatProposalRow(string PatchId, string PostKind, int FieldVersion, string DisplayKey, string Culture, string? Device,
    JsonElement Features, IReadOnlyList<string> Examples, string ServedBy, bool Valid, int Repairs, int ProposedNodes, int? ChangedNodes,
    string Disposition, JsonElement ProposedTrees, JsonElement? SavedTrees, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt)
{
    public static FormatProposalRow From(FormatProposal p) => new(p.PatchId, p.PostKind, p.FieldVersion, p.DisplayKey, p.Culture, p.Device,
        Parse(p.Features), p.Examples.Length == 0 ? [] : p.Examples.Split(','), p.ServedBy, p.Valid, p.Repairs, p.ProposedNodes, p.ChangedNodes,
        p.Disposition, Parse(p.ProposedTrees), p.SavedTrees is null ? null : Parse(p.SavedTrees), p.CreatedAt, p.DecidedAt);

    private static JsonElement Parse(string json)
    {
        try { return JsonDocument.Parse(json).RootElement.Clone(); }
        catch (JsonException) { return JsonSerializer.SerializeToElement(new { }); }
    }
}

/// <summary>GET /formats/proposals?since=&amp;postKind=&amp;take=: created formats and their dispositions, oldest first (<c>ai.configure</c>).</summary>
public sealed record ListFormatProposalsQuery(DateTimeOffset? Since, string? PostKind, int Take) : IQuery<Result<IReadOnlyList<FormatProposalRow>>>;

public sealed class ListFormatProposalsHandler(IReadRepository<FormatProposal> proposals, TimeProvider clock)
    : IQueryHandler<ListFormatProposalsQuery, Result<IReadOnlyList<FormatProposalRow>>>
{
    public const int MaxTake = 500;

    public async ValueTask<Result<IReadOnlyList<FormatProposalRow>>> Handle(ListFormatProposalsQuery query, CancellationToken ct)
    {
        var since = query.Since ?? clock.GetUtcNow().AddDays(-30);
        var take = Math.Clamp(query.Take <= 0 ? 100 : query.Take, 1, MaxTake);
        var rows = await proposals.ListAsync(new FormatProposalsSinceSpec(since, query.PostKind?.Trim(), take), ct);
        return Result<IReadOnlyList<FormatProposalRow>>.Success([.. rows.Select(FormatProposalRow.From)]);
    }
}
