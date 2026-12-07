using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Http;

/// <summary>
/// Who a manager's team is, from Organization's local read API over a stub: a <c>unit:{id}</c> grant covers that unit and the units
/// below it (not its siblings or parents), <c>tenant</c> every unit, and only current memberships count.
/// </summary>
public sealed class OrganizationTeamDirectoryTests
{
    private static readonly CallerCredentials Caller = new("Bearer t", "acme");
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    // root > news (department) > politics (section); root > sport (department). One ancestor of the root that is not in the tenant.
    private static readonly Guid Above = Guid.Parse("00000000-0000-4000-8000-0000000000a0");
    private static readonly Guid Root = Guid.Parse("00000000-0000-4000-8000-000000000001");
    private static readonly Guid News = Guid.Parse("00000000-0000-4000-8000-000000000002");
    private static readonly Guid Politics = Guid.Parse("00000000-0000-4000-8000-000000000003");
    private static readonly Guid Sport = Guid.Parse("00000000-0000-4000-8000-000000000004");

    private static string P(params Guid[] ids) => string.Concat(ids.Select(i => "/" + i.ToString("N")));

    private static readonly string UnitsJson = $$"""
        [
          { "id": "{{Above}}", "path": "{{P(Above)}}", "nameEn": "Group", "inTenant": false },
          { "id": "{{Root}}", "path": "{{P(Above, Root)}}", "nameEn": "Paper", "inTenant": true },
          { "id": "{{News}}", "path": "{{P(Above, Root, News)}}", "nameEn": "News", "inTenant": true },
          { "id": "{{Politics}}", "path": "{{P(Above, Root, News, Politics)}}", "nameEn": "Politics", "inTenant": true },
          { "id": "{{Sport}}", "path": "{{P(Above, Root, Sport)}}", "nameEn": "Sport", "inTenant": true }
        ]
        """;

    private static string Members(params (string Subject, string Name, string From, string? To)[] members) =>
        "[" + string.Join(",", members.Select(m =>
            $$"""{ "subject": "{{m.Subject}}", "displayName": "{{m.Name}}", "from": "{{m.From}}", "to": {{(m.To is null ? "null" : $"\"{m.To}\"")}} }""")) + "]";

    private static Stub Org(Func<Guid, (HttpStatusCode, string)>? members = null) => new(r =>
    {
        var path = r.RequestUri!.AbsolutePath;
        if (path == "/api/organization/local/units") return (HttpStatusCode.OK, UnitsJson);
        var id = Guid.Parse(path.Split('/')[^2]);
        return members?.Invoke(id) ?? (HttpStatusCode.OK, "[]");
    });

    private static readonly Func<Guid, (HttpStatusCode, string)> Staff = id =>
        id == News ? (HttpStatusCode.OK, Members(("mona", "Mona", "2026-01-01T00:00:00Z", null), ("old", "Old", "2025-01-01T00:00:00Z", "2026-06-01T00:00:00Z")))
        : id == Politics ? (HttpStatusCode.OK, Members(("sami", "Sami", "2026-01-01T00:00:00Z", null), ("soon", "Soon", "2027-01-01T00:00:00Z", null)))
        : id == Sport ? (HttpStatusCode.OK, Members(("rana", "Rana", "2026-01-01T00:00:00Z", null)))
        : (HttpStatusCode.OK, "[]");

    private static OrganizationTeamDirectory Directory(Stub stub) =>
        new(new HttpClient(stub), Options.Create(new AiOptions { ApiBaseUrl = "http://gateway/" }), new FixedClock(Now));

    [Fact]
    public async Task A_department_grant_covers_its_sections_but_not_a_sibling_department()
    {
        var stub = Org(Staff);

        var team = await Directory(stub).MembersAsync([$"unit:{News:N}"], Caller, CancellationToken.None);

        team.Select(p => p.UserId).Order().ShouldBe(["mona", "sami"]);
        team.Single(p => p.UserId == "sami").Units.ShouldBe(["Politics"]);
        team.Single(p => p.UserId == "mona").DisplayName.ShouldBe("Mona");
        stub.Seen.ShouldAllBe(r => r.Headers.GetValues("Authorization").Single() == "Bearer t"); // as the caller
        stub.Seen.Select(r => r.RequestUri!.AbsolutePath).ShouldNotContain($"/api/organization/local/units/{Sport}/members");
    }

    [Fact]
    public async Task A_section_grant_does_not_reach_up_to_its_department()
    {
        var team = await Directory(Org(Staff)).MembersAsync([$"unit:{Politics:N}"], Caller, CancellationToken.None);

        team.Select(p => p.UserId).ShouldBe(["sami"]);
    }

    [Fact]
    public async Task A_tenant_wide_grant_covers_every_unit_of_the_tenant()
    {
        var team = await Directory(Org(Staff)).MembersAsync(["tenant"], Caller, CancellationToken.None);

        team.Select(p => p.UserId).Order().ShouldBe(["mona", "rana", "sami"]);
    }

    [Fact]
    public async Task Ended_and_future_memberships_do_not_count()
    {
        var team = await Directory(Org(Staff)).MembersAsync(["tenant"], Caller, CancellationToken.None);

        team.Select(p => p.UserId).ShouldNotContain("old");
        team.Select(p => p.UserId).ShouldNotContain("soon");
    }

    [Fact]
    public async Task A_unit_whose_members_the_caller_may_not_read_adds_nobody()
    {
        var team = await Directory(Org(id => id == Politics ? (HttpStatusCode.Forbidden, "{}") : Staff(id)))
            .MembersAsync([$"unit:{News:N}"], Caller, CancellationToken.None);

        team.Select(p => p.UserId).ShouldBe(["mona"]);
    }

    [Fact]
    public async Task A_grant_on_an_unknown_unit_or_an_ancestor_outside_the_tenant_gives_no_team()
    {
        (await Directory(Org(Staff)).MembersAsync([$"unit:{Guid.NewGuid():N}"], Caller, CancellationToken.None)).ShouldBeEmpty();
        (await Directory(Org(Staff)).MembersAsync([$"unit:{Above:N}"], Caller, CancellationToken.None)).ShouldBeEmpty();
        (await Directory(Org(Staff)).MembersAsync(["press:A"], Caller, CancellationToken.None)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Without_Organization_the_team_is_unavailable_never_everyone(HttpStatusCode status)
    {
        await Should.ThrowAsync<ModuleUnavailableException>(() =>
            Directory(new Stub(_ => (status, "{}"))).MembersAsync(["tenant"], Caller, CancellationToken.None));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Answers each request as the function says, and remembers the requests.</summary>
    private sealed class Stub(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request);
            var (status, body) = answer(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
