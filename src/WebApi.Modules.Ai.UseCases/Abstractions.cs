using Microsoft.Extensions.AI;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.UseCases;

/// <summary>
/// Encrypts the tenants' API keys at rest. The tenant id is part of the purpose, so a key copied to another tenant's
/// row cannot be read there. Implemented over ASP.NET Data Protection in Infrastructure.
/// </summary>
public interface ISecretProtector
{
    string Protect(string tenantId, string secret);

    /// <summary>The plain key, or null when it cannot be read (another key ring, tampered, another tenant).</summary>
    string? Unprotect(string tenantId, string protectedSecret);
}

/// <summary>Makes the <see cref="IChatClient"/> of a route. One factory per provider kind, in Infrastructure.</summary>
public interface IChatClientFactory
{
    /// <summary>The provider kinds this deployment can talk to (A1: Ollama only; the external kinds come with A4).</summary>
    bool Supports(string kind);

    /// <summary>A client for the route's provider and model; dispose it after the call.</summary>
    IChatClient Create(RouteDecision route, string tenantId);
}

/// <summary>Who to call another module as, captured from the request that started a job (memory only, never stored).</summary>
/// <param name="Authorization">The caller's <c>Authorization</c> header.</param>
/// <param name="TenantId">The tenant the request ran in.</param>
public sealed record CallerCredentials(string? Authorization, string TenantId);

/// <summary>The order in which jobs get the GPU when it is busy.</summary>
public enum ModelPriority
{
    /// <summary>Someone watches text appear (compose, rephrase).</summary>
    Interactive = 0,

    /// <summary>A studio action waiting for a structured answer (SEO, analysis).</summary>
    Structured = 1,

    /// <summary>Work nobody waits for (reindexing, evaluation).</summary>
    Background = 2
}

/// <summary>
/// The GPU gate: at most <c>Ai:Ollama:Parallel</c> local calls at once; waiting calls are let in by
/// <see cref="ModelPriority"/>, then in order of arrival. External providers do not pass through it.
/// </summary>
public interface IModelGate
{
    ValueTask<IAsyncDisposable> EnterAsync(ModelPriority priority, CancellationToken ct);

    /// <summary>Calls waiting now (for the queue's back-pressure and the usage page).</summary>
    int Waiting { get; }
}
