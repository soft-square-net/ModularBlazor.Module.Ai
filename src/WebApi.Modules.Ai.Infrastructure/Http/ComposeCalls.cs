using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Analysis;
using soft.square.net.WebApi.Modules.Ai.UseCases.Compose;
using soft.square.net.WebApi.Modules.Ai.UseCases.Concepts;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;

/// <summary>
/// <see cref="IComposeValues"/> over Content, as the caller: <c>GET /api/content/posts/{id}</c> and <c>PUT /api/content/posts/{id}/root</c>
/// for a root value (<c>prop:{key}</c>), <c>GET</c> and <c>PUT /api/content/contents/{id}</c> for a value of a content
/// (<c>content:{id}</c>), the way the studio's in-place edit saves. The values that may be written come from the field's content
/// schema in DynamicFields (<see cref="TextSchema"/>). Content decides the caller's rights (its <c>richText</c> level, and 403) and
/// checks the version (409): this class never saves what Content would not let the caller type.
/// </summary>
public sealed class ContentComposeValues(HttpClient http, IOptions<AiOptions> options, IFieldCatalog fields) : ModuleCall(http, options), IComposeValues
{
    private const string PropPrefix = "prop:";
    private const string ContentPrefix = "content:";

    protected override string Module => "Content";

    public async Task<ComposeTargets> ReadAsync(int postId, string part, string? key, CallerCredentials caller, CancellationToken ct)
    {
        if (part.StartsWith(PropPrefix, StringComparison.Ordinal))
        {
            var propKey = part[PropPrefix.Length..];
            if (propKey.Length == 0 || (key is not null && key != propKey)) return None("no-text", "Name a value: prop:{key}.");
            return await ReadPostAsync(postId, part, propKey, caller, ct);
        }
        if (part.StartsWith(ContentPrefix, StringComparison.Ordinal) && Guid.TryParse(part[ContentPrefix.Length..], out var contentId))
            return await ReadContentAsync(postId, part, contentId, key, caller, ct);
        return None("no-text", "Name a part: prop:{key} or content:{id}.");
    }

    private async Task<ComposeTargets> ReadPostAsync(int postId, string part, string key, CallerCredentials caller, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/content/posts/{postId}", null, caller, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return None("not-found", "The post was not found, or you may not see it.");
        EnsureAnswered(response);
        var post = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        return await Parsing(async () =>
        {
            var document = post.GetProperty("document");
            var fieldKey = document.GetProperty("schemaId").GetString()!;
            var fieldVersion = document.GetProperty("schemaVersion").GetInt32();
            var root = document.GetProperty("content");
            var style = document.TryGetProperty("style", out var s) ? s.Clone() : JsonSerializer.SerializeToElement(new { });
            var title = post.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
            var shapes = await ShapesAsync(fieldKey, fieldVersion, caller, ct);
            if (shapes is null) return None("unknown-field", $"The field '{fieldKey}' v{fieldVersion} is not published in DynamicFields.");
            return Pick(shapes, key, root, postId, part, post.GetProperty("version").GetInt32(), Level(post), title, root, style, fieldVersion);
        });
    }

    private async Task<ComposeTargets> ReadContentAsync(int postId, string part, Guid contentId, string? key, CallerCredentials caller, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/api/content/contents/{contentId}", null, caller, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return None("not-found", "The content was not found, or you may not see it.");
        EnsureAnswered(response);
        var detail = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
        var title = "";
        return await Parsing(async () =>
        {
            if (detail.TryGetProperty("archivedAt", out var archived) && archived.ValueKind != JsonValueKind.Null)
                return None("archived", "That content is archived.");
            var node = detail.GetProperty("values");
            var fieldKey = detail.GetProperty("fieldKey").GetString()!;
            var fieldVersion = detail.GetProperty("fieldVersion").GetInt32();
            var values = node.ValueKind == JsonValueKind.Object && node.TryGetProperty("content", out var c) ? c : default;
            var shapes = await ShapesAsync(fieldKey, fieldVersion, caller, ct);
            if (shapes is null) return None("unknown-field", $"The field '{fieldKey}' v{fieldVersion} is not published in DynamicFields.");
            return Pick(shapes, key, values, postId, part, detail.TryGetProperty("version", out var v) ? v.GetInt32() : 0, Level(detail), title, node.Clone(),
                JsonSerializer.SerializeToElement(new { }), fieldVersion);
        });
    }

