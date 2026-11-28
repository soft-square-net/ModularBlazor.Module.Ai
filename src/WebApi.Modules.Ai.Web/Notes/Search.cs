using soft.square.net.WebApi.Modules.Ai.UseCases.Notes;
using soft.square.net.WebApi.Modules.Ai.UseCases.Notes.Search;

namespace soft.square.net.WebApi.Modules.Ai.Web.Notes;

/// <summary>GET /notes/search?text=&amp;page=&amp;pageSize=: notes whose title or body contains the text, ignoring case.</summary>
public sealed class Search : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder notes) =>
        notes.MapGet("/search", HandleAsync)
            .RequirePermission(AiPermissions.Read)
            .WithName("Ai_SearchNotes")
            .WithSummary("Notes whose title or body contains the text (at least 2 characters), ignoring case.");

    private static async Task<Results<Ok<NotePage>, ProblemHttpResult>> HandleAsync(string text, ISender sender, CancellationToken ct, int page = 1, int pageSize = 20) =>
        (await sender.Send(new SearchNotesQuery(text, page, pageSize), ct)).ToOkResult();
}
