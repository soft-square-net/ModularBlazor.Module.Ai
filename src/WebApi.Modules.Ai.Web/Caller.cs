using soft.square.net.WebApi.Contracts.Tenancy;

namespace soft.square.net.WebApi.Modules.Ai.Web;

/// <summary>
/// Who a job calls other modules as: the request's <c>Authorization</c> header and tenant. Kept in the job's memory
/// while it runs, never stored or logged.
/// </summary>
internal static class Caller
{
    public static CallerCredentials From(HttpContext context, ITenantContext tenant) =>
        new(context.Request.Headers.Authorization.ToString() is { Length: > 0 } authorization ? authorization : null, tenant.TenantId ?? "");
}
