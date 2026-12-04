using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Formats;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;

/// <summary>
/// <see cref="IKindReader"/> over DynamicFields' <c>GET /api/dynamicfields/fields/{key}</c> (its newest version) and
/// <c>GET /fields/{key}/versions/{n}</c> (the <c>field</c> snapshot: properties with kind and schema.org property,
/// pinned children with theirs). 404 is "no such kind"; 403 too (the caller may not see it).
/// </summary>
public sealed class DynamicFieldsKinds(HttpClient http, IOptions<AiOptions> options) : ModuleCall(http, options), IKindReader
{
    protected override string Module => "DynamicFields";

    public async Task<KindShape?> GetAsync(string fieldKey, int? version, CallerCredentials caller, CancellationToken ct)
    {
        var key = Uri.EscapeDataString(fieldKey);
        var number = version ?? 0;
        if (number <= 0)
        {
            using var field = await SendAsync(HttpMethod.Get, $"/api/dynamicfields/fields/{key}", null, caller, ct);
            if (field.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
            EnsureAnswered(field);
            var body = await field.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            number = Read(() => body.GetProperty("latestVersion").GetInt32());
            if (number <= 0) return null;
        }

        using var response = await SendAsync(HttpMethod.Get, $"/api/dynamicfields/fields/{key}/versions/{number}", null, caller, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
        EnsureAnswered(response);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return Read(() => KindShape.FromSnapshot(answer.GetProperty("field")));
    }
}

/// <summary>
/// <see cref="IDisplayCatalog"/> over DynamicFields' display API: list, read (a revision or the draft) and save a draft,
/// as the caller. The trees are read without the <c>null</c>s the host writes, so they are compact in a prompt and
/// compare by content. A refused draft (400) comes back as DynamicFields' issues, one per <c>path: message</c>.
/// </summary>
public sealed partial class DynamicFieldsDisplays(HttpClient http, IOptions<AiOptions> options) : ModuleCall(http, options), IDisplayCatalog
{
    protected override string Module => "DynamicFields";

    private sealed record SummaryWire(string? Key, Dictionary<string, string>? Title, int LatestRevision, bool HasDraftChanges, DateTimeOffset UpdatedAt, int Version);

    public async Task<IReadOnlyList<DisplaySummary>> ListAsync(string fieldKey, CallerCredentials caller, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/dynamicfields/fields/{Uri.EscapeDataString(fieldKey)}/displays", null, caller, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return [];
        EnsureAnswered(response);
        var list = await response.Content.ReadFromJsonAsync<List<SummaryWire>>(Json, ct) ?? [];
        return [.. list.Where(d => d.Key is { Length: > 0 }).Select(d => new DisplaySummary(d.Key!, d.Title ?? [], d.LatestRevision, d.HasDraftChanges, d.UpdatedAt, d.Version))];
    }

    public async Task<DisplayTreesOf?> GetAsync(string fieldKey, string key, bool draft, CallerCredentials caller, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get,
            $"/api/dynamicfields/fields/{Uri.EscapeDataString(fieldKey)}/displays/{Uri.EscapeDataString(key)}{(draft ? "?draft=true" : "")}", null, caller, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
        EnsureAnswered(response);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return Read(() =>
        {
            var trees = WithoutNulls(JsonNode.Parse(body.GetProperty("trees").GetRawText())) as JsonObject ?? [];
            var title = body.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.Object
                ? t.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).ToDictionary(p => p.Name, p => p.Value.GetString()!)
                : new Dictionary<string, string>();
            return new DisplayTreesOf(key, title, body.TryGetProperty("isDraft", out var d) && d.ValueKind == JsonValueKind.True,
                body.TryGetProperty("revision", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : 0, trees);
        });
    }

    public async Task<DisplaySaveResult> SaveDraftAsync(string fieldKey, string key, int version, IReadOnlyDictionary<string, string> title,
        JsonObject trees, CallerCredentials caller, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["version"] = version,
            ["draft"] = new JsonObject
            {
                ["title"] = JsonSerializer.SerializeToNode(title),
                ["trees"] = trees.DeepClone()
            }
        };
        using var response = await SendAsync(HttpMethod.Put,
            $"/api/dynamicfields/fields/{Uri.EscapeDataString(fieldKey)}/displays/{Uri.EscapeDataString(key)}/draft", body, caller, ct);
        if (response.StatusCode == HttpStatusCode.Conflict) return new DisplaySaveResult(false, true, [], 0);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            return new DisplaySaveResult(false, false, Issues(problem), 0);
        }
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new ModuleUnavailableException("DynamicFields refused: saving a display draft needs the permission dynamicfields.displays.");
        EnsureAnswered(response);
        var saved = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        var warnings = saved.TryGetProperty("warnings", out var w) && w.ValueKind == JsonValueKind.Array
            ? w.EnumerateArray().Select(i => new FieldIssue(
                i.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "", i.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "")).ToList()
            : [];
        return new DisplaySaveResult(true, false, warnings, Read(() => saved.GetProperty("version").GetInt32()));
    }

