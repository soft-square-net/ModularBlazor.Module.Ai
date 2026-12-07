using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Behavior;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;

/// <summary>
/// <see cref="ITeamDirectory"/> over Organization's local read API (the deployment's replica of the org tree), as the caller:
/// <c>GET /api/organization/local/units</c> gives the tenant's units and their paths; a <c>unit:{id}</c> scope takes that unit and
/// every unit whose path is below it, <c>tenant</c> every unit of the tenant; <c>GET /local/units/{id}/members</c> then gives each
/// unit's memberships (it needs <c>org.read</c> on the unit, which the Manager position gives). Only current memberships count.
/// A unit whose members the caller may not read adds nobody: the team is never larger than Organization lets the caller see.
/// Without Organization the team view is unavailable (never "everyone").
/// </summary>
public sealed class OrganizationTeamDirectory(HttpClient http, IOptions<AiOptions> options, TimeProvider clock) : ModuleCall(http, options), ITeamDirectory
{
    protected override string Module => "Organization";

    public async Task<IReadOnlyList<TeamPerson>> MembersAsync(IReadOnlyCollection<string> scopes, CallerCredentials caller, CancellationToken ct)
    {
        if (scopes.Count == 0) return [];
        using var response = await SendAsync(HttpMethod.Get, "/api/organization/local/units", null, caller, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw new ModuleUnavailableException("Organization does not answer for this tenant, so the team cannot be worked out.");
        EnsureAnswered(response);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        var units = Read(() => Units(json));

        var now = clock.GetUtcNow();
        var people = new Dictionary<string, (string? Name, List<string> Units)>(StringComparer.Ordinal);
        foreach (var unit in UnitsIn(units, scopes))
        {
            using var members = await SendAsync(HttpMethod.Get, $"/api/organization/local/units/{unit.Id}/members", null, caller, ct);
            if (!members.IsSuccessStatusCode) continue; // not readable for the caller: nobody of it is in their team
            var list = await members.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            foreach (var (subject, name) in Read(() => Current(list, now).ToList()))
            {
                if (!people.TryGetValue(subject, out var person)) people[subject] = person = (name, []);
                if (!person.Units.Contains(unit.Name)) person.Units.Add(unit.Name);
            }
        }

        return [.. people.Select(p => new TeamPerson(p.Key, p.Value.Name, p.Value.Units))];
    }

    /// <summary>One unit of the tenant: its id (as Organization writes it), path and English name.</summary>
    public sealed record UnitRow(Guid Id, string Path, string Name);

    /// <summary>The tenant's own units (not the read-only ancestors of its root).</summary>
    public static IReadOnlyList<UnitRow> Units(JsonElement units)
    {
        if (units.ValueKind != JsonValueKind.Array) throw new JsonException("Organization's units are not a list.");
        var rows = new List<UnitRow>();
        foreach (var u in units.EnumerateArray())
        {
            if (u.TryGetProperty("inTenant", out var inTenant) && inTenant.ValueKind == JsonValueKind.False) continue;
            if (!(u.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var guid))) continue;
            var path = u.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
            var name = u.TryGetProperty("nameEn", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
            rows.Add(new UnitRow(guid, path, name.Length > 0 ? name : guid.ToString("N")));
        }

        return rows;
    }

    /// <summary>The units the scopes cover: every unit for <c>tenant</c>; for <c>unit:{id}</c> that unit and the units below it.</summary>
    public static IReadOnlyList<UnitRow> UnitsIn(IReadOnlyList<UnitRow> units, IReadOnlyCollection<string> scopes)
    {
        if (scopes.Any(s => s.Equals(AccessScopeNames.Tenant, StringComparison.OrdinalIgnoreCase))) return units;
        var heads = scopes
            .Where(s => s.StartsWith(AccessScopeNames.UnitPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(s => Guid.TryParse(s[AccessScopeNames.UnitPrefix.Length..], out var g) ? g : (Guid?)null)
            .OfType<Guid>()
            .Select(g => units.FirstOrDefault(u => u.Id == g))
            .OfType<UnitRow>()
            .Where(u => u.Path.Length > 0)
            .ToList();
        return [.. units.Where(u => heads.Any(h => IsSelfOrBelow(u.Path, h.Path)))];
    }

    /// <summary>The same rule as Organization's <c>UnitPaths.IsSelfOrBelow</c>: the path itself, or below it after a slash.</summary>
    public static bool IsSelfOrBelow(string path, string ancestorPath) =>
        string.Equals(path, ancestorPath, StringComparison.Ordinal) || path.StartsWith(ancestorPath + "/", StringComparison.Ordinal);

    /// <summary>The members of a unit whose membership has begun and not ended at <paramref name="now"/>: their subject and name.</summary>
    public static IEnumerable<(string Subject, string? Name)> Current(JsonElement members, DateTimeOffset now)
    {
        if (members.ValueKind != JsonValueKind.Array) throw new JsonException("Organization's members are not a list.");
        foreach (var m in members.EnumerateArray())
        {
            if (!(m.TryGetProperty("subject", out var s) && s.GetString() is { Length: > 0 } subject)) continue;
            if (m.TryGetProperty("from", out var from) && from.ValueKind == JsonValueKind.String && from.TryGetDateTimeOffset(out var start) && start > now) continue;
            if (m.TryGetProperty("to", out var to) && to.ValueKind == JsonValueKind.String && to.TryGetDateTimeOffset(out var end) && end <= now) continue;
            var name = m.TryGetProperty("displayName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            yield return (subject, name);
        }
    }
}
