namespace soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;

/// <summary>The kinds of model provider a tenant can configure. Each kind has one factory in Infrastructure.</summary>
public static class ProviderKinds
{
    /// <summary>An Ollama server: local, on the tenant's or the operator's own hardware.</summary>
    public const string Ollama = "ollama";

    /// <summary>OpenAI's API (external).</summary>
    public const string OpenAi = "openai";

    /// <summary>Azure OpenAI (external).</summary>
    public const string AzureOpenAi = "azure-openai";

    /// <summary>Any server with an OpenAI-compatible API (external).</summary>
    public const string OpenAiCompatible = "openai-compatible";

    public static IReadOnlyList<string> All { get; } = [Ollama, OpenAi, AzureOpenAi, OpenAiCompatible];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);

    /// <summary>Local kinds keep the data on hardware the tenant or the operator controls, and need no key.</summary>
    public static bool IsLocal(string kind) => kind == Ollama;

    /// <summary>Kinds that need their endpoint (the others have a public default).</summary>
    public static bool NeedsEndpoint(string kind) => kind is Ollama or AzureOpenAi or OpenAiCompatible;
}
