using soft.square.net.ModularBlazor.Abstractions.Shell;
using soft.square.net.ModularBlazor.Abstractions.Shell.Testing;
using soft.square.net.WebApi.Modules.Ai.Client;
using soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Panel;

/// <summary>A5: the Assistant panel reports the studio's saves and publishes as bare behavior events, and lets go when unbound.</summary>
public sealed class StudioCommitTrackingTests
{
    private static StudioHandleDouble Studio() => new("contentdesigner", "content.post", "42");

    [Fact]
    public void Saves_and_publishes_are_reported_by_type_and_unpublish_is_not()
    {
        var studio = Studio();
        var tracked = new List<string>();
        using var tracking = new StudioCommitTracking(studio, tracked.Add);

        studio.Commit(StudioCommitKinds.Saved);
        studio.Commit(StudioCommitKinds.Saved, StudioCommitTargets.Values, partId: "content:c1");
        studio.Commit(StudioCommitKinds.Published);
        studio.Commit(StudioCommitKinds.Published, republished: true);
        studio.Commit(StudioCommitKinds.Unpublished);

        tracking.Supported.ShouldBeTrue();
        tracked.ShouldBe(["saved", "saved", "published", "published"]);
    }

    [Fact]
    public void The_reported_types_are_behavior_events_that_take_no_subject()
    {
        foreach (var kind in StudioCommitKinds.All)
        {
            if (StudioCommitTracking.EventOf(StudioCommit.Of(Studio(), kind, StudioCommitTargets.Design, "u", 1, DateTimeOffset.UtcNow)) is not { } type)
                continue;
            BehaviorEventTypes.IsKnown(type).ShouldBeTrue(type);
            BehaviorEvents.SubjectFor(type, null).ShouldBeTrue(type);
        }
    }

    [Fact]
    public void Disposing_unsubscribes_so_the_studio_holds_nothing_of_the_module()
    {
        var studio = Studio();
        var tracked = new List<string>();
        var tracking = new StudioCommitTracking(studio, tracked.Add);

        tracking.Dispose();
        tracking.Dispose(); // once
        studio.Commit(StudioCommitKinds.Saved);

        tracked.ShouldBeEmpty();
        studio.HasCommitListeners.ShouldBeFalse();
    }

    [Fact]
    public void A_studio_without_commit_events_reports_nothing()
    {
        var tracking = new StudioCommitTracking(new PlainStudio(), _ => throw new InvalidOperationException());
        tracking.Supported.ShouldBeFalse();
        tracking.Dispose();
    }

    /// <summary>A studio handle that does not implement <see cref="IStudioCommits"/> (an older studio).</summary>
    private sealed class PlainStudio : IStudioHandle
    {
        public string Studio => "other";
        public string ContextKey => "item";
        public string ContextValue => "1";
        public string View => StudioViews.Desktop;
        public string Culture => "en";
        public string? Selection => null;
        public long Revision => 1;
        public event Action? Changed { add { } remove { } }
        public IReadOnlyList<StudioProblem> Problems(string? selection = null) => [];
        public Task<StudioLayoutResult> ApplyLayoutAsync(string view, IReadOnlyList<StudioLayoutOp> ops, StudioLayoutOptions? options = null,
            CancellationToken cancellationToken = default) => Task.FromResult(StudioLayoutResult.Done(1));
        public bool Select(string? partId) => false;
        public Task CheckAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
