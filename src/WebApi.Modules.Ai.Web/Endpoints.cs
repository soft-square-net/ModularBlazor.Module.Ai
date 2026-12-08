using Microsoft.AspNetCore.Mvc;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.UseCases.Analysis;
using soft.square.net.WebApi.Modules.Ai.UseCases.Behavior;
using soft.square.net.WebApi.Modules.Ai.UseCases.Shortcuts;
using soft.square.net.WebApi.Modules.Ai.UseCases.Feedback;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Compose;
using soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;
using soft.square.net.WebApi.Modules.Ai.UseCases.Formats;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Media;
using soft.square.net.WebApi.Modules.Ai.UseCases.SeoDefaults;
using soft.square.net.WebApi.Modules.Ai.UseCases.Providers;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;
using soft.square.net.WebApi.Modules.Ai.UseCases.Settings;
using soft.square.net.WebApi.Modules.Ai.UseCases.Usage;
using soft.square.net.WebApi.Modules.Ai.UseCases.Training;

namespace soft.square.net.WebApi.Modules.Ai.Web.Seo
{
    /// <summary>
    /// POST /seo/optimize: propose a post's search and sharing values. 202 with the job; its text streams as
    /// <c>ai.chunk</c> on the caller's live topic, then <c>ai.done</c>; the suggestion is at <c>/jobs/{id}/result</c>.
    /// </summary>
    public sealed class Optimize : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder seo) =>
            seo.MapPost("/optimize", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_OptimizeSeo")
                .WithSummary("Start proposing a post's seo values (202 with the job id).");

        private static async Task<Results<Accepted<JobStarted>, ProblemHttpResult>> HandleAsync(SeoRequest request, HttpContext context,
            ITenantContext tenant, ISender sender, CancellationToken ct) =>
            (await sender.Send(new StartSeoCommand(request, Caller.From(context, tenant)), ct)).ToAcceptedResult(j => $"jobs/{j.JobId}");
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Compose
{
    /// <summary>
    /// POST /compose: write (<c>compose</c>) or rewrite (<c>rephrase</c>) one text value of a post or of one of its contents. 202 with
    /// the job; the text streams as <c>ai.chunk</c> (batched; <c>seq</c> is the chunk number) on the caller's live topic, then
    /// <c>ai.done</c>; the <c>text</c> suggestion is at <c>/jobs/{id}/result</c>, never on the hub. Nothing is saved until
    /// <c>POST /compose/apply</c>.
    /// </summary>
    public sealed class Start : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder compose) =>
            compose.MapPost("", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_Compose")
                .WithSummary("Start composing or rephrasing a text value (202 with the job id).");

        private static async Task<Results<Accepted<JobStarted>, ProblemHttpResult>> HandleAsync(ComposeRequest request, HttpContext context,
            ITenantContext tenant, ISender sender, CancellationToken ct) =>
            (await sender.Send(new StartComposeCommand(request, Caller.From(context, tenant)), ct)).ToAcceptedResult(j => $"jobs/{j.JobId}");
    }

    /// <summary>
    /// GET /compose/values?postId=&amp;part=: the text values of a part (<c>prop:{key}</c> or <c>content:{id}</c>) the assistant may write,
    /// with what the caller may do to rich text. Read from Content as the caller.
    /// </summary>
    public sealed class Values : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder compose) =>
            compose.MapGet("/values", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_ComposeValues")
                .WithSummary("The text values of a part the assistant may write.");

        private static async Task<Results<Ok<IReadOnlyList<ComposeValueInfo>>, ProblemHttpResult>> HandleAsync(HttpContext context, ITenantContext tenant,
            ISender sender, CancellationToken ct, [FromQuery] int postId = 0, [FromQuery] string part = "") =>
            (await sender.Send(new ListComposeValuesQuery(postId, part, Caller.From(context, tenant)), ct)).ToOkResult();
    }

    /// <summary>
    /// POST /compose/apply: save a composed text as the editor (who may have changed it), through Content: cleaned again to the rich
    /// text right they hold, checked against the version the suggestion was made for (409 when it moved) and by Content's own rules
    /// (403 without the right to edit the value).
    /// </summary>
    public sealed class Apply : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder compose) =>
            compose.MapPost("/apply", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_ApplyCompose")
                .WithSummary("Save a composed text through Content as the editor.");

        private static async Task<Results<Ok<ComposeApplied>, ProblemHttpResult>> HandleAsync(ComposeApplyRequest request, HttpContext context,
            ITenantContext tenant, ISender sender, CancellationToken ct) =>
            (await sender.Send(new ApplyComposeCommand(request, Caller.From(context, tenant)), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Analyze
{
    /// <summary>
    /// POST /analyze: explain the studio's problems and warnings of one view (<c>mode: explain</c>, with the problems the studio's handle
    /// reported) or suggest pinned theme-token changes (<c>mode: style</c>). 202 with the job; the <c>analysis</c> or <c>layout</c>
    /// suggestion is at <c>/jobs/{id}/result</c>. Nothing is applied by the assistant.
    /// </summary>
    public sealed class Start : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder analyze) =>
            analyze.MapPost("", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_Analyze")
                .WithSummary("Start explaining a view's problems, or suggesting its style tokens (202 with the job id).");

        private static async Task<Results<Accepted<JobStarted>, ProblemHttpResult>> HandleAsync(AnalyzeRequest request, HttpContext context,
            ITenantContext tenant, ISender sender, CancellationToken ct) =>
            (await sender.Send(new StartAnalyzeCommand(request, Caller.From(context, tenant)), ct)).ToAcceptedResult(j => $"jobs/{j.JobId}");
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Formats
{
    /// <summary>
    /// POST /formats/create: create a new page format of a post kind (a display tree keyed <c>full-…</c>). 202 with the
    /// job; its text streams as <c>ai.chunk</c> on the caller's live topic, then <c>ai.done</c>; the <c>display</c>
    /// suggestion is at <c>/jobs/{id}/result</c>. Nothing is saved until the editor applies it.
    /// </summary>
    public sealed class Create : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder formats) =>
            formats.MapPost("/create", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_CreateFormat")
                .WithSummary("Start creating a page format of a post kind (202 with the job id).");

        private static async Task<Results<Accepted<JobStarted>, ProblemHttpResult>> HandleAsync(FormatRequest request, HttpContext context,
            ITenantContext tenant, ISender sender, CancellationToken ct) =>
            (await sender.Send(new StartFormatCommand(request, Caller.From(context, tenant)), ct)).ToAcceptedResult(j => $"jobs/{j.JobId}");
    }

    /// <summary>
    /// POST /formats/apply: save a created format as a DynamicFields display draft, as the caller (who needs
    /// <c>dynamicfields.displays</c> there). Checked first; never published; an existing display is never overwritten.
    /// </summary>
    public sealed class Apply : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder formats) =>
            formats.MapPost("/apply", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_ApplyFormat")
                .WithSummary("Save a created format (as proposed, or as the editor changed it) as a display draft in DynamicFields.");

        private static async Task<Results<Ok<FormatApplied>, ProblemHttpResult>> HandleAsync(FormatApplyRequest request, HttpContext context,
            ITenantContext tenant, ISender sender, CancellationToken ct) =>
            (await sender.Send(new ApplyFormatCommand(request, Caller.From(context, tenant)), ct)).ToOkResult();
    }

    /// <summary>POST /formats/{patchId}/reject: dismiss a created format (recorded for training).</summary>
    public sealed class Reject : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder formats) =>
            formats.MapPost("/{patchId}/reject", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_RejectFormat")
                .WithSummary("Dismiss a created format.");

        private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(string patchId, ISender sender, CancellationToken ct) =>
            (await sender.Send(new RejectFormatCommand(patchId), ct)).ToNoContentResult();
    }

    /// <summary>
    /// GET /formats/proposals?since=&amp;postKind=&amp;take=: the created formats and what editors did with them, in the
    /// training shape (no post text, no user ids), oldest first.
    /// </summary>
    public sealed class Proposals : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder formats) =>
            formats.MapGet("/proposals", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_ListFormatProposals")
                .WithSummary("Created formats and their dispositions (accepted, edited, rejected), for training.");

        private static async Task<Results<Ok<IReadOnlyList<FormatProposalRow>>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct,
            [FromQuery] DateTimeOffset? since = null, [FromQuery] string? postKind = null, [FromQuery] int take = 100) =>
            (await sender.Send(new ListFormatProposalsQuery(since, postKind, take), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Keywords
{
    /// <summary>
    /// GET /keywords/availability: whether "Suggest with AI" (the <c>ai</c> keyword suggester) can serve the caller now,
    /// so the editors show its button only then. Any signed-in user; it answers false without <c>ai.use</c>. Asks no model.
    /// </summary>
    public sealed class Availability : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder keywords) =>
            keywords.MapGet("/availability", HandleAsync)
                .RequireAuthorization()
                .WithName("Ai_KeywordAvailability")
                .WithSummary("Whether Suggest with AI can serve the caller (ai.use, the tenant's keywords policy, a model).");

        private static async Task<Results<Ok<KeywordAvailability>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetKeywordAvailabilityQuery(), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Media
{
    /// <summary>
    /// POST /media/describe: propose a file's texts (description, alt text, caption in Arabic and English: translated
    /// from the other language or drafted from the file's name, folders and post) and keyword names, for Media's Describe
    /// dialog. 202 with the job; the <c>media</c> and <c>keywords</c> suggestions are at <c>/jobs/{id}/result</c>. The
    /// caller must be allowed to describe the file in Media. Nothing is saved until the editor applies it there.
    /// </summary>
    public sealed class Describe : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder media) =>
            media.MapPost("/describe", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_DescribeMedia")
                .WithSummary("Start proposing a file's texts and keywords (202 with the job id).");

        private static async Task<Results<Accepted<JobStarted>, ProblemHttpResult>> HandleAsync(MediaRequest request, HttpContext context,
            ITenantContext tenant, ISender sender, CancellationToken ct) =>
            (await sender.Send(new StartMediaCommand(request, Caller.From(context, tenant)), ct)).ToAcceptedResult(j => $"jobs/{j.JobId}");
    }

    /// <summary>
    /// GET /media/availability: whether "Suggest with AI" can describe files for the caller now, so Media shows its
    /// button only then. Any signed-in user; it answers false without <c>ai.use</c>. Asks no model.
    /// </summary>
    public sealed class Availability : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder media) =>
            media.MapGet("/availability", HandleAsync)
                .RequireAuthorization()
                .WithName("Ai_MediaAvailability")
                .WithSummary("Whether Suggest with AI can describe files for the caller (ai.use, the tenant's media policy, a model).");

        private static async Task<Results<Ok<KeywordAvailability>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetMediaAvailabilityQuery(), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.SeoDefaults
{
    /// <summary>
    /// POST /seo-defaults/suggest: propose better search and sharing templates of a post kind (title, description, share
    /// title and description, with DynamicFields' tokens), for DynamicFields' field builder. 202 with the job; the
    /// <c>seoDefaults</c> suggestion is at <c>/jobs/{id}/result</c>. The caller must be able to read the kind. Nothing is
    /// saved until the editor uses the proposals in the builder.
    /// </summary>
    public sealed class Suggest : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPost("/suggest", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_SuggestSeoDefaults")
                .WithSummary("Start proposing a post kind's search and sharing templates (202 with the job id).");

        private static async Task<Results<Accepted<JobStarted>, ProblemHttpResult>> HandleAsync(SeoDefaultsRequest request, HttpContext context,
            ITenantContext tenant, ISender sender, CancellationToken ct) =>
            (await sender.Send(new StartSeoDefaultsCommand(request, Caller.From(context, tenant)), ct)).ToAcceptedResult(j => $"jobs/{j.JobId}");
    }

    /// <summary>
    /// GET /seo-defaults/availability: whether "Suggest with AI" can propose templates for the caller now, so the builder
    /// shows its button only then. Any signed-in user; it answers false without <c>ai.use</c>. Asks no model.
    /// </summary>
    public sealed class Availability : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/availability", HandleAsync)
                .RequireAuthorization()
                .WithName("Ai_SeoDefaultsAvailability")
                .WithSummary("Whether Suggest with AI can propose a kind's search and sharing templates (ai.use, the tenant's policy, a model).");

        private static async Task<Results<Ok<KeywordAvailability>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetSeoDefaultsAvailabilityQuery(), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Jobs
{
    /// <summary>GET /jobs/{id}?after=n: the job's state and the text chunks after the n-th (catch-up after a gap or a reconnect).</summary>
    public sealed class Get : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder jobs) =>
            jobs.MapGet("/{id}", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_GetJob")
                .WithSummary("A job of the caller's, with its streamed text after the given chunk.");

        private static async Task<Results<Ok<JobView>, ProblemHttpResult>> HandleAsync(string id, ISender sender, CancellationToken ct, int after = 0) =>
            (await sender.Send(new GetJobQuery(id, after), ct)).ToOkResult();
    }

    /// <summary>GET /jobs/{id}/result: the suggestions and issues of a finished job (409 while it runs).</summary>
    public sealed class GetResult : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder jobs) =>
            jobs.MapGet("/{id}/result", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_GetJobResult")
                .WithSummary("The suggestions of a finished job.");

        private static async Task<Results<Ok<AiJobResult>, ProblemHttpResult>> HandleAsync(string id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetJobResultQuery(id), ct)).ToOkResult();
    }

    /// <summary>POST /jobs/{id}/cancel: stop a job (the panel closing does this too).</summary>
    public sealed class Cancel : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder jobs) =>
            jobs.MapPost("/{id}/cancel", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_CancelJob")
                .WithSummary("Stop one of the caller's jobs.");

        private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(string id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new CancelJobCommand(id), ct)).ToNoContentResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Providers
{
    /// <summary>The body of a version check (secret removal).</summary>
    public sealed record VersionBody(int Version);

    /// <summary>The body of a provider change: the version the caller read, and the fields.</summary>
    public sealed record ProviderChange(int Version, ProviderFields Fields);

    /// <summary>The body of a key change. The key is encrypted at once and never returned.</summary>
    public sealed record SecretBody(int Version, string Secret);

    /// <summary>GET /providers: the tenant's providers, without their keys.</summary>
    public sealed class List : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder providers) =>
            providers.MapGet("/", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_ListProviders")
                .WithSummary("The tenant's model providers (keys are never returned, only their last characters).");

        private static async Task<Results<Ok<IReadOnlyList<ProviderDto>>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
            (await sender.Send(new ListProvidersQuery(), ct)).ToOkResult();
    }

    /// <summary>POST /providers: add a provider (its key is set separately).</summary>
    public sealed class Create : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder providers) =>
            providers.MapPost("/", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_CreateProvider")
                .WithSummary("Add a model provider.");

        private static async Task<Results<Created<ProviderDto>, ProblemHttpResult>> HandleAsync(ProviderFields fields, ISender sender, CancellationToken ct) =>
            (await sender.Send(new CreateProviderCommand(fields), ct)).ToCreatedResult(p => $"providers/{p.Id}");
    }

    /// <summary>PUT /providers/{id}: change a provider's fields (409 when it changed since the caller read it).</summary>
    public sealed class Update : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder providers) =>
            providers.MapPut("/{id:int}", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_UpdateProvider")
                .WithSummary("Change a model provider.");

        private static async Task<Results<Ok<ProviderDto>, ProblemHttpResult>> HandleAsync(int id, ProviderChange change, ISender sender, CancellationToken ct) =>
            (await sender.Send(new UpdateProviderCommand(id, change.Version, change.Fields), ct)).ToOkResult();
    }

    /// <summary>DELETE /providers/{id}: delete a provider; policies that named it go back to local.</summary>
    public sealed class Delete : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder providers) =>
            providers.MapDelete("/{id:int}", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_DeleteProvider")
                .WithSummary("Delete a model provider.");

        private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(int id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new DeleteProviderCommand(id), ct)).ToNoContentResult();
    }

    /// <summary>PUT /providers/{id}/secret: set or replace the API key (write-only).</summary>
    public sealed class SetSecret : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder providers) =>
            providers.MapPut("/{id:int}/secret", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_SetProviderSecret")
                .WithSummary("Set a provider's API key; it is encrypted and never returned.");

        private static async Task<Results<Ok<ProviderDto>, ProblemHttpResult>> HandleAsync(int id, SecretBody body, ISender sender, CancellationToken ct) =>
            (await sender.Send(new SetProviderSecretCommand(id, body.Version, body.Secret), ct)).ToOkResult();
    }

    /// <summary>POST /providers/{id}/secret/clear: remove the API key.</summary>
    public sealed class ClearSecret : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder providers) =>
            providers.MapPost("/{id:int}/secret/clear", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_ClearProviderSecret")
                .WithSummary("Remove a provider's API key.");

        private static async Task<Results<Ok<ProviderDto>, ProblemHttpResult>> HandleAsync(int id, VersionBody body, ISender sender, CancellationToken ct) =>
            (await sender.Send(new ClearProviderSecretCommand(id, body.Version), ct)).ToOkResult();
    }

    /// <summary>POST /providers/{id}/test: one tiny real call to the provider.</summary>
    public sealed class Test : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder providers) =>
            providers.MapPost("/{id:int}/test", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_TestProvider")
                .WithSummary("Check that a provider answers.");

        private static async Task<Results<Ok<ProviderTestResult>, ProblemHttpResult>> HandleAsync(int id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new TestProviderCommand(id), ct)).ToOkResult();
    }

    /// <summary>POST /providers/default/test: one tiny real call to the operator's Ollama.</summary>
    public sealed class TestDefault : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder providers) =>
            providers.MapPost("/default/test", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_TestDefaultProvider")
                .WithSummary("Check that the default local model answers.");

        private static async Task<Results<Ok<ProviderTestResult>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
            (await sender.Send(new TestProviderCommand(null), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Settings
{
    /// <summary>GET /settings: the tenant's lock, budget and policies (every capability listed).</summary>
    public sealed class Get : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder settings) =>
            settings.MapGet("/", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_GetSettings")
                .WithSummary("The tenant's AI settings.");

        private static async Task<Results<Ok<SettingsDto>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetSettingsQuery(), ct)).ToOkResult();
    }

    /// <summary>The body of PUT /settings.</summary>
    public sealed record SettingsChange(int Version, bool LocalOnly, long? MonthlyExternalTokenBudget, IReadOnlyList<PolicyDto> Policies,
        bool LearnFromFeedback = true, TrainingConsent TrainingConsent = TrainingConsent.None, IReadOnlyList<string>? AllowedRegions = null,
        bool TrackBehavior = true);

    /// <summary>PUT /settings: save the tenant's settings (409 when they changed since the caller read them).</summary>
    public sealed class Update : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder settings) =>
            settings.MapPut("/", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_UpdateSettings")
                .WithSummary("Save the tenant's AI settings.");

        private static async Task<Results<Ok<SettingsDto>, ProblemHttpResult>> HandleAsync(SettingsChange change, ISender sender, CancellationToken ct) =>
            (await sender.Send(new UpdateSettingsCommand(change.Version, change.LocalOnly, change.MonthlyExternalTokenBudget, change.Policies,
                change.LearnFromFeedback, change.TrainingConsent, change.AllowedRegions, change.TrackBehavior), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Usage
{
    /// <summary>GET /usage?year=&amp;month=: a month's usage by capability and model (default: this month).</summary>
    public sealed class Get : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder usage) =>
            usage.MapGet("/", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_GetUsage")
                .WithSummary("The tenant's AI usage in one month.");

        private static async Task<Results<Ok<UsageSummary>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct,
            [FromQuery] int? year = null, [FromQuery] int? month = null) =>
            (await sender.Send(new GetUsageQuery(year, month), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.DeepReview
{
    /// <summary>
    /// POST /deep-review/{capability} with <c>{ "request": … }</c>: the same request as the capability's own start route (<c>seo</c>, <c>compose</c>,
    /// <c>analyze</c>), served by the tenant's external provider on purpose. Needs <c>ai.escalate</c>; 403 when the tenant's policy,
    /// the local-only lock, the provider, its region or the budget does not allow it (it is never served locally instead). 202
    /// with the job, like any other.
    /// </summary>
    public sealed class Start : IEndpoint
    {
        /// <summary>The body: <see cref="Request"/> is the capability's own request, exactly as its start route takes it.</summary>
        public sealed record DeepReviewBody(System.Text.Json.JsonElement Request);

        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPost("/{capability}", HandleAsync)
                .RequirePermission(AiPermissions.Escalate)
                .WithName("Ai_DeepReview")
                .WithSummary("Start a Deep review: the capability, served by the external provider on purpose (202 with the job id).");

        private static async Task<Results<Accepted<JobStarted>, ProblemHttpResult>> HandleAsync(string capability, DeepReviewBody body,
            HttpContext context, ITenantContext tenant, ISender sender, CancellationToken ct) =>
            (await sender.Send(new StartDeepReviewCommand(capability, body.Request, Caller.From(context, tenant)), ct)).ToAcceptedResult(j => $"jobs/{j.JobId}");
    }

    /// <summary>GET /deep-review/availability: for each capability a Deep review runs, whether the caller may ask for one now, and why not.</summary>
    public sealed class Availability : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/availability", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_DeepReviewAvailability")
                .WithSummary("Whether a Deep review is possible now, per capability.");

        private static async Task<Results<Ok<IReadOnlyList<DeepReviewAvailability>>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetDeepReviewAvailabilityQuery(), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Feedback
{
    /// <summary>
    /// POST /feedback: the editor applied (with the values kept) or dismissed a suggestion of a finished job. Recorded for few-shot
    /// examples when the tenant has feedback on, with its training consent at that moment; nothing is recorded when it is off.
    /// </summary>
    public sealed class Record : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPost("/", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_RecordFeedback")
                .WithSummary("Record what the editor did with a suggestion.");

        private static async Task<Results<Ok<FeedbackResult>, ProblemHttpResult>> HandleAsync(FeedbackRequest request, ISender sender, CancellationToken ct) =>
            (await sender.Send(new RecordFeedbackCommand(request), ct)).ToOkResult();
    }

    /// <summary>DELETE /feedback: delete everything recorded for the tenant (its examples go with it); returns how many.</summary>
    public sealed class Delete : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapDelete("/", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_DeleteFeedback")
                .WithSummary("Delete the tenant's recorded feedback.");

        private static async Task<Results<Ok<int>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
            (await sender.Send(new DeleteFeedbackCommand(), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Behavior
{
    /// <summary>
    /// POST /behavior: the studio events the panel saw (view switched, selection changed, shortcut used). Stored only while the
    /// tenant has tracking on and the caller has not opted out; otherwise 200 with <c>recorded: 0</c> and the reason. An event is a
    /// type and at most one token from a closed list, never text.
    /// </summary>
    public sealed class Record : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPost("/", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_RecordBehavior")
                .WithSummary("Record the studio's behavior events of the caller (only while tracking is on for them).");

        private static async Task<Results<Ok<BehaviorRecorded>, ProblemHttpResult>> HandleAsync(RecordBehaviorRequest request, ISender sender, CancellationToken ct) =>
            (await sender.Send(new RecordBehaviorCommand(request), ct)).ToOkResult();
    }

    /// <summary>GET /behavior/privacy: whether the caller's behavior is recorded, who decided, how long it is kept and how much is stored.</summary>
    public sealed class GetPrivacy : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/privacy", HandleAsync)
                .RequireAuthorization()
                .WithName("Ai_GetBehaviorPrivacy")
                .WithSummary("The caller's behavior tracking state.");

        private static async Task<Results<Ok<BehaviorPrivacy>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetBehaviorPrivacyQuery(), ct)).ToOkResult();
    }

    /// <summary>The body of PUT /behavior/privacy.</summary>
    public sealed record OptOutBody(bool OptedOut);

    /// <summary>PUT /behavior/privacy: the caller opts out or back in (opting out deletes their stored events).</summary>
    public sealed class SetPrivacy : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPut("/privacy", HandleAsync)
                .RequireAuthorization()
                .WithName("Ai_SetBehaviorOptOut")
                .WithSummary("Opt out of (or back into) behavior tracking.");

        private static async Task<Results<Ok<BehaviorPrivacy>, ProblemHttpResult>> HandleAsync(OptOutBody body, ISender sender, CancellationToken ct) =>
            (await sender.Send(new SetBehaviorOptOutCommand(body.OptedOut), ct)).ToOkResult();
    }

    /// <summary>GET /behavior/mine?take=: the caller's own newest events (managers see team members' on the team routes).</summary>
    public sealed class ListMine : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/mine", HandleAsync)
                .RequireAuthorization()
                .WithName("Ai_ListMyBehavior")
                .WithSummary("The caller's own stored behavior events.");

        private static async Task<Results<Ok<IReadOnlyList<BehaviorEventView>>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct,
            [FromQuery] int take = 100) =>
            (await sender.Send(new ListMyBehaviorQuery(take), ct)).ToOkResult();
    }

    /// <summary>DELETE /behavior/mine: the caller deletes all their stored events; returns how many.</summary>
    public sealed class DeleteMine : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapDelete("/mine", HandleAsync)
                .RequireAuthorization()
                .WithName("Ai_DeleteMyBehavior")
                .WithSummary("Delete the caller's stored behavior events.");

        private static async Task<Results<Ok<int>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
            (await sender.Send(new DeleteMyBehaviorCommand(), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Behavior
{
    /// <summary>
    /// GET /behavior/team: the people the caller manages (current members of the units where they hold <c>ai.behavior.team</c>, and
    /// of the units below them, from Organization) with how many events are stored about each. 403 without a team grant.
    /// </summary>
    public sealed class ListTeam : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/team", HandleAsync)
                .RequirePermission(AiPermissions.BehaviorTeam)
                .WithName("Ai_ListTeamBehavior")
                .WithSummary("The people the caller manages and how much behavior is stored about each.");

        private static async Task<Results<Ok<IReadOnlyList<TeamMemberBehavior>>, ProblemHttpResult>> HandleAsync(HttpContext context, ITenantContext tenant,
            ISender sender, CancellationToken ct) =>
            (await sender.Send(new ListTeamBehaviorQuery(Caller.From(context, tenant)), ct)).ToOkResult();
    }

    /// <summary>GET /behavior/team/{userId}/events?take=: one team member's newest events. 403 when the person is not in the caller's team.</summary>
    public sealed class ListTeamMember : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/team/{userId}/events", HandleAsync)
                .RequirePermission(AiPermissions.BehaviorTeam)
                .WithName("Ai_ListTeamMemberBehavior")
                .WithSummary("One team member's stored behavior events (only for a person in the caller's team).");

        private static async Task<Results<Ok<IReadOnlyList<BehaviorEventView>>, ProblemHttpResult>> HandleAsync(string userId, HttpContext context,
            ITenantContext tenant, ISender sender, CancellationToken ct, [FromQuery] int take = 100) =>
            (await sender.Send(new ListTeamMemberBehaviorQuery(userId, Caller.From(context, tenant), take), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Shortcuts
{
    /// <summary>
    /// GET /shortcuts/next?postKind=&amp;view=: the assistant actions to offer next as chips, adapted to the caller's desk (the role and
    /// unit of their running shift in Shifts), the view, and their own recent use while tracking is on for them.
    /// </summary>
    public sealed class Next : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/next", HandleAsync)
                .RequirePermission(AiPermissions.Use)
                .WithName("Ai_NextShortcuts")
                .WithSummary("The next assistant actions to offer, for the caller's desk.");

        private static async Task<Results<Ok<NextShortcuts>, ProblemHttpResult>> HandleAsync(HttpContext context, ITenantContext tenant, ISender sender,
            CancellationToken ct, [FromQuery] string? postKind = null, [FromQuery] string? view = null) =>
            (await sender.Send(new GetNextShortcutsQuery(postKind, view, Caller.From(context, tenant)), ct)).ToOkResult();
    }
}

namespace soft.square.net.WebApi.Modules.Ai.Web.Training
{
    // The interface between Module.Ai and the training tool (docs/training-interface.md): the trainer reads the status, a dataset's
    // manifest and pairs, then registers the adapter it made and reports eval results. The tenant admin makes datasets, promotes,
    // widens the rollout and rolls back. Nothing here starts a training run.

    /// <summary>GET /training/status: the off-hours window, the tenant's consent, what could be trained, what serves now.</summary>
    public sealed class Status : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/status", HandleAsync)
                .RequirePermission(AiPermissions.Train, AiPermissions.Configure)
                .WithName("Ai_TrainingStatus")
                .WithSummary("The training window, the tenant's consent and what could be trained.");

        private static async Task<Results<Ok<TrainingStatus>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetTrainingStatusQuery(), ct)).ToOkResult();
    }

    /// <summary>POST /training/datasets: make the next dataset version from the tenant's feedback (only records whose consent allowed it).</summary>
    public sealed class CreateDataset : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPost("/datasets", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_CreateDataset")
                .WithSummary("Export the tenant's feedback as a new, immutable dataset version.");

        private static async Task<Results<Created<DatasetSummary>, ProblemHttpResult>> HandleAsync(CreateDatasetRequest request, HttpContext context,
            ITenantContext tenant, ISender sender, CancellationToken ct) =>
            (await sender.Send(new CreateDatasetCommand(request, Caller.From(context, tenant)), ct)).ToCreatedResult(d => $"datasets/{d.Id}");
    }

    public sealed class ListDatasets : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/datasets", HandleAsync)
                .RequirePermission(AiPermissions.Train, AiPermissions.Configure)
                .WithName("Ai_ListDatasets")
                .WithSummary("The tenant's dataset versions, newest first.");

        private static async Task<Results<Ok<IReadOnlyList<DatasetSummary>>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct,
            [FromQuery] string? capability = null) =>
            (await sender.Send(new ListDatasetsQuery(capability), ct)).ToOkResult();
    }

    /// <summary>GET /training/datasets/{id}/manifest: the manifest (JSON).</summary>
    public sealed class DatasetManifest : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/datasets/{id:int}/manifest", HandleAsync)
                .RequirePermission(AiPermissions.Train, AiPermissions.Configure)
                .WithName("Ai_DatasetManifest")
                .WithSummary("A dataset's manifest (JSON).");

        private static async Task<Results<ContentHttpResult, ProblemHttpResult>> HandleAsync(int id, ISender sender, CancellationToken ct)
        {
            var result = await sender.Send(new GetDatasetPartQuery(id, Data: false), ct);
            return result.IsSuccess ? TypedResults.Text(result.Value, "application/json") : result.ToProblem();
        }
    }

    /// <summary>GET /training/datasets/{id}/data: the pairs (JSON lines); refused when the tenant's consent no longer allows it.</summary>
    public sealed class DatasetData : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/datasets/{id:int}/data", HandleAsync)
                .RequirePermission(AiPermissions.Train)
                .WithName("Ai_DatasetData")
                .WithSummary("A dataset's pairs (JSON lines).");

        private static async Task<Results<ContentHttpResult, ProblemHttpResult>> HandleAsync(int id, ISender sender, CancellationToken ct)
        {
            var result = await sender.Send(new GetDatasetPartQuery(id, Data: true), ct);
            return result.IsSuccess ? TypedResults.Text(result.Value, "application/x-ndjson") : result.ToProblem();
        }
    }

    public sealed class DeleteDataset : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapDelete("/datasets/{id:int}", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_DeleteDataset")
                .WithSummary("Delete a dataset (refused while a candidate or active adapter was trained on it).");

        private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(int id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new DeleteDatasetCommand(id), ct)).ToNoContentResult();
    }

    /// <summary>POST /training/adapters: the trainer registers the adapter it made (a candidate, serving nobody).</summary>
    public sealed class RegisterAdapter : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPost("/adapters", HandleAsync)
                .RequirePermission(AiPermissions.Train)
                .WithName("Ai_RegisterAdapter")
                .WithSummary("Register a trained adapter as a candidate.");

        private static async Task<Results<Created<AdapterDto>, ProblemHttpResult>> HandleAsync(RegisterAdapterRequest request, ISender sender, CancellationToken ct) =>
            (await sender.Send(new RegisterAdapterCommand(request), ct)).ToCreatedResult(a => $"adapters/{a.Id}");
    }

    public sealed class ListAdapters : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/adapters", HandleAsync)
                .RequirePermission(AiPermissions.Train, AiPermissions.Configure)
                .WithName("Ai_ListAdapters")
                .WithSummary("The tenant's adapters, newest first.");

        private static async Task<Results<Ok<IReadOnlyList<AdapterDto>>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct,
            [FromQuery] string? capability = null) =>
            (await sender.Send(new ListAdaptersQuery(capability), ct)).ToOkResult();
    }

    /// <summary>POST /training/adapters/{id}/eval: report one model's scores on the fixed eval set (baseline or candidate).</summary>
    public sealed class ReportEval : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPost("/adapters/{id:int}/eval", HandleAsync)
                .RequirePermission(AiPermissions.Train)
                .WithName("Ai_ReportEval")
                .WithSummary("Report eval scores for an adapter or the model it would replace.");

        private static async Task<Results<Created<EvalReportDto>, ProblemHttpResult>> HandleAsync(int id, EvalReportRequest request, ISender sender, CancellationToken ct) =>
            (await sender.Send(new ReportEvalCommand(id, request), ct)).ToCreatedResult(r => $"adapters/{r.AdapterId}/gate");
    }

    /// <summary>GET /training/adapters/{id}/gate: what the promotion gate says now, and why.</summary>
    public sealed class Gate : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapGet("/adapters/{id:int}/gate", HandleAsync)
                .RequirePermission(AiPermissions.Train, AiPermissions.Configure)
                .WithName("Ai_AdapterGate")
                .WithSummary("The promotion gate's verdict for an adapter.");

        private static async Task<Results<Ok<GateView>, ProblemHttpResult>> HandleAsync(int id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetGateQuery(id), ct)).ToOkResult();
    }

    /// <summary>POST /training/adapters/{id}/promote: serve the candidate to a first share of users, only if it passes the gate (409 with the reasons if not).</summary>
    public sealed class Promote : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPost("/adapters/{id:int}/promote", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_PromoteAdapter")
                .WithSummary("Promote a candidate adapter (only if the gate passes).");

        private static async Task<Results<Ok<AdapterDto>, ProblemHttpResult>> HandleAsync(int id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new PromoteAdapterCommand(id), ct)).ToOkResult();
    }

    public sealed record RolloutChange(int Percent);

    /// <summary>POST /training/adapters/{id}/rollout: widen the rollout to 10, 50 or 100 %.</summary>
    public sealed class Rollout : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPost("/adapters/{id:int}/rollout", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_SetRollout")
                .WithSummary("Widen the share of users an active adapter serves.");

        private static async Task<Results<Ok<AdapterDto>, ProblemHttpResult>> HandleAsync(int id, RolloutChange change, ISender sender, CancellationToken ct) =>
            (await sender.Send(new SetRolloutCommand(id, change.Percent), ct)).ToOkResult();
    }

    /// <summary>POST /training/rollback/{capability}: one action back to the model name that served before the active adapter.</summary>
    public sealed class Rollback : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPost("/rollback/{capability}", HandleAsync)
                .RequirePermission(AiPermissions.Configure)
                .WithName("Ai_RollbackAdapter")
                .WithSummary("Roll the capability back to the model that served before the active adapter.");

        private static async Task<Results<Ok<RollbackResult>, ProblemHttpResult>> HandleAsync(string capability, ISender sender, CancellationToken ct) =>
            (await sender.Send(new RollbackCommand(capability), ct)).ToOkResult();
    }

    /// <summary>
    /// POST /training/shared/withdrawals: a contributing dataset (by its content hash) was withdrawn; the shared adapters trained
    /// on it stop serving at a deadline (<c>Ai:Training:SharedWithdrawalDays</c>). Sent by the trainer's tool to each other contributor.
    /// </summary>
    public sealed class WithdrawSource : IEndpoint
    {
        public static RouteHandlerBuilder Map(IEndpointRouteBuilder group) =>
            group.MapPost("/shared/withdrawals", HandleAsync)
                .RequirePermission(AiPermissions.Train)
                .WithName("Ai_WithdrawSharedSource")
                .WithSummary("Report a withdrawn contributor dataset: its shared adapters get a retire-by deadline.");

        private static async Task<Results<Ok<WithdrawalResult>, ProblemHttpResult>> HandleAsync(WithdrawSourceRequest request, ISender sender, CancellationToken ct) =>
            (await sender.Send(new WithdrawSourceCommand(request), ct)).ToOkResult();
    }
}
