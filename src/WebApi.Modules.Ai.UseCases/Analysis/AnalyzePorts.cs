namespace soft.square.net.WebApi.Modules.Ai.UseCases.Analysis;

/// <summary>
/// One part of a view of a post's design, as the studio names it: <c>region:{id}</c> or the part of a placement
/// (<c>content:{id}</c>, <c>prop:{key}</c>, ...), with the style tokens it sets now and whether the view hides it.
/// </summary>
public sealed record DesignPart(string Id, bool IsRegion, string? Region, IReadOnlyDictionary<string, string> Tokens, bool Hidden);

/// <summary>The parts of one view of a post's saved design (an inheriting view shows the parts of the one it inherits).</summary>
public sealed record DesignViewForAi(string View, IReadOnlyList<DesignPart> Parts);

/// <summary>Reads a post's design from the Content Designer, as the caller (its permissions apply).</summary>
public interface IDesignReader
{
    /// <summary>The view of the saved draft, or null when the post has no design, the Content Designer is not installed or the caller may not read it.</summary>
    Task<DesignViewForAi?> ReadAsync(int postId, string view, CallerCredentials caller, CancellationToken ct);
}
