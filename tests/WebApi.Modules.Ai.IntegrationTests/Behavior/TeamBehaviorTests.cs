using Ardalis.Result;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using soft.square.net.WebApi.Contracts.Security;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.IntegrationTests.Data;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Behavior;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Behavior;

/// <summary>
/// The manager view on real EF (SQLite), enforced by the server: without an <c>ai.behavior.team</c> grant on units (or the tenant)
/// nothing is shown; with one, only the people Organization puts in those units are listed, and asking for anyone else's events is
/// refused, whatever the client sends.
/// </summary>
public sealed class TeamBehaviorTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly CallerCredentials Caller = new("Bearer m", "acme");
    private const string NewsUnit = "unit:00000000000040008000000000000002";
    private readonly AiDatabase _db = new();
    private readonly Clock _clock = new(Start);
    private readonly AiOptions _options = new();
    private readonly ITeamDirectory _directory = Substitute.For<ITeamDirectory>();

    public TeamBehaviorTests()
    {
        // The News department: the manager herself, Sami and Rana. Omar works elsewhere.
        _directory.MembersAsync(Arg.Is<IReadOnlyCollection<string>>(s => s.Contains(NewsUnit)), Arg.Any<CallerCredentials>(), Arg.Any<CancellationToken>())
            .Returns([new TeamPerson("manager", "Mona", ["News"]), new TeamPerson("sami", "Sami", ["Politics"]), new TeamPerson("rana", "Rana", ["News"])]);
    }

    public void Dispose() => _db.Dispose();

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static IAccessScopes Who(string user, params string[] teamScopes)
    {
        var access = Substitute.For<IAccessScopes>();
        access.UserId.Returns(user);
        access.ScopesAsync(AiPermissions.BehaviorTeam, Arg.Any<CancellationToken>()).Returns(teamScopes);
        return access;
    }

    private async Task Record(string user, int count, string view = "amp")
    {
        await using var context = _db.For("acme");
        var handler = new RecordBehaviorHandler(Who(user), new EfRepository<AiSettings>(context), new EfRepository<AiBehaviorPreference>(context),
            new EfRepository<AiBehaviorEvent>(context), Options.Create(_options), _clock);
        for (var i = 0; i < count; i++)
            (await handler.Handle(new RecordBehaviorCommand(new RecordBehaviorRequest([new BehaviorEventInput(BehaviorEventTypes.ViewSwitched, view)])), default))
                .Value.Recorded.ShouldBe(1);
    }

    private async Task<Result<IReadOnlyList<TeamMemberBehavior>>> Team(IAccessScopes who)
    {
        await using var context = _db.For("acme");
        return await new ListTeamBehaviorHandler(who, _directory, new EfRepository<AiBehaviorEvent>(context), Options.Create(_options), _clock)
            .Handle(new ListTeamBehaviorQuery(Caller), default);
    }

    private async Task<Result<IReadOnlyList<BehaviorEventView>>> Events(IAccessScopes who, string userId)
    {
        await using var context = _db.For("acme");
        return await new ListTeamMemberBehaviorHandler(who, _directory, new EfRepository<AiBehaviorEvent>(context), Options.Create(_options), _clock)
            .Handle(new ListTeamMemberBehaviorQuery(userId, Caller), default);
    }

    [Fact]
    public async Task A_manager_sees_the_people_of_their_units_with_what_is_stored_about_each_but_not_themselves()
    {
        await Record("sami", 3);
        _clock.Now = Start.AddHours(1);
        await Record("rana", 1);
        await Record("omar", 5);

        var team = await Team(Who("manager", NewsUnit));

        team.IsSuccess.ShouldBeTrue();
        team.Value.Select(p => (p.UserId, p.StoredEvents)).ShouldBe([("rana", 1), ("sami", 3)]);
        team.Value.Single(p => p.UserId == "rana").LastEventAt.ShouldBe(Start.AddHours(1));
        await _directory.Received().MembersAsync(Arg.Is<IReadOnlyCollection<string>>(s => s.SequenceEqual(new[] { NewsUnit })), Caller, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_manager_reads_a_team_members_events()
    {
        await Record("sami", 2, "mobile");

        var events = await Events(Who("manager", NewsUnit), "sami");

        events.IsSuccess.ShouldBeTrue();
        events.Value.Count.ShouldBe(2);
        events.Value.ShouldAllBe(e => e.Subject == "mobile" && e.Type == BehaviorEventTypes.ViewSwitched);
    }

    [Fact]
    public async Task Asking_for_someone_outside_the_team_is_refused_even_with_the_right()
    {
        await Record("omar", 2);

        var events = await Events(Who("manager", NewsUnit), "omar");

        events.Status.ShouldBe(ResultStatus.Forbidden);
    }

    [Fact]
    public async Task Without_a_team_grant_nothing_is_shown()
    {
        await Record("sami", 2);

        (await Team(Who("sami"))).Status.ShouldBe(ResultStatus.Forbidden);
        (await Events(Who("sami"), "rana")).Status.ShouldBe(ResultStatus.Forbidden);
        // A grant in a scope that names no unit (a press, a category) makes no one a manager.
        (await Team(Who("sami", "press:A"))).Status.ShouldBe(ResultStatus.Forbidden);
        await _directory.DidNotReceiveWithAnyArgs().MembersAsync(default!, default!, default);
    }

    [Fact]
    public async Task Events_past_the_retention_are_not_shown_to_the_manager()
    {
        await Record("sami", 1);
        _clock.Now = Start.AddDays(91);

        (await Team(Who("manager", NewsUnit))).Value.Single(p => p.UserId == "sami").StoredEvents.ShouldBe(0);
        (await Events(Who("manager", NewsUnit), "sami")).Value.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_person_who_opted_out_has_nothing_to_show()
    {
        await Record("sami", 2);
        await using (var context = _db.For("acme"))
            await new SetBehaviorOptOutHandler(Who("sami"), new EfRepository<AiBehaviorPreference>(context), new EfRepository<AiBehaviorEvent>(context),
                new EfRepository<AiSettings>(context), Options.Create(_options), _clock).Handle(new SetBehaviorOptOutCommand(true), default);

        (await Events(Who("manager", NewsUnit), "sami")).Value.ShouldBeEmpty();
    }

    [Fact]
    public async Task Without_Organization_the_team_view_is_unavailable()
    {
        _directory.MembersAsync(default!, default!, default).ReturnsForAnyArgs<IReadOnlyList<TeamPerson>>(_ => throw new ModuleUnavailableException("Organization could not be reached."));

        (await Team(Who("manager", NewsUnit))).Status.ShouldBe(ResultStatus.Unavailable);
        (await Events(Who("manager", NewsUnit), "sami")).Status.ShouldBe(ResultStatus.Unavailable);
    }
}
