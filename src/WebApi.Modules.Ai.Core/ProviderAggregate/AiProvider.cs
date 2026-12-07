namespace soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;

/// <summary>
/// A model provider a tenant configured: where it is, which models it serves and the API key it needs. The key is
/// stored only encrypted (<see cref="ProtectedSecret"/>, by the use cases' secret protector) and is never read back:
/// callers see <see cref="SecretHint"/> (its last four characters) and <see cref="SecretSetAt"/>.
/// </summary>
public sealed class AiProvider : AggregateRoot<int>, ITenantOwned
{
    public const int NameMaxLength = 100;
    public const int EndpointMaxLength = 500;
    public const int ModelMaxLength = 200;
    public const int RegionMaxLength = 50;
    public const int KindMaxLength = 30;
    public const int ProtectedSecretMaxLength = 4000;
    public const int SecretHintLength = 4;
    public const int UserIdLength = 128;
    public const int ApiVersionMaxLength = 30;

    /// <summary>The Azure OpenAI API version a new <c>azure-openai</c> provider uses when none is given (the GA version of chat completions with structured output).</summary>
    public const string DefaultAzureApiVersion = "2024-10-21";

    private AiProvider() { } // EF Core

    /// <summary>Set by the platform's TenantDbContext when the provider is saved.</summary>
    public string TenantId { get; set; } = "";
    public string Name { get; private set; } = "";
    public string Kind { get; private set; } = "";

    /// <summary>The API's base address (absolute http(s)). Empty: the kind's public default (OpenAI only).</summary>
    public string Endpoint { get; private set; } = "";

    /// <summary>Where the provider processes data (e.g. <c>eu</c>), for the tenant's residency rule. Null: unknown.</summary>
    public string? Region { get; private set; }

    /// <summary>The Azure OpenAI API version (<c>api-version</c>, e.g. <c>2024-10-21</c>); null for the other kinds.</summary>
    public string? ApiVersion { get; private set; }

    /// <summary>The model for chat and streaming (compose, rephrase). For <c>azure-openai</c>: the deployment name.</summary>
    public string ChatModel { get; private set; } = "";

    /// <summary>The model for structured answers (SEO, analysis); null means <see cref="ChatModel"/>.</summary>
    public string? StructuredModel { get; private set; }

    public bool Enabled { get; private set; }

    /// <summary>Price of a million input tokens in <see cref="Currency"/>, set by the tenant from its contract; null: unknown (no cost is shown).</summary>
    public decimal? InputPricePerMillion { get; private set; }

    /// <summary>Price of a million output tokens in <see cref="Currency"/>; null: unknown.</summary>
    public decimal? OutputPricePerMillion { get; private set; }

    /// <summary>The currency of the prices (ISO code, upper case).</summary>
    public string Currency { get; private set; } = "USD";

    /// <summary>The encrypted API key; null when none is set.</summary>
    public string? ProtectedSecret { get; private set; }

    /// <summary>The key's last characters, to recognise it; null when none is set.</summary>
    public string? SecretHint { get; private set; }

