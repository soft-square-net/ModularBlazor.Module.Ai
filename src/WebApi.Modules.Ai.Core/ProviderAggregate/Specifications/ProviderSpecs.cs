namespace soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate.Specifications;

public sealed class ProviderByIdSpec : SingleResultSpecification<AiProvider>
{
    public ProviderByIdSpec(int id) => Query.Where(p => p.Id == id);
}

/// <summary>The tenant's providers, by name.</summary>
public sealed class ProvidersSpec : Specification<AiProvider>
{
    public ProvidersSpec() => Query.OrderBy(p => p.Name).ThenBy(p => p.Id);
}
