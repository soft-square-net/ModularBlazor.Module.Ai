using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core.FeedbackAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Training;

// The use cases of A6. The trainer's side (permission ai.train): status, datasets (manifest and data), register an adapter, report
// eval results. The tenant admin's side (ai.configure): make and delete datasets, promote, widen the rollout, roll back.
// Nothing here starts a training run or calls a model: training is a separate tool (ModularBlazor.Ai.Training).

public sealed record DatasetSummary(int Id, string Capability, int Version, string ConsentLevel, int RecordCount, string ContentHash,
    DateTimeOffset CreatedAt, string CreatedBy)
{
    public static DatasetSummary From(TrainingDataset d) =>
        new(d.Id, d.Capability, d.Version, Level(d.ConsentLevel), d.RecordCount, d.ContentHash, d.CreatedAt, d.CreatedBy);

    public static string Level(TrainingConsent level) => level == TrainingConsent.Contribute ? "contribute" : "own-adapter";
}

/// <summary>
/// An adapter as the API shows it. <see cref="Kind"/>: <c>own</c> or <c>shared</c>; a shared adapter shows how many datasets
/// (organisations) contributed, never which, and <see cref="RetireBy"/> when a contributor withdrew.
/// </summary>
public sealed record AdapterDto(int Id, string Capability, string BaseModel, string ServingModel, int DatasetId, int DatasetVersion, string Status,
    int RolloutPercent, string? PreviousModel, int? PreviousAdapterId, DateTimeOffset RegisteredAt, DateTimeOffset? PromotedAt, DateTimeOffset? RetiredAt,
    string Kind = "own", int Contributors = 0, DateTimeOffset? RetireBy = null)
{
    public static AdapterDto From(AdapterVersion a) => new(a.Id, a.Capability, a.BaseModel, a.ServingModel, a.DatasetId, a.DatasetVersion,
        a.Status.ToString().ToLowerInvariant(), a.RolloutPercent, a.PreviousModel, a.PreviousAdapterId, a.RegisteredAt, a.PromotedAt, a.RetiredAt,
        a.Kind.ToString().ToLowerInvariant(), a.SourceHashes.Count, a.RetireBy);
}

public static class TrainingRules
{
    public static Result<string> Capability(string? capability, TrainingOptions options) =>
        capability is { Length: > 0 } && options.Capabilities.Contains(capability, StringComparer.Ordinal)
            ? capability
            : Result<string>.Invalid(new ValidationError(nameof(capability), $"Training is open for: {string.Join(", ", options.Capabilities)}."));

    /// <summary>The consent a tenant needs now for an adapter to serve it: own-adapter, or contribute for a shared one.</summary>
    public static TrainingConsent ConsentToServe(AdapterVersion adapter) =>
        adapter.Kind == AdapterKind.Shared ? TrainingConsent.Contribute : TrainingConsent.OwnAdapter;

    /// <summary>Consent as the tenant has it now (a revoked consent stops use at once, whatever a record or a dataset says).</summary>
    public static async Task<TrainingConsent> CurrentConsentAsync(IReadRepository<AiSettings> settings, CancellationToken ct) =>
        (await settings.FirstOrDefaultAsync(new TenantSettingsSpec(), ct) ?? AiSettings.Default()).TrainingConsent;

    public static (TimeSpan Start, TimeSpan End)? ParseWindow(string window)
    {
        var parts = window.Split('-', 2, StringSplitOptions.TrimEntries);
        return parts.Length == 2 && TimeSpan.TryParseExact(parts[0], "hh\\:mm", CultureInfo.InvariantCulture, out var s)
            && TimeSpan.TryParseExact(parts[1], "hh\\:mm", CultureInfo.InvariantCulture, out var e) && s != e ? (s, e) : null;
    }

    public static bool InWindow(string window, DateTimeOffset now)
    {
        if (ParseWindow(window) is not var (start, end)) return false;
        var t = now.UtcDateTime.TimeOfDay;
        return start < end ? t >= start && t < end : t >= start || t < end;
    }
}

// ---- status -------------------------------------------------------------------------------------------------------------

public sealed record TrainingCapabilityStatus(string Capability, int EligiblePairs, int MinPairs, int Datasets, AdapterDto? Active);