    public DateTimeOffset? SecretSetAt { get; private set; }
    public string CreatedBy { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Bumped by every change; a concurrency token, so a stale edit fails instead of overwriting.</summary>
    public int Version { get; private set; }

    public const decimal MaxPrice = 100_000m;

    /// <summary>Sets the prices (per million tokens) the usage page turns tokens into cost with. Null prices: no cost is shown.</summary>
    public void SetPrices(decimal? inputPerMillion, decimal? outputPerMillion, string? currency, DateTimeOffset now)
    {
        if (inputPerMillion is < 0 or > MaxPrice || outputPerMillion is < 0 or > MaxPrice)
            throw new DomainException($"A price is 0 to {MaxPrice} per million tokens.");
        var code = string.IsNullOrWhiteSpace(currency) ? "USD" : currency.Trim().ToUpperInvariant();
        if (code.Length != 3 || !code.All(char.IsAsciiLetterUpper)) throw new DomainException("The currency is a three-letter code such as USD or EUR.");
        InputPricePerMillion = inputPerMillion;
        OutputPricePerMillion = outputPerMillion;
        Currency = code;
        Touch(now);
    }

    /// <summary>The estimated cost of a call in <see cref="Currency"/>; null when the provider is local or has no prices.</summary>
    public decimal? CostOf(long inputTokens, long outputTokens) =>
        IsLocal || (InputPricePerMillion is null && OutputPricePerMillion is null)
            ? null
            : (inputTokens * (InputPricePerMillion ?? 0m) + outputTokens * (OutputPricePerMillion ?? 0m)) / 1_000_000m;

    public bool IsLocal => ProviderKinds.IsLocal(Kind);

    public bool HasSecret => ProtectedSecret is not null;

    /// <summary>The model for a capability: the structured one for structured capabilities, when it has one.</summary>
    public string ModelFor(bool structured) => structured && !string.IsNullOrWhiteSpace(StructuredModel) ? StructuredModel : ChatModel;

    public static AiProvider Create(string createdBy, string name, string kind, string? endpoint, string? region, string chatModel,
        string? structuredModel, bool enabled, DateTimeOffset now, string? apiVersion = null)
    {
        if (string.IsNullOrWhiteSpace(createdBy)) throw new DomainException("A provider needs the user who adds it.");
        if (!ProviderKinds.IsKnown(kind))
            throw new DomainException($"Unknown provider kind '{kind}'; use one of: {string.Join(", ", ProviderKinds.All)}.");
        var provider = new AiProvider { Kind = kind, CreatedBy = createdBy, CreatedAt = now, UpdatedAt = now };
        provider.Set(name, endpoint, region, chatModel, structuredModel, enabled, apiVersion);
        return provider;
    }

    public void Update(string name, string? endpoint, string? region, string chatModel, string? structuredModel, bool enabled, DateTimeOffset now,
        string? apiVersion = null)
    {
        Set(name, endpoint, region, chatModel, structuredModel, enabled, apiVersion);
        Touch(now);
    }

    /// <summary>Stores a new key (already encrypted) and the hint taken from the plain key.</summary>
    public void SetSecret(string protectedSecret, string plainSecret, DateTimeOffset now)
    {
        if (IsLocal) throw new DomainException("A local provider has no API key.");
        if (string.IsNullOrWhiteSpace(plainSecret)) throw new DomainException("The API key is empty.");
        if (string.IsNullOrEmpty(protectedSecret) || protectedSecret.Length > ProtectedSecretMaxLength)
            throw new DomainException("The API key could not be stored.");
        var plain = plainSecret.Trim();
        ProtectedSecret = protectedSecret;
        SecretHint = plain.Length <= SecretHintLength * 2 ? new string('*', SecretHintLength) : plain[^SecretHintLength..];
        SecretSetAt = now;
        Touch(now);
    }

    public void ClearSecret(DateTimeOffset now)
    {
        ProtectedSecret = null;
        SecretHint = null;
        SecretSetAt = null;
        Touch(now);
    }

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Version++;
    }

    private void Set(string name, string? endpoint, string? region, string chatModel, string? structuredModel, bool enabled, string? apiVersion)
    {
        var version = apiVersion?.Trim() ?? "";
        if (Kind == ProviderKinds.AzureOpenAi)
        {
            if (version.Length == 0) version = DefaultAzureApiVersion;
            if (version.Length > ApiVersionMaxLength || !IsApiVersion(version))
                throw new DomainException("The API version looks like 2024-10-21 or 2025-01-01-preview.");
        }
        else if (version.Length > 0) throw new DomainException($"Only an {ProviderKinds.AzureOpenAi} provider has an API version.");

        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > NameMaxLength)
            throw new DomainException($"A provider needs a name (at most {NameMaxLength} characters).");
        var address = endpoint?.Trim() ?? "";
        if (address.Length > EndpointMaxLength) throw new DomainException($"The endpoint is at most {EndpointMaxLength} characters.");
        if (address.Length > 0 && !(Uri.TryCreate(address, UriKind.Absolute, out var uri)
                                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)))
            throw new DomainException("The endpoint must be an absolute http(s) address.");
        if (address.Length == 0 && ProviderKinds.NeedsEndpoint(Kind))
            throw new DomainException($"A provider of kind '{Kind}' needs its endpoint.");
        if (string.IsNullOrWhiteSpace(chatModel) || chatModel.Trim().Length > ModelMaxLength)
            throw new DomainException($"A provider needs its chat model (at most {ModelMaxLength} characters).");
        if (structuredModel is { Length: > ModelMaxLength }) throw new DomainException($"A model name is at most {ModelMaxLength} characters.");
        if (region is { Length: > RegionMaxLength }) throw new DomainException($"A region is at most {RegionMaxLength} characters.");

        Name = name.Trim();
        Endpoint = address.TrimEnd('/');
        Region = string.IsNullOrWhiteSpace(region) ? null : region.Trim().ToLowerInvariant();
        ChatModel = chatModel.Trim();
        StructuredModel = string.IsNullOrWhiteSpace(structuredModel) ? null : structuredModel.Trim();
        Enabled = enabled;
        ApiVersion = Kind == ProviderKinds.AzureOpenAi ? version : null;
    }

    /// <summary><c>yyyy-mm-dd</c>, optionally followed by <c>-preview</c> (Azure's form).</summary>
    private static bool IsApiVersion(string value) =>
        System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d{4}-\d{2}-\d{2}(-preview)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}
