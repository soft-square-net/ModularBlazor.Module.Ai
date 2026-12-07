using Microsoft.Extensions.AI;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Providers;

/// <summary>
/// A provider as clients see it: never its key, only <see cref="SecretHint"/> (the key's last characters) and when it
/// was set. <see cref="Available"/>: this deployment can talk to the kind (A1: Ollama only).
/// </summary>
public sealed record ProviderDto(int Id, string Name, string Kind, string Endpoint, string? Region, string ChatModel, string? StructuredModel,
    bool Enabled, bool Local, bool Available, bool HasSecret, string? SecretHint, DateTimeOffset? SecretSetAt, DateTimeOffset UpdatedAt, int Version,
    decimal? InputPricePerMillion = null, decimal? OutputPricePerMillion = null, string Currency = "USD", string? ApiVersion = null)
{
    public static ProviderDto From(AiProvider p, IChatClientFactory clients) =>
        new(p.Id, p.Name, p.Kind, p.Endpoint, p.Region, p.ChatModel, p.StructuredModel, p.Enabled, p.IsLocal, clients.Supports(p.Kind),
            p.HasSecret, p.SecretHint, p.SecretSetAt, p.UpdatedAt, p.Version, p.InputPricePerMillion, p.OutputPricePerMillion, p.Currency, p.ApiVersion);
}

/// <summary>The fields of a new or changed provider.</summary>
/// <param name="InputPricePerMillion">Price of a million input tokens, for the usage page's cost (external providers only; null: unknown).</param>
/// <param name="OutputPricePerMillion">Price of a million output tokens.</param>
/// <param name="Currency">The prices' currency (ISO code); default USD.</param>
/// <param name="ApiVersion"><c>azure-openai</c> only: the <c>api-version</c> (empty: <see cref="AiProvider.DefaultAzureApiVersion"/>). Its
/// <paramref name="ChatModel"/> and <paramref name="StructuredModel"/> are deployment names.</param>
public sealed record ProviderFields(string Name, string Kind, string? Endpoint, string? Region, string ChatModel, string? StructuredModel, bool Enabled,
    decimal? InputPricePerMillion = null, decimal? OutputPricePerMillion = null, string? Currency = null, string? ApiVersion = null);

/// <summary>What a test call answered: whether it worked, how long it took, and the error when it did not (never the key).</summary>
public sealed record ProviderTestResult(bool Ok, int DurationMs, string? Model, string? Error);

internal static class ProviderResults
{
    public static string NotFound(int id) => $"Provider {id} was not found.";

    public static string Stale(int id, int current, int read) => $"Provider {id} is at version {current}, not {read}; reload it and try again.";
}

public sealed record ListProvidersQuery : IQuery<Result<IReadOnlyList<ProviderDto>>>;

public sealed class ListProvidersHandler(IReadRepository<AiProvider> providers, IChatClientFactory clients)
    : IQueryHandler<ListProvidersQuery, Result<IReadOnlyList<ProviderDto>>>
{
    public async ValueTask<Result<IReadOnlyList<ProviderDto>>> Handle(ListProvidersQuery query, CancellationToken ct) =>
        (await providers.ListAsync(new ProvidersSpec(), ct)).Select(p => ProviderDto.From(p, clients)).ToList();
}

public sealed record CreateProviderCommand(ProviderFields Fields) : ICommand<Result<ProviderDto>>;

public sealed class CreateProviderHandler(IRepository<AiProvider> providers, IAccessScopes access, IChatClientFactory clients, TimeProvider clock)
    : ICommandHandler<CreateProviderCommand, Result<ProviderDto>>
{
    public async ValueTask<Result<ProviderDto>> Handle(CreateProviderCommand command, CancellationToken ct)
    {
        var f = command.Fields;
        var provider = AiProvider.Create(access.UserId ?? "", f.Name, f.Kind, f.Endpoint, f.Region, f.ChatModel, f.StructuredModel, f.Enabled, clock.GetUtcNow(), f.ApiVersion);
        provider.SetPrices(f.InputPricePerMillion, f.OutputPricePerMillion, f.Currency, clock.GetUtcNow());
        await providers.AddAsync(provider, ct);
        return ProviderDto.From(provider, clients);
    }
}

