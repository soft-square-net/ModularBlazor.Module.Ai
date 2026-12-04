using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;

/// <summary>
/// Whether "Suggest with AI" can serve the caller now, for the user interfaces that show the button (Module.Seo's panel,
/// DynamicFields' Keyword picker): no button when it cannot. <see cref="Reason"/>: <c>not-allowed</c> (no
/// <c>ai.use</c>), <c>off</c> (the tenant turned keyword suggestions off), <c>no-model</c> (no model is configured).
/// Asks no model.
/// </summary>
public sealed record KeywordAvailability(bool Available, string? Reason = null)
{
    public const string NotAllowed = "not-allowed";
    public const string Off = "off";
    public const string NoModel = "no-model";

    /// <summary>Whether <paramref name="capability"/> can serve the caller now (shared by the availability endpoints).</summary>
    public static async Task<Result<KeywordAvailability>> CheckAsync(AiRouter router, IAccessScopes access, string capability, CancellationToken ct)
    {
        if (access.UserId is not { Length: > 0 }) return Result<KeywordAvailability>.Unauthorized();
        if (!await access.HasPermissionAsync(AiPermissions.Use, ct)) return new KeywordAvailability(false, NotAllowed);

        var route = await router.RouteAsync(capability, ct);
        return route.Status switch
        {
            ResultStatus.Ok => new KeywordAvailability(true),
            ResultStatus.Forbidden => new KeywordAvailability(false, Off),
            _ => new KeywordAvailability(false, NoModel)
        };
    }
}

/// <summary>GET /keywords/availability.</summary>
public sealed record GetKeywordAvailabilityQuery : IQuery<Result<KeywordAvailability>>;

public sealed class GetKeywordAvailabilityHandler(AiRouter router, IAccessScopes access)
    : IQueryHandler<GetKeywordAvailabilityQuery, Result<KeywordAvailability>>
{
    public async ValueTask<Result<KeywordAvailability>> Handle(GetKeywordAvailabilityQuery query, CancellationToken ct) =>
        await KeywordAvailability.CheckAsync(router, access, Capabilities.Keywords, ct);
}