/// <summary>What the trainer reads before it does anything: is the window open, what the tenant allows, and what could be trained.</summary>
public sealed record TrainingStatus(string Consent, string Window, bool WindowOpen, DateTimeOffset Now, IReadOnlyList<TrainingCapabilityStatus> Capabilities);

public sealed record GetTrainingStatusQuery : IQuery<Result<TrainingStatus>>;

public sealed class GetTrainingStatusHandler(IReadRepository<AiSettings> settings, IReadRepository<AiFeedback> feedback, IReadRepository<TrainingDataset> datasets,
    IReadRepository<AdapterVersion> adapters, IOptions<AiOptions> options, TimeProvider clock) : IQueryHandler<GetTrainingStatusQuery, Result<TrainingStatus>>
{
    public async ValueTask<Result<TrainingStatus>> Handle(GetTrainingStatusQuery query, CancellationToken ct)
    {
        var o = options.Value.Training;
        var now = clock.GetUtcNow();
        var consent = await TrainingRules.CurrentConsentAsync(settings, ct);
        var all = new List<TrainingCapabilityStatus>();
        foreach (var capability in o.Capabilities)
        {
            var eligible = consent == TrainingConsent.None ? 0
                : (await feedback.ListAsync(new FeedbackForExportSpec(capability), ct))
                    .Count(f => f.ConsentAtCapture >= TrainingConsent.OwnAdapter && !f.External && FeedbackDispositions.IsKept(f.Disposition) && (f.ExpiresAt is null || f.ExpiresAt > now));
            var count = (await datasets.ListAsync(new DatasetsSpec(capability), ct)).Count;
            var active = (await adapters.ListAsync(new ActiveAdapterSpec(capability), ct)).FirstOrDefault();
            all.Add(new TrainingCapabilityStatus(capability, eligible, o.MinPairs, count, active is null ? null : AdapterDto.From(active)));
        }

        return new TrainingStatus(consent switch { TrainingConsent.Contribute => "contribute", TrainingConsent.OwnAdapter => "own-adapter", _ => "none" },
            o.Window, TrainingRules.InWindow(o.Window, now), now, all);
    }
}

// ---- datasets -----------------------------------------------------------------------------------------------------------

/// <summary>The body of <c>POST /training/datasets</c>. <see cref="Level"/>: <c>own-adapter</c> (default) or <c>contribute</c>.</summary>
public sealed record CreateDatasetRequest(string Capability, string? Level = null, IReadOnlyList<string>? Cultures = null, string? PostKind = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null, IReadOnlyList<string>? Dispositions = null, bool IncludeExternal = false);

/// <summary>
/// POST /training/datasets: make the next version of a dataset from the tenant's feedback. Refused unless the tenant's consent
/// <i>now</i> allows the level, and with fewer pairs than <see cref="TrainingOptions.MinPairs"/> (nothing is saved then). The old
/// versions beyond <see cref="TrainingOptions.KeepDatasetVersions"/> that no adapter uses are deleted.
/// </summary>
/// <summary>
/// Make the next dataset version. <see cref="Caller"/> is the exporting admin: the posts are read again as them (their permissions
/// apply), for the pairs' whole text. Without a caller (or a post reader) every pair keeps its summary.
/// </summary>
public sealed record CreateDatasetCommand(CreateDatasetRequest Request, CallerCredentials? Caller = null) : ICommand<Result<DatasetSummary>>;