/// <summary>Change a provider's fields (not its kind, not its key). <paramref name="Version"/> is the version the caller read.</summary>
public sealed record UpdateProviderCommand(int Id, int Version, ProviderFields Fields) : ICommand<Result<ProviderDto>>;

public sealed class UpdateProviderHandler(IRepository<AiProvider> providers, IChatClientFactory clients, TimeProvider clock)
    : ICommandHandler<UpdateProviderCommand, Result<ProviderDto>>
{
    public async ValueTask<Result<ProviderDto>> Handle(UpdateProviderCommand command, CancellationToken ct)
    {
        var provider = await providers.FirstOrDefaultAsync(new ProviderByIdSpec(command.Id), ct);
        if (provider is null) return Result<ProviderDto>.NotFound(ProviderResults.NotFound(command.Id));
        if (provider.Version != command.Version) return Result<ProviderDto>.Conflict(ProviderResults.Stale(command.Id, provider.Version, command.Version));
        var f = command.Fields;
        if (f.Kind != provider.Kind) return Result<ProviderDto>.Invalid(new ValidationError(nameof(f.Kind), "A provider's kind cannot change; add a new provider."));
        provider.Update(f.Name, f.Endpoint, f.Region, f.ChatModel, f.StructuredModel, f.Enabled, clock.GetUtcNow(), f.ApiVersion);
        provider.SetPrices(f.InputPricePerMillion, f.OutputPricePerMillion, f.Currency, clock.GetUtcNow());
        await providers.UpdateAsync(provider, ct);
        return ProviderDto.From(provider, clients);
    }
}

/// <summary>Delete a provider; the policies that named it fall back to the defaults (served locally).</summary>
public sealed record DeleteProviderCommand(int Id) : ICommand<Result>;

public sealed class DeleteProviderHandler(IRepository<AiProvider> providers, IRepository<AiSettings> settings, TimeProvider clock)
    : ICommandHandler<DeleteProviderCommand, Result>
{
    public async ValueTask<Result> Handle(DeleteProviderCommand command, CancellationToken ct)
    {
        var provider = await providers.FirstOrDefaultAsync(new ProviderByIdSpec(command.Id), ct);
        if (provider is null) return Result.NotFound(ProviderResults.NotFound(command.Id));
        if (await settings.FirstOrDefaultAsync(new TenantSettingsSpec(), ct) is { } tenant)
        {
            tenant.ForgetProvider(provider.Id, clock.GetUtcNow());
            await settings.UpdateAsync(tenant, ct);
        }

        await providers.DeleteAsync(provider, ct);
        return Result.Success();
    }
}

/// <summary>Set or replace a provider's API key. The key is encrypted at once and never returned.</summary>
public sealed record SetProviderSecretCommand(int Id, int Version, string Secret) : ICommand<Result<ProviderDto>>;

public sealed class SetProviderSecretHandler(IRepository<AiProvider> providers, ISecretProtector protector, ITenantContext tenant,
    IChatClientFactory clients, TimeProvider clock) : ICommandHandler<SetProviderSecretCommand, Result<ProviderDto>>
{
    public async ValueTask<Result<ProviderDto>> Handle(SetProviderSecretCommand command, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(command.Secret) || command.Secret.Length > 1000)
            return Result<ProviderDto>.Invalid(new ValidationError(nameof(command.Secret), "Send the API key (at most 1000 characters)."));
        var provider = await providers.FirstOrDefaultAsync(new ProviderByIdSpec(command.Id), ct);
        if (provider is null) return Result<ProviderDto>.NotFound(ProviderResults.NotFound(command.Id));
        if (provider.Version != command.Version) return Result<ProviderDto>.Conflict(ProviderResults.Stale(command.Id, provider.Version, command.Version));

        var secret = command.Secret.Trim();
        provider.SetSecret(protector.Protect(tenant.Required.Id, secret), secret, clock.GetUtcNow());
        await providers.UpdateAsync(provider, ct);
        return ProviderDto.From(provider, clients);
    }
}

