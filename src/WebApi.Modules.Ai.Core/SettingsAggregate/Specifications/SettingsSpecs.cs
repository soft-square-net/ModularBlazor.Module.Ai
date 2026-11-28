namespace soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate.Specifications;

/// <summary>The tenant's settings row with its policies (there is at most one per tenant).</summary>
public sealed class TenantSettingsSpec : SingleResultSpecification<AiSettings>
{
    public TenantSettingsSpec() => Query.Include(s => s.Policies).OrderBy(s => s.Id);
}