public sealed class CreateDatasetHandler(IReadRepository<AiSettings> settings, IReadRepository<AiFeedback> feedback, IRepository<TrainingDataset> datasets,
    IReadRepository<AdapterVersion> adapters, IAccessScopes access, IOptions<AiOptions> options, TimeProvider clock, IPostReader? posts = null)
    : ICommandHandler<CreateDatasetCommand, Result<DatasetSummary>>
{
    /// <summary>How many posts are read from Content at once.</summary>
    private const int ReadConcurrency = 4;

    public async ValueTask<Result<DatasetSummary>> Handle(CreateDatasetCommand command, CancellationToken ct)
    {
        var request = command.Request;
        var o = options.Value.Training;
        var capability = TrainingRules.Capability(request.Capability, o);
        if (!capability.IsSuccess) return capability.FailAs<string, DatasetSummary>();
        if (access.UserId is not { Length: > 0 } user) return Result<DatasetSummary>.Unauthorized();
        var level = request.Level switch
        {
            null or "" or "own-adapter" => TrainingConsent.OwnAdapter,
            "contribute" => TrainingConsent.Contribute,
            _ => TrainingConsent.None
        };
        if (level == TrainingConsent.None) return Result<DatasetSummary>.Invalid(new ValidationError(nameof(request.Level), "The level is 'own-adapter' or 'contribute'."));

        var consent = await TrainingRules.CurrentConsentAsync(settings, ct);
        if (consent < level)
            return Result<DatasetSummary>.Forbidden($"The tenant's training consent is not '{DatasetSummary.Level(level)}': nothing is exported.");

        var now = clock.GetUtcNow();
        var existing = await datasets.ListAsync(new DatasetsSpec(request.Capability), ct);
        var version = (existing.Count == 0 ? 0 : existing.Max(d => d.Version)) + 1;
        var records = await feedback.ListAsync(new FeedbackForExportSpec(request.Capability), ct);
        var filters = new DatasetFilters(level, request.Cultures, request.PostKind, request.From, request.To, request.Dispositions, request.IncludeExternal);
        var selection = DatasetExporter.Select(records, filters, o.MaxPairs, now);
        if (selection.Kept.Count < Math.Max(1, o.MinPairs))
            return Result<DatasetSummary>.Conflict($"Only {selection.Kept.Count} usable pairs; a dataset needs at least {Math.Max(1, o.MinPairs)}. Nothing was exported.");

        IReadOnlyDictionary<int, ExportPost?> read;
        try
        {
            read = await ReadPostsAsync(selection, command.Caller, ct);
        }
        catch (HttpRequestException)
        {
            return Result<DatasetSummary>.Unavailable("The posts could not be read from Content. Nothing was exported; try again later.");
        }

        var export = DatasetExporter.Write(request.Capability, version, selection, filters, read, options.Value.MaxContextChars, o.MaxDatasetChars, now);
        if (export.RecordCount < Math.Max(1, o.MinPairs))
            return Result<DatasetSummary>.Conflict($"Only {export.RecordCount} usable pairs; a dataset needs at least {Math.Max(1, o.MinPairs)}. Nothing was exported.");

        var dataset = TrainingDataset.Create(request.Capability, version, level, export.RecordCount, export.Manifest, export.ContentHash, export.Content, user, now);
        await datasets.AddAsync(dataset, ct);

        if (o.KeepDatasetVersions > 0)
        {
            var used = (await adapters.ListAsync(new AdaptersSpec(request.Capability), ct))
                .Where(a => a.Status != AdapterStatus.Retired).Select(a => a.DatasetId).ToHashSet();
            var stale = existing.OrderByDescending(d => d.Version).Skip(Math.Max(0, o.KeepDatasetVersions - 1)).Where(d => !used.Contains(d.Id)).ToList();
            if (stale.Count > 0) await datasets.DeleteRangeAsync(stale, ct);
        }

        return DatasetSummary.From(dataset);
    }

    /// <summary>The selected records' posts, read again as the exporting admin (null: gone or not theirs to read).</summary>
    private async Task<IReadOnlyDictionary<int, ExportPost?>> ReadPostsAsync(DatasetSelection selection, CallerCredentials? caller, CancellationToken ct)
    {
        var read = new System.Collections.Concurrent.ConcurrentDictionary<int, ExportPost?>();
        if (posts is null || caller is null) return read;
        var ids = selection.Kept.Where(r => r.PostId is not null).Select(r => r.PostId!.Value).Distinct().ToList();
        await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = ReadConcurrency, CancellationToken = ct }, async (id, token) =>
        {
            var post = await posts.GetAsync(id, caller, token);
            read[id] = post is null ? null : DatasetExporter.ToExport(post);
        });
        return read;
    }
}

public sealed record ListDatasetsQuery(string? Capability) : IQuery<Result<IReadOnlyList<DatasetSummary>>>;

public sealed class ListDatasetsHandler(IReadRepository<TrainingDataset> datasets) : IQueryHandler<ListDatasetsQuery, Result<IReadOnlyList<DatasetSummary>>>
{
    public async ValueTask<Result<IReadOnlyList<DatasetSummary>>> Handle(ListDatasetsQuery query, CancellationToken ct) =>
        Result<IReadOnlyList<DatasetSummary>>.Success((await datasets.ListAsync(new DatasetsSpec(query.Capability), ct)).Select(DatasetSummary.From).ToList());
}