    /// <summary>Runs the reading of an answer; a body Content sent in a shape this class does not know is unavailable, not a crash.</summary>
    private async Task<T> Parsing<T>(Func<Task<T>> read)
    {
        try { return await read(); }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new ModuleUnavailableException("Content sent an answer the assistant does not understand.", e);
        }
    }

    private async Task<IReadOnlyList<TextValueShape>?> ShapesAsync(string fieldKey, int fieldVersion, CallerCredentials caller, CancellationToken ct) =>
        await fields.ContentSchemaAsync(fieldKey, fieldVersion, caller, ct) is { } schema ? TextSchema.Values(schema) : null;

    private static ComposeTargets Pick(IReadOnlyList<TextValueShape> shapes, string? key, JsonElement values, int postId, string part, int version, RichLevel level,
        string title, JsonElement container, JsonElement style, int fieldVersion)
    {
        var chosen = key is null ? shapes : [.. shapes.Where(s => s.Key == key)];
        if (chosen.Count == 0)
            return None("no-text", key is null ? "This part has no plain text or rich text value the assistant can write." : $"'{key}' is not a plain text or rich text value.");
        return new ComposeTargets([.. chosen.Select(s => new ComposeValue(postId, part, s.Key, s.Label, s.RichText, s.Required, s.MaxLength,
            values.ValueKind == JsonValueKind.Object && values.TryGetProperty(s.Key, out var current) && current.ValueKind == JsonValueKind.String ? current.GetString()! : "",
            version, s.RichText ? level : RichLevel.Full, title, container, style, fieldVersion))]);
    }

    private static RichLevel Level(JsonElement answer) =>
        answer.TryGetProperty("richText", out var level) && level.ValueKind == JsonValueKind.String ? RichTextRules.Parse(level.GetString()) : RichLevel.None;

    private static ComposeTargets None(string code, string message) => new([], code, message);

    public async Task<ComposeSaved> SaveAsync(ComposeValue value, string text, CallerCredentials caller, CancellationToken ct)
    {
        HttpResponseMessage response;
        if (value.Part.StartsWith(PropPrefix, StringComparison.Ordinal))
        {
            var content = With(value.Container, value.Key, text);
            response = await SendAsync(HttpMethod.Put, $"/api/content/posts/{value.PostId}/root",
                new { version = value.BaseVersion, fieldVersion = value.FieldVersion, content, style = value.Style }, caller, ct);
        }
        else
        {
            var id = value.Part[ContentPrefix.Length..];
            var node = JsonNode.Parse(value.Container.GetRawText())!.AsObject();
            var values = node["content"] is JsonObject o ? o : new JsonObject();
            values[value.Key] = text;
            node["content"] = values;
            response = await SendAsync(HttpMethod.Put, $"/api/content/contents/{id}", new { version = value.BaseVersion, values = node }, caller, ct);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode) return new ComposeSaved(ComposeSaveStatus.Saved);
            var reason = await ReasonAsync(response, ct);
            return response.StatusCode switch
            {
                HttpStatusCode.Conflict => new ComposeSaved(ComposeSaveStatus.Conflict, reason),
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => new ComposeSaved(ComposeSaveStatus.Forbidden, reason),
                HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => new ComposeSaved(ComposeSaveStatus.Invalid, reason),
                _ => throw new ModuleUnavailableException($"Content answered {(int)response.StatusCode} {response.ReasonPhrase}.")
            };
        }
    }

    /// <summary>The root values with one value set.</summary>
    private static JsonElement With(JsonElement values, string key, string text)
    {
        var obj = values.ValueKind == JsonValueKind.Object ? JsonNode.Parse(values.GetRawText())!.AsObject() : [];
        obj[key] = text;
        return JsonSerializer.SerializeToElement(obj);
    }

    /// <summary>Content's reason, from its problem details (the first problem's message, else the detail or title); null when it gave none.</summary>
    private static async Task<string?> ReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            if (body.ValueKind != JsonValueKind.Object) return null;
            if (body.TryGetProperty("problems", out var problems) && problems.ValueKind == JsonValueKind.Array && problems.GetArrayLength() > 0
                && problems[0].TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                return message.GetString();
            foreach (var name in new[] { "detail", "title" })
                if (body.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } s) return s;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException) { }
        return null;
    }
}