    /// <summary>
    /// The issues of a refused draft: the problem's <c>errors</c> when it has them, else its <c>detail</c>, which
    /// DynamicFields writes as <c>path: message</c> items joined by <c>"; "</c>.
    /// </summary>
    public static IReadOnlyList<FieldIssue> Issues(JsonElement problem)
    {
        var issues = new List<FieldIssue>();
        if (problem.ValueKind != JsonValueKind.Object) return [new FieldIssue("/", "DynamicFields refused the draft.")];
        if (problem.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            foreach (var e in errors.EnumerateObject())
                foreach (var message in e.Value.ValueKind == JsonValueKind.Array ? e.Value.EnumerateArray() : Enumerable.Empty<JsonElement>())
                    issues.Add(Split(message.GetString() ?? "", e.Name));
        if (issues.Count == 0 && problem.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
            foreach (var part in Items().Split(detail.GetString()!).Where(p => p.Trim().Length > 0))
                issues.Add(Split(part.Trim(), "/"));
        if (issues.Count == 0) issues.Add(new FieldIssue("/", "DynamicFields refused the draft."));
        return issues;
    }

    private static FieldIssue Split(string text, string fallbackPath)
    {
        var colon = text.IndexOf(": ", StringComparison.Ordinal);
        return text.StartsWith('/') && colon > 0 ? new FieldIssue(text[..colon], text[(colon + 2)..]) : new FieldIssue(fallbackPath, text);
    }

    [GeneratedRegex("; (?=/)")]
    private static partial Regex Items();

    /// <summary>A copy without null properties, and without empty arrays or objects left by them.</summary>
    public static JsonNode? WithoutNulls(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                var copy = new JsonObject();
                foreach (var (name, value) in o)
                    if (WithoutNulls(value) is { } kept) copy[name] = kept;
                return copy;
            case JsonArray a:
                return new JsonArray([.. a.Select(WithoutNulls).Where(x => x is not null)]);
            case null:
                return null;
            default:
                return node.DeepClone();
        }
    }
}

/// <summary>
/// <see cref="IDisplayChecker"/> over DynamicFields' dry run, <c>POST /api/dynamicfields/fields/{key}/displays/{display}/check?publishing=true</c>
/// (body: the draft, <c>{ title, trees }</c>; <c>dynamicfields.read</c>; saves nothing). It answers 200 with
/// <c>{ valid, errors, warnings }</c> even for an invalid draft; with <c>publishing=true</c> a page display's missing SEO
/// roles are errors. A DynamicFields without the route (404 or 405: before DynamicFields PR #29) is checked with the
/// module's copy of the rules (<see cref="LocalDisplayChecker"/>) instead.
/// </summary>
public sealed class DynamicFieldsDisplayChecker(HttpClient http, IOptions<AiOptions> options) : ModuleCall(http, options), IDisplayChecker
{
    protected override string Module => "DynamicFields";

    /// <summary>Whether the last call found no dry run (the fallback was used).</summary>
    public bool UsedFallback { get; private set; }

    public async Task<IReadOnlyList<TreeIssue>> CheckAsync(KindShape kind, string displayKey, IReadOnlyDictionary<string, string> title, JsonObject trees,
        CallerCredentials caller, CancellationToken ct)
    {
        var body = new JsonObject { ["title"] = JsonSerializer.SerializeToNode(title), ["trees"] = trees.DeepClone() };
        using var response = await SendAsync(HttpMethod.Post,
            $"/api/dynamicfields/fields/{Uri.EscapeDataString(kind.Key)}/displays/{Uri.EscapeDataString(displayKey)}/check?publishing=true", body, caller, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            UsedFallback = true;
            return await LocalDisplayChecker.Instance.CheckAsync(kind, displayKey, title, trees, caller, ct);
        }
        UsedFallback = false;
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            return [.. DynamicFieldsDisplays.Issues(problem).Select(i => new TreeIssue(i.Path, i.Message))];
        }
        EnsureAnswered(response);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return Read(() => Issues(answer));
    }

    /// <summary>The dry run's errors and warnings as issues (an entry's own <c>warning</c> flag wins over its list).</summary>
    public static IReadOnlyList<TreeIssue> Issues(JsonElement answer)
    {
        var issues = new List<TreeIssue>();
        foreach (var (list, warning) in new[] { ("errors", false), ("warnings", true) })
            if (answer.TryGetProperty(list, out var items) && items.ValueKind == JsonValueKind.Array)
                foreach (var i in items.EnumerateArray())
                    issues.Add(new TreeIssue(
                        i.TryGetProperty("path", out var p) ? p.GetString() ?? "/" : "/",
                        i.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "",
                        i.TryGetProperty("warning", out var w) && w.ValueKind is JsonValueKind.True or JsonValueKind.False ? w.GetBoolean() : warning));
        if (answer.TryGetProperty("valid", out var valid) && valid.ValueKind == JsonValueKind.False && !issues.Any(i => !i.Warning))
            issues.Add(new TreeIssue("/", "DynamicFields found the draft invalid."));
        return issues;
    }
}

/// <summary>
/// <see cref="IPostFeatureReader"/> over Content's <c>GET /api/content/posts/{id}</c>: the post's features as counts
/// (<see cref="PostFeatures.Read"/>). 403 and 404 mean "not for this user" (null).
/// </summary>
public sealed class ContentPostFeatures(HttpClient http, IOptions<AiOptions> options) : ModuleCall(http, options), IPostFeatureReader
{
    protected override string Module => "Content";

    public async Task<PostFeatures?> GetAsync(int postId, string culture, CallerCredentials caller, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/content/posts/{postId}", null, caller, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
        EnsureAnswered(response);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return Read(() => PostFeatures.Read(body, culture));
    }
}