/// <summary>A dataset's manifest (JSON text) or its pairs (JSONL): the trainer's input. Refused while the tenant's consent does not allow the dataset's level.</summary>
public sealed record GetDatasetPartQuery(int Id, bool Data) : IQuery<Result<string>>;

public sealed class GetDatasetPartHandler(IReadRepository<TrainingDataset> datasets, IReadRepository<AiSettings> settings) : IQueryHandler<GetDatasetPartQuery, Result<string>>
{
    public async ValueTask<Result<string>> Handle(GetDatasetPartQuery query, CancellationToken ct)
    {
        var dataset = await datasets.FirstOrDefaultAsync(new DatasetByIdSpec(query.Id), ct);
        if (dataset is null) return Result<string>.NotFound($"There is no dataset {query.Id}.");
        if (await TrainingRules.CurrentConsentAsync(settings, ct) < dataset.ConsentLevel)
            return Result<string>.Forbidden("The tenant no longer consents to this use of its feedback.");
        return query.Data ? dataset.Content : dataset.Manifest;
    }
}

public sealed record DeleteDatasetCommand(int Id) : ICommand<Result>;

public sealed class DeleteDatasetHandler(IRepository<TrainingDataset> datasets, IReadRepository<AdapterVersion> adapters) : ICommandHandler<DeleteDatasetCommand, Result>
{
    public async ValueTask<Result> Handle(DeleteDatasetCommand command, CancellationToken ct)
    {
        var dataset = await datasets.FirstOrDefaultAsync(new DatasetByIdSpec(command.Id), ct);
        if (dataset is null) return Result.NotFound($"There is no dataset {command.Id}.");
        if ((await adapters.ListAsync(new AdaptersSpec(dataset.Capability), ct)).Any(a => a.DatasetId == dataset.Id && a.Status != AdapterStatus.Retired))
            return Result.Conflict("An adapter that is serving or waiting was trained on this dataset; roll it back or retire it first.");
        await datasets.DeleteAsync(dataset, ct);
        return Result.NoContent();
    }
}

// ---- adapters -----------------------------------------------------------------------------------------------------------

/// <summary>
/// The body of <c>POST /training/adapters</c>: the trainer's result (a candidate). <see cref="Sources"/> makes it a shared
/// adapter: the content hashes of every contributing dataset (at least two, this tenant's <see cref="DatasetId"/> among them).
/// </summary>
public sealed record RegisterAdapterRequest(string Capability, int DatasetId, string BaseModel, string ServingModel, string? DatasetHash = null,
    IReadOnlyList<string>? Sources = null);

public sealed record RegisterAdapterCommand(RegisterAdapterRequest Request) : ICommand<Result<AdapterDto>>;

public sealed class RegisterAdapterHandler(IReadRepository<TrainingDataset> datasets, IReadRepository<AdapterVersion> adapters, IRepository<AdapterVersion> store,
    IReadRepository<AiSettings> settings, IAccessScopes access, IOptions<AiOptions> options, TimeProvider clock) : ICommandHandler<RegisterAdapterCommand, Result<AdapterDto>>
{
    public async ValueTask<Result<AdapterDto>> Handle(RegisterAdapterCommand command, CancellationToken ct)
    {
        var request = command.Request;
        var capability = TrainingRules.Capability(request.Capability, options.Value.Training);
        if (!capability.IsSuccess) return capability.FailAs<string, AdapterDto>();
        var dataset = await datasets.FirstOrDefaultAsync(new DatasetByIdSpec(request.DatasetId), ct);
        if (dataset is null) return Result<AdapterDto>.NotFound($"There is no dataset {request.DatasetId}.");
        if (request.DatasetHash is { } hash && !string.Equals(hash, dataset.ContentHash, StringComparison.OrdinalIgnoreCase))
            return Result<AdapterDto>.Conflict("The adapter was trained on other data than this dataset version (the hash differs).");
        if (dataset.ConsentLevel != TrainingConsent.OwnAdapter && dataset.ConsentLevel != TrainingConsent.Contribute)
            return Result<AdapterDto>.Invalid(new ValidationError(nameof(request.DatasetId), "The dataset is not for training."));
        // A tenant's own adapter is trained on that tenant's data: its consent must still allow at least own-adapter.
        var consent = await TrainingRules.CurrentConsentAsync(settings, ct);
        if (consent < TrainingConsent.OwnAdapter)
            return Result<AdapterDto>.Forbidden("The tenant's training consent is none: no adapter is registered.");
        // A shared adapter was trained on other tenants' data too: only a tenant that contributes now may have it.
        if (request.Sources is not null && consent < TrainingConsent.Contribute)
            return Result<AdapterDto>.Forbidden("A shared adapter is for contributing tenants only: the tenant's training consent is not contribute.");
        if ((await adapters.ListAsync(new AdaptersSpec(), ct)).Any(a => a.ServingModel == request.ServingModel))
            return Result<AdapterDto>.Conflict($"An adapter is already served as '{request.ServingModel}'.");
        try
        {
            var by = access.UserId ?? "trainer";
            var adapter = request.Sources is { } sources
                ? AdapterVersion.RegisterShared(request.Capability, request.BaseModel, request.ServingModel, dataset, sources, by, clock.GetUtcNow())
                : AdapterVersion.Register(request.Capability, request.BaseModel, request.ServingModel, dataset, by, clock.GetUtcNow());
            await store.AddAsync(adapter, ct);
            return AdapterDto.From(adapter);
        }
        catch (DomainException e)
        {
            return Result<AdapterDto>.Invalid(new ValidationError("adapter", e.Message));
        }
    }
}