public sealed record ClearProviderSecretCommand(int Id, int Version) : ICommand<Result<ProviderDto>>;

public sealed class ClearProviderSecretHandler(IRepository<AiProvider> providers, IChatClientFactory clients, TimeProvider clock)
    : ICommandHandler<ClearProviderSecretCommand, Result<ProviderDto>>
{
    public async ValueTask<Result<ProviderDto>> Handle(ClearProviderSecretCommand command, CancellationToken ct)
    {
        var provider = await providers.FirstOrDefaultAsync(new ProviderByIdSpec(command.Id), ct);
        if (provider is null) return Result<ProviderDto>.NotFound(ProviderResults.NotFound(command.Id));
        if (provider.Version != command.Version) return Result<ProviderDto>.Conflict(ProviderResults.Stale(command.Id, provider.Version, command.Version));
        provider.ClearSecret(clock.GetUtcNow());
        await providers.UpdateAsync(provider, ct);
        return ProviderDto.From(provider, clients);
    }
}

/// <summary>
/// Make one tiny real call to a provider (or, with no id, the operator's Ollama) and report whether it answered. Local
/// calls pass the GPU gate like any other. The error text is the provider's, never the key.
/// </summary>
public sealed record TestProviderCommand(int? Id) : ICommand<Result<ProviderTestResult>>;

public sealed class TestProviderHandler(IReadRepository<AiProvider> providers, IChatClientFactory clients, IModelGate gate,
    ITenantContext tenant, Microsoft.Extensions.Options.IOptions<AiOptions> options, TimeProvider clock)
    : ICommandHandler<TestProviderCommand, Result<ProviderTestResult>>
{
    public async ValueTask<Result<ProviderTestResult>> Handle(TestProviderCommand command, CancellationToken ct)
    {
        RouteDecision route;
        if (command.Id is { } id)
        {
            var provider = await providers.FirstOrDefaultAsync(new ProviderByIdSpec(id), ct);
            if (provider is null) return Result<ProviderTestResult>.NotFound(ProviderResults.NotFound(id));
            if (!clients.Supports(provider.Kind))
                return new ProviderTestResult(false, 0, provider.ChatModel, $"Provider kind '{provider.Kind}' is not available in this version.");
            if (!provider.IsLocal && !provider.HasSecret) return new ProviderTestResult(false, 0, provider.ChatModel, "The provider has no API key.");
            route = new RouteDecision(provider.Kind, provider.Id, provider.Endpoint, provider.ChatModel, !provider.IsLocal, provider.ProtectedSecret, null, provider.Region,
                ApiVersion: provider.ApiVersion);
        }
        else
        {
            var ollama = options.Value.Ollama;
            if (string.IsNullOrWhiteSpace(ollama.Endpoint)) return new ProviderTestResult(false, 0, null, "Ai:Ollama:Endpoint is not set.");
            route = new RouteDecision(ProviderKinds.Ollama, null, ollama.Endpoint, ollama.ChatModel, false, null, null);
        }

        var started = clock.GetTimestamp();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            await using var slot = route.External ? null : await gate.EnterAsync(ModelPriority.Structured, timeout.Token);
            using var chat = clients.Create(route, tenant.Required.Id);
            await chat.GetResponseAsync([new ChatMessage(ChatRole.User, "Reply with the single word OK.")],
                new ChatOptions { MaxOutputTokens = 8, Temperature = 0 }, timeout.Token);
            return new ProviderTestResult(true, (int)clock.GetElapsedTime(started).TotalMilliseconds, route.Model, null);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new ProviderTestResult(false, (int)clock.GetElapsedTime(started).TotalMilliseconds, route.Model,
                e is OperationCanceledException ? "No answer within 60 seconds." : e.Message);
        }
    }
}
