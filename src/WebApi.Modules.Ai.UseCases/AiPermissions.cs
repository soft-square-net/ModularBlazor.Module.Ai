namespace soft.square.net.WebApi.Modules.Ai.UseCases;

/// <summary>
/// The module's permissions, named <c>&lt;module&gt;.&lt;action&gt;</c>. Declare every permission the module uses (the
/// manifest lists <see cref="All"/>); activation fails on an undeclared one. Admins grant them per tenant.
/// </summary>
public static class AiPermissions
{
    /// <summary>Ask the assistant for suggestions (SEO, compose, analysis, keywords).</summary>
    public const string Use = "ai.use";

    /// <summary>Send a request to an external provider on purpose ("Deep review"); the tenant's policy must allow it too.</summary>
    public const string Escalate = "ai.escalate";

    /// <summary>Manage the tenant's providers, keys, policies, the local-only lock and the budget; see usage.</summary>
    public const string Configure = "ai.configure";

    /// <summary>See the tenant's opt-in behavior statistics (A5).</summary>
    public const string BehaviorRead = "ai.behavior.read";

    /// <summary>
    /// See the studio behavior of the people one manages (A5): granted on <c>unit:{id}</c> (usually through an Organization position
    /// such as Manager), it covers the current members of that unit and of every unit below it; on <c>tenant</c>, everyone's.
    /// </summary>
    public const string BehaviorTeam = "ai.behavior.team";

    /// <summary>The trainer's account (A6): reads datasets, registers adapters and reports eval results. Promotion is <see cref="Configure"/>'s.</summary>
    public const string Train = "ai.train";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(Use, "Ask the assistant for suggestions."),
        new(Escalate, "Send a request to an external provider on purpose, where the tenant's policy allows it."),
        new(Configure, "Manage AI providers, API keys, policies and the budget, and see usage."),
        new(BehaviorRead, "See the tenant's opt-in studio behavior statistics."),
        new(BehaviorTeam, "See the studio behavior of the members of the units one manages (grant it on units, e.g. through the Manager position)."),
        new(Train, "The training tool: read datasets and the training window, register adapters and report eval results.")
    ];
}