public sealed record ListAdaptersQuery(string? Capability) : IQuery<Result<IReadOnlyList<AdapterDto>>>;

public sealed class ListAdaptersHandler(IReadRepository<AdapterVersion> adapters) : IQueryHandler<ListAdaptersQuery, Result<IReadOnlyList<AdapterDto>>>
{
    public async ValueTask<Result<IReadOnlyList<AdapterDto>>> Handle(ListAdaptersQuery query, CancellationToken ct) =>
        Result<IReadOnlyList<AdapterDto>>.Success((await adapters.ListAsync(new AdaptersSpec(query.Capability), ct)).Select(AdapterDto.From).ToList());
}

// ---- eval reports and the gate ------------------------------------------------------------------------------------------

/// <summary>The body of <c>POST /training/adapters/{id}/eval</c>: one model's scores on the fixed set, per culture.</summary>
public sealed record EvalReportRequest(string Role, string Model, string EvalSet, string EvalSetHash, IReadOnlyDictionary<string, CultureScores> Cultures);

public sealed record EvalReportDto(int Id, int AdapterId, string Role, string Model, string EvalSet, string EvalSetHash, DateTimeOffset CreatedAt);

public sealed record ReportEvalCommand(int AdapterId, EvalReportRequest Request) : ICommand<Result<EvalReportDto>>;

public sealed class ReportEvalHandler(IReadRepository<AdapterVersion> adapters, IRepository<EvalRun> runs, IAccessScopes access, TimeProvider clock)
    : ICommandHandler<ReportEvalCommand, Result<EvalReportDto>>
{
    public async ValueTask<Result<EvalReportDto>> Handle(ReportEvalCommand command, CancellationToken ct)
    {
        var request = command.Request;
        var adapter = await adapters.FirstOrDefaultAsync(new AdapterByIdSpec(command.AdapterId), ct);
        if (adapter is null) return Result<EvalReportDto>.NotFound($"There is no adapter {command.AdapterId}.");
        if (adapter.Status != AdapterStatus.Candidate) return Result<EvalReportDto>.Conflict("Only a candidate takes eval reports.");
        if (!EvalRoles.IsKnown(request.Role)) return Result<EvalReportDto>.Invalid(new ValidationError(nameof(request.Role), "The role is 'baseline' or 'candidate'."));
        if (request.Cultures is not { Count: > 0 })
            return Result<EvalReportDto>.Invalid(new ValidationError(nameof(request.Cultures), "A report has scores for at least one culture."));
        if (request.Role == EvalRoles.Candidate && request.Model != adapter.ServingModel)
            return Result<EvalReportDto>.Invalid(new ValidationError(nameof(request.Model), $"A candidate report is for '{adapter.ServingModel}'."));
        var bad = request.Cultures.Where(p => p.Value is null || p.Value.N < 1 || !Rate(p.Value.SchemaPass) || !Rate(p.Value.LengthPass) || !Rate(p.Value.KeywordF1)
            || double.IsNaN(p.Value.P95Seconds) || p.Value.P95Seconds < 0).Select(p => p.Key).ToList();
        if (bad.Count > 0) return Result<EvalReportDto>.Invalid(new ValidationError(nameof(request.Cultures), $"Scores out of range for: {string.Join(", ", bad)}."));

        try
        {
            var run = EvalRun.Report(adapter.Id, request.Role, request.Model, request.EvalSet, request.EvalSetHash, TrainingGate.Serialize(request.Cultures),
                access.UserId ?? "trainer", clock.GetUtcNow());
            await runs.AddAsync(run, ct);
            return new EvalReportDto(run.Id, run.AdapterId, run.Role, run.Model, run.EvalSet, run.EvalSetHash, run.CreatedAt);
        }
        catch (DomainException e)
        {
            return Result<EvalReportDto>.Invalid(new ValidationError("report", e.Message));
        }
    }

    private static bool Rate(double v) => !double.IsNaN(v) && v is >= 0 and <= 1;
}

