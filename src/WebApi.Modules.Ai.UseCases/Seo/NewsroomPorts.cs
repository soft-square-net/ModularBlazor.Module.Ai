using System.Text.Json;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

/// <summary>
/// A post as the assistant reads it, from Content's <c>GET /api/content/posts/{id}</c>: the root field
/// (<see cref="FieldKey"/>, <see cref="FieldVersion"/>), the root values and style, its title and the text of its
/// contents (for context only), and <see cref="Version"/> (the base of a suggestion's 409 check).
/// </summary>
/// <para><see cref="Translations"/>: the text of each translation the post has (language → the translated values, in
/// document order), for the capabilities that read the post in all its languages.</para>
public sealed record PostForAi(int Id, int Version, string Title, string FieldKey, int FieldVersion, JsonElement RootContent,
    JsonElement RootStyle, IReadOnlyList<string> Texts)
{
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Translations { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
}

/// <summary>Reads posts from Content, as the caller (their permissions apply).</summary>
public interface IPostReader
{
    /// <summary>The post, or null when it does not exist or the caller may not see it.</summary>
    Task<PostForAi?> GetAsync(int postId, CallerCredentials caller, CancellationToken ct);
}

/// <summary>A DynamicFields validation issue (the path is a JSON pointer such as <c>/content/description</c>).</summary>
public sealed record FieldIssue(string Path, string Message);

/// <summary>The schema and the checks of DynamicFields' published fields, as the caller.</summary>
public interface IFieldCatalog
{
    /// <summary>The content JSON Schema of a published field version (<c>x-group</c> marks each value's group), or null when unknown.</summary>
    Task<JsonElement?> ContentSchemaAsync(string fieldKey, int version, CallerCredentials caller, CancellationToken ct);

    /// <summary>DynamicFields' own check of one node's values (<c>POST /content/validate-node</c>).</summary>
    Task<IReadOnlyList<FieldIssue>> ValidateAsync(string fieldKey, int version, JsonElement content, JsonElement style,
        CallerCredentials caller, CancellationToken ct);
}

/// <summary>Another module could not be reached or did not answer as expected.</summary>
public sealed class ModuleUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
