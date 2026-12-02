using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;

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

/// <summary>
/// <see cref="ICurrentCaller"/> over the request being served: the host's request when the keyword suggester is asked in
/// process, the module's own provider request when it is asked over HTTP. Null outside a request.
/// </summary>
internal sealed class HttpCurrentCaller(IHttpContextAccessor accessor, ITenantContext tenant) : ICurrentCaller
{
    public CallerCredentials? Get() =>
        accessor.HttpContext is { } context && tenant.TenantId is { Length: > 0 } ? Caller.From(context, tenant) : null;
}