/// <summary>What the gate says about a candidate now, from the newest report of each role.</summary>
public sealed record GateView(int AdapterId, bool Passed, IReadOnlyList<string> Failures, string BaselineModel);

internal static class GateInputs
{
    /// <summary>The model a promotion would replace: the active adapter's, else the adapter's own base model.</summary>
    public static async Task<(AdapterVersion? Current, string BaselineModel)> BaselineAsync(IReadRepository<AdapterVersion> adapters, AdapterVersion adapter, CancellationToken ct)
    {
        var current = (await adapters.ListAsync(new ActiveAdapterSpec(adapter.Capability), ct)).FirstOrDefault(a => a.Id != adapter.Id);
        return (current, current?.ServingModel ?? adapter.BaseModel);
    }

    public static async Task<GateResult> RunAsync(IReadRepository<EvalRun> runs, AdapterVersion adapter, string baselineModel, GateOptions gate, CancellationToken ct)
    {
        var reports = await runs.ListAsync(new EvalRunsOfAdapterSpec(adapter.Id), ct);
        return TrainingGate.Evaluate(reports.FirstOrDefault(r => r.Role == EvalRoles.Baseline), reports.FirstOrDefault(r => r.Role == EvalRoles.Candidate),
            adapter, baselineModel, gate);
    }
}

public sealed record GetGateQuery(int AdapterId) : IQuery<Result<GateView>>;

public sealed class GetGateHandler(IReadRepository<AdapterVersion> adapters, IReadRepository<EvalRun> runs, IOptions<AiOptions> options) : IQueryHandler<GetGateQuery, Result<GateView>>
{
    public async ValueTask<Result<GateView>> Handle(GetGateQuery query, CancellationToken ct)
    {
        var adapter = await adapters.FirstOrDefaultAsync(new AdapterByIdSpec(query.AdapterId), ct);
        if (adapter is null) return Result<GateView>.NotFound($"There is no adapter {query.AdapterId}.");
        var (_, baseline) = await GateInputs.BaselineAsync(adapters, adapter, ct);
        var result = await GateInputs.RunAsync(runs, adapter, baseline, options.Value.Training.Gate, ct);
        return new GateView(adapter.Id, result.Passed, result.Failures, baseline);
    }
}

// ---- promotion, rollout, rollback ---------------------------------------------------------------------------------------

/// <summary>
/// POST /training/adapters/{id}/promote: the candidate starts serving <see cref="TrainingOptions.InitialRolloutPercent"/> % of the
/// tenant's users, <b>only if</b> the gate passes on the stored reports, the tenant's consent still allows an adapter, and the
/// dataset it was trained on still exists. The adapter now serving (if any) is replaced and remembered for rollback.
/// </summary>
public sealed record PromoteAdapterCommand(int AdapterId) : ICommand<Result<AdapterDto>>;

