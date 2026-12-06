using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;
using soft.square.net.WebApi.Modules.Ai.UseCases.Shortcuts;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;

/// <summary>
/// <see cref="IDeskReader"/> over Shifts: <c>GET /api/shifts/mine</c> (the caller's running and upcoming shifts) gives the running
/// shift the caller is on, their role in its rota and the shift's Organization unit; <c>GET /api/shifts/roles/effective?unitId=</c>
/// then names the role as that unit defines it (best effort: it needs Shifts rights the caller may lack, and the role's key is
/// enough without it). Without Shifts, or off shift, there is no desk and the chips are the library's defaults.
/// </summary>
public sealed class ShiftsDeskReader(HttpClient http, IOptions<AiOptions> options) : ModuleCall(http, options), IDeskReader
{
    protected override string Module => "Shifts";

    public async Task<DeskInfo?> GetAsync(string userId, CallerCredentials caller, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/shifts/mine", null, caller, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) return null;
        EnsureAnswered(response);
        var shifts = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        var desk = Read(() => Find(shifts, userId));
        if (desk is null) return null;
        if (desk.UnitId is { } unit && await RoleNameAsync(unit, desk.RoleKey, caller, ct) is { } name) return desk with { RoleName = name };
        return desk;
    }

    /// <summary>The running shift that has <paramref name="userId"/> in its rota: their role, whether it leads, the unit.</summary>
    public static DeskInfo? Find(JsonElement shifts, string userId)
    {
        if (shifts.ValueKind != JsonValueKind.Array) return null;
        foreach (var shift in shifts.EnumerateArray())
        {
            if (!(shift.TryGetProperty("running", out var running) && running.ValueKind == JsonValueKind.True)) continue;
            if (shift.TryGetProperty("ended", out var ended) && ended.ValueKind == JsonValueKind.True) continue;
            if (!shift.TryGetProperty("rota", out var rota) || rota.ValueKind != JsonValueKind.Array) continue;
            foreach (var member in rota.EnumerateArray())
            {
                if (!(member.TryGetProperty("userId", out var id) && id.GetString() == userId)) continue;
                if (!(member.TryGetProperty("roleKey", out var key) && key.GetString() is { Length: > 0 } roleKey)) continue;
                var lead = member.TryGetProperty("isLead", out var l) && l.ValueKind == JsonValueKind.True;
                Guid? unit = shift.TryGetProperty("unitId", out var u) && u.ValueKind == JsonValueKind.String && Guid.TryParse(u.GetString(), out var g) ? g : null;
                return new DeskInfo(roleKey, null, lead, unit);
            }
        }

        return null;
    }

    private async Task<string?> RoleNameAsync(Guid unitId, string roleKey, CallerCredentials caller, CancellationToken ct)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, $"/api/shifts/roles/effective?unitId={unitId}", null, caller, ct);
            if (!response.IsSuccessStatusCode) return null;
            var roles = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            if (roles.ValueKind != JsonValueKind.Array) return null;
            foreach (var role in roles.EnumerateArray())
                if (role.TryGetProperty("key", out var key) && key.GetString() == roleKey && role.TryGetProperty("nameEn", out var name))
                    return name.GetString();
        }
        catch (Exception e) when (e is ModuleUnavailableException or JsonException) { /* the key alone is enough */ }

        return null;
    }
}
