using Carter;

namespace soft.square.net.WebApi.Modules.Ai.Web;

/// <summary>
/// The module's route table, and its only Carter module (the runtime maps the Carter modules of the entry assembly,
/// under <c>/api/ai</c>). Every endpoint is listed here once, in the order of the OpenAPI document. A new
/// endpoint: add its file under the resource folder, then one line here.
/// </summary>
public sealed class AiRoutes : ICarterModule
{
    public void AddRoutes(IEndpointRouteBuilder app)
    {
        // Problem details for domain rules and lost races, on the module's own groups (module code, unloads with it).
        var seo = app.MapGroup("/seo").WithTags("SEO").AddEndpointFilter<AiProblemsFilter>();
        Seo.Optimize.Map(seo);

        var compose = app.MapGroup("/compose").WithTags("Compose").AddEndpointFilter<AiProblemsFilter>();
        Compose.Start.Map(compose);
        Compose.Values.Map(compose);
        Compose.Apply.Map(compose);

        var analyze = app.MapGroup("/analyze").WithTags("Analyze").AddEndpointFilter<AiProblemsFilter>();
        Analyze.Start.Map(analyze);

        var keywords = app.MapGroup("/keywords").WithTags("Keywords").AddEndpointFilter<AiProblemsFilter>();
        Keywords.Availability.Map(keywords);

        var formats = app.MapGroup("/formats").WithTags("Formats").AddEndpointFilter<AiProblemsFilter>();
        Formats.Create.Map(formats);
        Formats.Apply.Map(formats);
        Formats.Reject.Map(formats);
        Formats.Proposals.Map(formats);

        var media = app.MapGroup("/media").WithTags("Media").AddEndpointFilter<AiProblemsFilter>();
        Media.Describe.Map(media);
        Media.Availability.Map(media);

        var seoDefaults = app.MapGroup("/seo-defaults").WithTags("SeoDefaults").AddEndpointFilter<AiProblemsFilter>();
        SeoDefaults.Suggest.Map(seoDefaults);
        SeoDefaults.Availability.Map(seoDefaults);

        var jobs = app.MapGroup("/jobs").WithTags("Jobs").AddEndpointFilter<AiProblemsFilter>();
        Jobs.Get.Map(jobs);
        Jobs.GetResult.Map(jobs);
        Jobs.Cancel.Map(jobs);

        var deepReview = app.MapGroup("/deep-review").WithTags("DeepReview").AddEndpointFilter<AiProblemsFilter>();
        DeepReview.Availability.Map(deepReview);
        DeepReview.Start.Map(deepReview);

        var feedback = app.MapGroup("/feedback").WithTags("Feedback").AddEndpointFilter<AiProblemsFilter>();
        Feedback.Record.Map(feedback);
        Feedback.Delete.Map(feedback);

        var behavior = app.MapGroup("/behavior").WithTags("Behavior").AddEndpointFilter<AiProblemsFilter>();
        Behavior.Record.Map(behavior);
        Behavior.GetPrivacy.Map(behavior);
        Behavior.SetPrivacy.Map(behavior);
        Behavior.ListMine.Map(behavior);
        Behavior.DeleteMine.Map(behavior);
        Behavior.ListTeam.Map(behavior);
        Behavior.ListTeamMember.Map(behavior);

        var training = app.MapGroup("/training").WithTags("Training").AddEndpointFilter<AiProblemsFilter>();
        Training.Status.Map(training);
        Training.CreateDataset.Map(training);
        Training.ListDatasets.Map(training);
        Training.DatasetManifest.Map(training);
        Training.DatasetData.Map(training);
        Training.DeleteDataset.Map(training);
        Training.RegisterAdapter.Map(training);
        Training.ListAdapters.Map(training);
        Training.ReportEval.Map(training);
        Training.Gate.Map(training);
        Training.Promote.Map(training);
        Training.Rollout.Map(training);
        Training.Rollback.Map(training);
        Training.WithdrawSource.Map(training);

        var shortcuts = app.MapGroup("/shortcuts").WithTags("Shortcuts").AddEndpointFilter<AiProblemsFilter>();
        Shortcuts.Next.Map(shortcuts);

        var providers = app.MapGroup("/providers").WithTags("Providers").AddEndpointFilter<AiProblemsFilter>();
        Providers.List.Map(providers);
        Providers.Create.Map(providers);
        Providers.Update.Map(providers);
        Providers.Delete.Map(providers);
        Providers.SetSecret.Map(providers);
        Providers.ClearSecret.Map(providers);
        Providers.Test.Map(providers);
        Providers.TestDefault.Map(providers);

        var settings = app.MapGroup("/settings").WithTags("Settings").AddEndpointFilter<AiProblemsFilter>();
        Settings.Get.Map(settings);
        Settings.Update.Map(settings);

        var usage = app.MapGroup("/usage").WithTags("Usage").AddEndpointFilter<AiProblemsFilter>();
        Usage.Get.Map(usage);
    }
}