public sealed class PromoteAdapterHandler(IRepository<AdapterVersion> adapters, IReadRepository<AdapterVersion> adapterReads, IReadRepository<EvalRun> runs, IReadRepository<TrainingDataset> datasets,
    IReadRepository<AiSettings> settings, IOptions<AiOptions> options, TimeProvider clock) : ICommandHandler<PromoteAdapterCommand, Result<AdapterDto>>
{
    public async ValueTask<Result<AdapterDto>> Handle(PromoteAdapterCommand command, CancellationToken ct)
    {
        var adapter = await adapters.FirstOrDefaultAsync(new AdapterByIdSpec(command.AdapterId), ct);
        if (adapter is null) return Result<AdapterDto>.NotFound($"There is no adapter {command.AdapterId}.");
        if (adapter.Status != AdapterStatus.Candidate) return Result<AdapterDto>.Conflict($"The adapter is {adapter.Status.ToString().ToLowerInvariant()}; only a candidate is promoted.");
        if (await TrainingRules.CurrentConsentAsync(settings, ct) < TrainingRules.ConsentToServe(adapter))
            return Result<AdapterDto>.Forbidden(adapter.Kind == AdapterKind.Shared
                ? "A shared adapter serves contributing tenants only: the tenant's training consent is not contribute."
                : "The tenant's training consent is none: no adapter serves.");
        if (adapter.RetireBy is not null)
            return Result<AdapterDto>.Conflict("A contributor withdrew from this shared adapter: promote a version trained without that data.");
        var dataset = await datasets.FirstOrDefaultAsync(new DatasetByIdSpec(adapter.DatasetId), ct);
        if (dataset is null) return Result<AdapterDto>.Conflict("The dataset the adapter was trained on was deleted.");

        var (current, baseline) = await GateInputs.BaselineAsync(adapterReads, adapter, ct);
        var gate = await GateInputs.RunAsync(runs, adapter, baseline, options.Value.Training.Gate, ct);
        if (!gate.Passed) return Result<AdapterDto>.Conflict($"The adapter did not pass the gate: {string.Join(" ", gate.Failures)}");

        try
        {
            adapter.Promote(current, baseline, options.Value.Training.InitialRolloutPercent, clock.GetUtcNow());
        }
        catch (DomainException e)
        {
            return Result<AdapterDto>.Invalid(new ValidationError("rollout", e.Message));
        }

        if (current is not null) await adapters.UpdateAsync(current, ct);
        await adapters.UpdateAsync(adapter, ct);
        return AdapterDto.From(adapter);
    }
}

/// <summary>POST /training/adapters/{id}/rollout: widen the rollout of the active adapter (10, 50 or 100 %).</summary>
public sealed record SetRolloutCommand(int AdapterId, int Percent) : ICommand<Result<AdapterDto>>;

public sealed class SetRolloutHandler(IRepository<AdapterVersion> adapters) : ICommandHandler<SetRolloutCommand, Result<AdapterDto>>
{
    public async ValueTask<Result<AdapterDto>> Handle(SetRolloutCommand command, CancellationToken ct)
    {
        var adapter = await adapters.FirstOrDefaultAsync(new AdapterByIdSpec(command.AdapterId), ct);
        if (adapter is null) return Result<AdapterDto>.NotFound($"There is no adapter {command.AdapterId}.");
        try { adapter.SetRollout(command.Percent); }
        catch (DomainException e) { return Result<AdapterDto>.Invalid(new ValidationError("rollout", e.Message)); }
        await adapters.UpdateAsync(adapter, ct);
        return AdapterDto.From(adapter);
    }
}

/// <summary>What a rollback did: the model name that serves the capability now (null: the route's own model), and the adapter brought back.</summary>
public sealed record RollbackResult(string Capability, string? ServingModel, int RetiredAdapterId, int? RestoredAdapterId);

/// <summary>
/// POST /training/rollback/{capability}: one action. The active adapter is retired and the capability serves the model it replaced:
/// the previous adapter, back at 100 %, or the base model. Needs no gate (going back is always allowed).
/// </summary>
public sealed record RollbackCommand(string Capability) : ICommand<Result<RollbackResult>>;

public sealed class RollbackHandler(IRepository<AdapterVersion> adapters, IOptions<AiOptions> options, TimeProvider clock) : ICommandHandler<RollbackCommand, Result<RollbackResult>>
{
    public async ValueTask<Result<RollbackResult>> Handle(RollbackCommand command, CancellationToken ct)
    {
        var capability = TrainingRules.Capability(command.Capability, options.Value.Training);
        if (!capability.IsSuccess) return capability.FailAs<string, RollbackResult>();
        var active = (await adapters.ListAsync(new ActiveAdapterSpec(command.Capability), ct)).FirstOrDefault();
        if (active is null) return Result<RollbackResult>.Conflict($"No adapter is serving '{command.Capability}': nothing to roll back.");

        var now = clock.GetUtcNow();
        active.Retire(now);
        AdapterVersion? previous = null;
        if (active.PreviousAdapterId is { } id) previous = await adapters.FirstOrDefaultAsync(new AdapterByIdSpec(id), ct);
        previous?.Restore();
        await adapters.UpdateAsync(active, ct);
        if (previous is not null) await adapters.UpdateAsync(previous, ct);
        return new RollbackResult(command.Capability, previous?.ServingModel, active.Id, previous?.Id);
    }
}