/// <summary>
/// <see cref="IDesignReader"/> over the Content Designer's <c>GET /api/contentdesigner/posts/{id}/design</c>: the saved draft's view
/// (a Linked view shows the parts of the view it follows: <see cref="LinkedTo"/>). The studio may hold edits that are not saved yet; the studio checks
/// every suggested change against its own design when it applies it, and refuses one that does not fit.
/// </summary>
public sealed class ContentDesignerDesigns(HttpClient http, IOptions<AiOptions> options) : ModuleCall(http, options), IDesignReader
{
    protected override string Module => "ContentDesigner";

    public async Task<DesignViewForAi?> ReadAsync(int postId, string view, CallerCredentials caller, CancellationToken ct)
    {
        try
        {
            using var response = await SendAsync(HttpMethod.Get, $"/api/contentdesigner/posts/{postId}/design", null, caller, ct);
            if (!response.IsSuccessStatusCode) return null;
            var design = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            return Parse(design, view);
        }
        catch (Exception e) when (e is ModuleUnavailableException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    public static DesignViewForAi? Parse(JsonElement design, string view)
    {
        if (!design.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.Object) return null;
        var current = view;
        for (var hops = 0; hops < 4; hops++)
        {
            if (!draft.TryGetProperty(current, out var shown) || shown.ValueKind != JsonValueKind.Object) return null;
            if (LinkedTo(shown) is { } source)
            {
                current = source.ToLowerInvariant();
                continue;
            }

            var parts = new List<DesignPart>();
            if (shown.TryGetProperty("regions", out var regions) && regions.ValueKind == JsonValueKind.Array)
                foreach (var region in regions.EnumerateArray())
                    parts.Add(new DesignPart("region:" + region.GetProperty("id").GetString(), true, region.TryGetProperty("parentId", out var parent) ? parent.GetString() : null,
                        Tokens(region), region.TryGetProperty("hidden", out var h) && h.ValueKind == JsonValueKind.True));
            if (shown.TryGetProperty("placements", out var placements) && placements.ValueKind == JsonValueKind.Array)
                foreach (var placement in placements.EnumerateArray())
                    parts.Add(new DesignPart(placement.GetProperty("part").GetString()!, false, placement.TryGetProperty("regionId", out var r) ? r.GetString() : null,
                        Tokens(placement), placement.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True));
            return new DesignViewForAi(view, parts);
        }
        return null;
    }

    /// <summary>
    /// The view a view follows, or null when it shows its own design. Views schema 2 (the Content Designer's independent views):
    /// <c>mode</c> <c>Linked</c> follows <c>base</c>, <c>Own</c> shows its own copy (its <c>base</c> is only where it was copied
    /// from). A design without <c>mode</c> (schema 1) names the view it follows in <c>inheritsFrom</c>, which the Content
    /// Designer still writes for one release; it is the fallback.
    /// </summary>
    public static string? LinkedTo(JsonElement view)
    {
        static string? Text(JsonElement owner, string name) =>
            owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
        var mode = Text(view, "mode");
        if (string.Equals(mode, "Own", StringComparison.OrdinalIgnoreCase)) return null;
        if (string.Equals(mode, "Linked", StringComparison.OrdinalIgnoreCase)) return Text(view, "base") ?? Text(view, "inheritsFrom");
        return Text(view, "inheritsFrom");
    }

    private static IReadOnlyDictionary<string, string> Tokens(JsonElement owner) =>
        owner.TryGetProperty("tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Object
            ? tokens.EnumerateObject().Where(t => t.Value.ValueKind == JsonValueKind.String).ToDictionary(t => t.Name, t => t.Value.GetString()!, StringComparer.Ordinal)
            : new Dictionary<string, string>();
}

/// <summary>
/// <see cref="IGroundingSource"/> over Search S1 (BM25): <c>POST /api/search/related { postId, culture, take }</c> for a published post,
/// else <c>POST /api/search/query { text, culture }</c> with the post's title (a draft is not in the index yet). Search's snippets
/// are plain runs of text. Best effort: anything but an answer is an empty list. S2's <c>similar-text</c> is asked first (hybrid, by the text being written); these S1 calls serve a Search that does not have it yet.
/// </summary>
public sealed class SearchGrounding(HttpClient http, IOptions<AiOptions> settings) : ModuleCall(http, settings), IGroundingSource
{
    protected override string Module => "Search";

    public async Task<IReadOnlyList<GroundingPassage>> PassagesAsync(GroundingQuery query, CallerCredentials caller, CancellationToken ct)
    {
        try
        {
            // S2: the passages most like the text being written, found by meaning and words together (hybrid), in the text's language.
            if (query.Text.Trim().Length >= 20)
            {
                var chars = Math.Clamp(settings.Value.GroundingPassageChars, 100, 1000);
                using var similar = await SendAsync(HttpMethod.Post, "/api/search/similar-text", new
                {
                    text = query.Text.Length <= 4000 ? query.Text.Trim() : query.Text[..4000],
                    culture = query.Culture,
                    maxPassages = Math.Clamp(query.Take + 1, 1, 10),
                    maxPosts = Math.Clamp(query.Take + 1, 1, 10),
                    maxPassageChars = chars,
                    maxTotalChars = Math.Clamp((query.Take + 1) * chars, 200, 8000)
                }, caller, ct);
                if (similar.IsSuccessStatusCode)
                    return SimilarPassages(await similar.Content.ReadFromJsonAsync<JsonElement>(Json, ct), query.PostId, query.Take);
                // A Search without S2 (404 or 405) is still served by the S1 stand-in below; any other answer is no grounding.
                if (similar.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)) return [];
            }

            using var related = await SendAsync(HttpMethod.Post, "/api/search/related", new { postId = query.PostId, culture = query.Culture, take = query.Take }, caller, ct);
            if (related.IsSuccessStatusCode)
                return Hits(await related.Content.ReadFromJsonAsync<JsonElement>(Json, ct), query.PostId, query.Take);
            if (related.StatusCode != HttpStatusCode.NotFound) return [];

            var title = Title(query.Text);
            if (title.Length == 0) return [];
            using var found = await SendAsync(HttpMethod.Post, "/api/search/query", new { text = title, culture = query.Culture, pageSize = query.Take + 1 }, caller, ct);
            if (!found.IsSuccessStatusCode) return [];
            var page = await found.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            return page.ValueKind == JsonValueKind.Object && page.TryGetProperty("items", out var items) ? Hits(items, query.PostId, query.Take) : [];
        }
        catch (Exception e) when (e is ModuleUnavailableException or JsonException or NotSupportedException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>The passages of a <c>similar-text</c> answer (<c>{ mode, passages: [{ postId, title, text }] }</c>); the post itself is left out.</summary>
    public static IReadOnlyList<GroundingPassage> SimilarPassages(JsonElement answer, int exceptPostId, int take)
    {
        if (answer.ValueKind != JsonValueKind.Object || !answer.TryGetProperty("passages", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var passages = new List<GroundingPassage>();
        foreach (var hit in list.EnumerateArray())
        {
            var postId = hit.TryGetProperty("postId", out var p) && p.TryGetInt32(out var id) ? id : 0;
            if (postId == exceptPostId && postId != 0) continue;
            var title = hit.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
            var text = hit.TryGetProperty("text", out var x) && x.ValueKind == JsonValueKind.String ? x.GetString()! : "";
            if (text.Length == 0) continue;
            passages.Add(new GroundingPassage(title, text, postId == 0 ? null : postId));
            if (passages.Count >= take) break;
        }
        return passages;
    }

    /// <summary>The first line or the first words of the seed: the title, which is what a draft is searched by.</summary>
    private static string Title(string text) => text.Length <= 120 ? text.Trim() : text[..120].Trim();

    /// <summary>The hits (title and snippet runs) as passages; the post itself is left out.</summary>
    public static IReadOnlyList<GroundingPassage> Hits(JsonElement hits, int exceptPostId, int take)
    {
        if (hits.ValueKind != JsonValueKind.Array) return [];
        var passages = new List<GroundingPassage>();
        foreach (var hit in hits.EnumerateArray())
        {
            var postId = hit.TryGetProperty("postId", out var p) && p.TryGetInt32(out var id) ? id : 0;
            if (postId == exceptPostId) continue;
            var title = Runs(hit, "title");
            var snippet = Runs(hit, "snippet");
            if (snippet.Length == 0 && title.Length == 0) continue;
            passages.Add(new GroundingPassage(title, snippet, postId == 0 ? null : postId));
            if (passages.Count >= take) break;
        }
        return passages;
    }

    private static string Runs(JsonElement hit, string name) =>
        hit.TryGetProperty(name, out var runs) && runs.ValueKind == JsonValueKind.Array
            ? string.Concat(runs.EnumerateArray().Select(r => r.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : ""))
            : "";
}

/// <summary>
/// <see cref="ISimilarPosts"/> over Search S2's <c>POST /api/search/similar-text</c> (hybrid), as the caller: the posts whose
/// passages are nearest the text, in the order Search ranks them, in the text's own language (Search guesses it). Search
/// without S2 (404/405), without an index, or refusing the caller (403) is an empty list: the keywords are then the model's alone.
/// </summary>
public sealed class SearchSimilarPosts(HttpClient http, IOptions<AiOptions> options) : ModuleCall(http, options), ISimilarPosts
{
    protected override string Module => "Search";

    public async Task<IReadOnlyList<int>> PostsAsync(string text, int exceptPostId, int take, CallerCredentials caller, CancellationToken ct)
    {
        if (text.Trim().Length < 20 || take < 1) return [];
        try
        {
            using var response = await SendAsync(HttpMethod.Post, "/api/search/similar-text", new
            {
                text = text.Length <= 4000 ? text.Trim() : text[..4000],
                maxPassages = 10,
                maxPosts = Math.Clamp(take + 1, 1, 10), // one more: the post's own published copy may be among them
                maxPassageChars = 100,
                maxTotalChars = 1000
            }, caller, ct);
            if (!response.IsSuccessStatusCode) return [];
            return Posts(await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct), exceptPostId, take);
        }
        catch (Exception e) when (e is ModuleUnavailableException or JsonException or NotSupportedException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>The post ids of a <c>similar-text</c> answer (<c>{ posts: [{ postId }] }</c>), best first, the post itself left out.</summary>
    public static IReadOnlyList<int> Posts(JsonElement answer, int exceptPostId, int take)
    {
        if (answer.ValueKind != JsonValueKind.Object || !answer.TryGetProperty("posts", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var ids = new List<int>();
        foreach (var post in list.EnumerateArray())
            if (post.ValueKind == JsonValueKind.Object && post.TryGetProperty("postId", out var p) && p.TryGetInt32(out var id)
                && id > 0 && id != exceptPostId && !ids.Contains(id))
                ids.Add(id);
        return [.. ids.Take(take)];
    }
}
