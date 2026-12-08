using soft.square.net.ModularBlazor.Abstractions.Shell;

namespace soft.square.net.WebApi.Modules.Ai.Client;

/// <summary>
/// The Assistant panel's link to the studio's saves and publishes (A5): while bound, a save of the open post is reported as
/// the behavior event <c>saved</c> and a publish (a republish too) as <c>published</c>. An unpublish is not reported: it is
/// not in the closed list of behavior events. Like every behavior event, nothing of the commit goes with it but its type.
/// Disposing unsubscribes, so a handle the studio keeps does not keep this module loaded.
/// </summary>
public sealed class StudioCommitTracking : IDisposable
{
    private readonly IStudioCommits? _commits;
    private readonly Action<string> _track;
    private int _disposed;

    /// <param name="handle">The studio session the panel is bound to.</param>
    /// <param name="track">Reports one behavior event by its type (the panel's own TrackAsync, which also checks the privacy state).</param>
    public StudioCommitTracking(IStudioHandle handle, Action<string> track)
    {
        ArgumentNullException.ThrowIfNull(handle);
        _track = track ?? throw new ArgumentNullException(nameof(track));
        _commits = handle as IStudioCommits; // a studio without it simply reports none
        if (_commits is not null) _commits.Committed += OnCommitted;
    }

    /// <summary>Whether the studio tells about its saves and publishes at all.</summary>
    public bool Supported => _commits is not null;

    /// <summary>The behavior event of a commit (<c>saved</c>, <c>published</c>), or null for one that is not reported.</summary>
    public static string? EventOf(StudioCommit commit) => commit.Kind switch
    {
        StudioCommitKinds.Saved => "saved",
        StudioCommitKinds.Published => "published",
        _ => null
    };

    private void OnCommitted(StudioCommit commit)
    {
        if (Volatile.Read(ref _disposed) == 0 && EventOf(commit) is { } type) _track(type);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && _commits is not null) _commits.Committed -= OnCommitted;
    }
}