// ---- shared adapters: withdrawal ----------------------------------------------------------------------------------------

/// <summary>The body of <c>POST /training/shared/withdrawals</c>: the content hash of a contributing dataset that is withdrawn.</summary>
public sealed record WithdrawSourceRequest(string Source);

/// <summary>What a withdrawal did in this tenant: the shared adapters that had the source, and when each stops serving.</summary>
public sealed record WithdrawalResult(string Source, IReadOnlyList<AdapterDto> Adapters);

/// <summary>
/// POST /training/shared/withdrawals: a contributor withdrew (its consent fell below contribute, which deletes its contribute
/// datasets). Every shared adapter of this tenant trained on that dataset gets a deadline, now + <see
/// cref="TrainingOptions.SharedWithdrawalDays"/> (an earlier deadline stays): it keeps serving until then, so a version trained
/// without that data can pass the gate and be promoted; past it, it serves no one. The trainer's tool reports withdrawals
/// (<c>sync-shared</c>); the source names a dataset, never a tenant. Repeating it changes nothing.
/// </summary>
public sealed record WithdrawSourceCommand(WithdrawSourceRequest Request) : ICommand<Result<WithdrawalResult>>;

public sealed class WithdrawSourceHandler(IRepository<AdapterVersion> adapters, IOptions<AiOptions> options, TimeProvider clock)
    : ICommandHandler<WithdrawSourceCommand, Result<WithdrawalResult>>
{
    public async ValueTask<Result<WithdrawalResult>> Handle(WithdrawSourceCommand command, CancellationToken ct)
    {
        var source = command.Request.Source?.Trim().ToLowerInvariant() ?? "";
        if (source.Length != 64 || !source.All(char.IsAsciiHexDigit))
            return Result<WithdrawalResult>.Invalid(new ValidationError(nameof(WithdrawSourceRequest.Source), "A source is a dataset's SHA-256 content hash."));
        var retireBy = clock.GetUtcNow().AddDays(Math.Max(0, options.Value.Training.SharedWithdrawalDays));
        var touched = new List<AdapterVersion>();
        foreach (var adapter in await adapters.ListAsync(new SharedAdaptersSpec(), ct))
        {
            if (!adapter.Withdraw(source, retireBy)) continue;
            await adapters.UpdateAsync(adapter, ct);
            touched.Add(adapter);
        }

        return new WithdrawalResult(source, touched.Select(AdapterDto.From).ToList());
    }
}

// ---- serving ------------------------------------------------------------------------------------------------------------

/// <summary>Asks which model name serves one user for one capability when an adapter is active (null: the route's own model).</summary>
public interface IAdapterModelSelector
{
    Task<string?> ModelForAsync(string capability, string userId, CancellationToken ct);
}

/// <summary>
/// The router's adapter lookup. Only for the capabilities that can be tuned, only while the tenant's consent <i>now</i> allows an
/// adapter (revoking consent switches the adapter off at once), and sticky per user (see <see cref="AdapterVersion.ModelFor"/>).
/// A shared adapter serves only while the tenant contributes, and not past a withdrawal deadline (then the route's own model).
/// </summary>
public sealed class AdapterModelSelector(IReadRepository<AdapterVersion> adapters, IReadRepository<AiSettings> settings, ITenantContext tenant,
    IOptions<AiOptions> options, TimeProvider clock) : IAdapterModelSelector
{
    public async Task<string?> ModelForAsync(string capability, string userId, CancellationToken ct)
    {
        if (tenant.TenantId is not { Length: > 0 } tenantId || !options.Value.Training.Capabilities.Contains(capability, StringComparer.Ordinal)) return null;
        var active = (await adapters.ListAsync(new ActiveAdapterSpec(capability), ct)).FirstOrDefault();
        if (active is null) return null;
        if (await TrainingRules.CurrentConsentAsync(settings, ct) < TrainingRules.ConsentToServe(active)) return null;
        if (!active.ServesAt(clock.GetUtcNow())) return null;
        return active.ModelFor(tenantId, userId);
    }
}
