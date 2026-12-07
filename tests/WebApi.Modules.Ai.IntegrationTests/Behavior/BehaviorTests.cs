using Microsoft.Extensions.Options;
using NSubstitute;
using soft.square.net.WebApi.Contracts.Security;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.UsageAggregate;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Ai.IntegrationTests.Data;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Behavior;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;
using soft.square.net.WebApi.Modules.Ai.UseCases.Settings;
using soft.square.net.WebApi.Modules.Ai.UseCases.Shortcuts;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Behavior;

/// <summary>
/// Behavior events and shortcut chips on real EF (SQLite): tracking is on by default, nothing is stored while it is off (the tenant's
/// saved choice, or a user's opt-out), events carry no text, expired ones are purged (90 days by default, also for events stored
/// under a longer setting), a user reads and deletes only their own, and the chips adapt to the desk's role.
/// </summary>
public sealed class BehaviorTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly AiDatabase _db = new();
    private readonly Clock _clock = new(Start);
    private readonly AiOptions _options = new();

    public void Dispose() => _db.Dispose();

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static IAccessScopes Who(string user, bool escalate = false)
    {
        var access = Substitute.For<IAccessScopes>();
        access.UserId.Returns(user);
        access.HasPermissionAsync(AiPermissions.Escalate, Arg.Any<CancellationToken>()).Returns(escalate);
        return access;
    }

    private async Task Tracking(string tenant, bool on, params PolicyChange[] policies)
    {
        await using var context = _db.For(tenant);
        var settings = AiSettings.Default();
        settings.Update("admin", true, null, policies, Start, trackBehavior: on);
        await new EfRepository<AiSettings>(context).AddAsync(settings);
    }

    private async Task<BehaviorRecorded> Record(string tenant, string user, params BehaviorEventInput[] events)
    {
        await using var context = _db.For(tenant);
        var handler = new RecordBehaviorHandler(Who(user), new EfRepository<AiSettings>(context), new EfRepository<AiBehaviorPreference>(context),
            new EfRepository<AiBehaviorEvent>(context), Options.Create(_options), _clock);
        var result = await handler.Handle(new RecordBehaviorCommand(new RecordBehaviorRequest(events)), default);
        result.IsSuccess.ShouldBeTrue(string.Join(";", result.Errors.Concat(result.ValidationErrors.Select(e => e.ErrorMessage))));
        return result.Value;
    }

    private async Task OptOut(string tenant, string user, bool optedOut)
    {
        await using var context = _db.For(tenant);
        var handler = new SetBehaviorOptOutHandler(Who(user), new EfRepository<AiBehaviorPreference>(context), new EfRepository<AiBehaviorEvent>(context),
            new EfRepository<AiSettings>(context), Options.Create(_options), _clock);
        (await handler.Handle(new SetBehaviorOptOutCommand(optedOut), default)).IsSuccess.ShouldBeTrue();
    }

    private async Task<List<AiBehaviorEvent>> All(string tenant)
    {
        await using var context = _db.For(tenant);
        return await new EfRepository<AiBehaviorEvent>(context).ListAsync(new ExpiredBehaviorSpec(null));
    }

    private static BehaviorEventInput View(string view) => new(BehaviorEventTypes.ViewSwitched, view, "post.news");

    [Fact]
    public async Task Tracking_is_on_by_default_for_a_tenant_that_never_saved_settings()
    {
        // No settings row at all: the default is on.
        var recorded = await Record("acme", "u1", View("mobile"), new BehaviorEventInput(BehaviorEventTypes.SelectionChanged));
        recorded.ShouldBe(new BehaviorRecorded(2, null));
        (await All("acme")).Count.ShouldBe(2);
        AiSettings.Default().TrackBehavior.ShouldBeTrue();

        await using var context = _db.For("acme");
        var privacy = await new GetBehaviorPrivacyHandler(Who("u1"), new EfRepository<AiSettings>(context), new EfRepository<AiBehaviorPreference>(context),
            new EfRepository<AiBehaviorEvent>(context), Options.Create(_options)).Handle(new GetBehaviorPrivacyQuery(), default);
        privacy.Value.TenantTracking.ShouldBeTrue();
        privacy.Value.Active.ShouldBeTrue();
        privacy.Value.RetentionDays.ShouldBe(90);
    }

    [Fact]
    public async Task Nothing_is_stored_while_the_tenant_has_tracking_off()
    {
        await Tracking("beta", on: false);
        (await Record("beta", "u1", View("mobile"))).Reason.ShouldBe("tenant-off");
        (await All("beta")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_tenant_that_saved_tracking_off_keeps_it_off_and_one_that_never_saved_reads_on()
    {
        await Tracking("beta", on: false);

        await using (var context = _db.For("beta"))
        {
            var read = await new GetSettingsHandler(new EfRepository<AiSettings>(context), new EfRepository<AiUsageRecord>(context), Options.Create(_options), _clock)
                .Handle(new GetSettingsQuery(), default);
            read.Value.TrackBehavior.ShouldBeFalse(); // the stored choice is kept
        }

        await using (var context = _db.For("fresh"))
        {
            var read = await new GetSettingsHandler(new EfRepository<AiSettings>(context), new EfRepository<AiUsageRecord>(context), Options.Create(_options), _clock)
                .Handle(new GetSettingsQuery(), default);
            read.Value.TrackBehavior.ShouldBeTrue();
        }

        // A save that does not name tracking (an older client) leaves it on, not off.
        new UpdateSettingsCommand(0, true, null, []).TrackBehavior.ShouldBeTrue();
    }

    [Fact]
    public async Task Nothing_is_stored_for_a_user_who_opted_out_but_others_are_still_recorded()
    {
        await Tracking("acme", on: true);
        await OptOut("acme", "u1", true);

        (await Record("acme", "u1", View("amp"))).ShouldBe(new BehaviorRecorded(0, "opted-out"));
        (await Record("acme", "u2", View("amp"))).Recorded.ShouldBe(1);

        (await All("acme")).ShouldHaveSingleItem().UserId.ShouldBe("u2");
    }

    [Fact]
    public async Task Opting_out_deletes_what_was_stored_and_opting_back_in_records_again()
    {
        await Tracking("acme", on: true);
        await Record("acme", "u1", View("amp"), View("mobile"));
        (await All("acme")).Count.ShouldBe(2);

        await OptOut("acme", "u1", true);
        (await All("acme")).ShouldBeEmpty();

        await OptOut("acme", "u1", false);
        (await Record("acme", "u1", View("tablet"))).Recorded.ShouldBe(1);
    }

    [Fact]
    public async Task Turning_tracking_off_in_the_settings_deletes_what_it_recorded()
    {
        await Tracking("acme", on: true);
        await Record("acme", "u1", View("amp"));
        await Record("acme", "u2", View("mobile"));

        await using (var context = _db.For("acme"))
        {
            var handler = new UpdateSettingsHandler(new EfRepository<AiSettings>(context), new EfRepository<AiProvider>(context),
                new EfRepository<AiUsageRecord>(context), Who("admin"), Options.Create(_options), _clock, new EfRepository<AiBehaviorEvent>(context));
            var saved = await handler.Handle(new UpdateSettingsCommand(1, true, null, [], TrackBehavior: false), default);
            saved.IsSuccess.ShouldBeTrue();
            saved.Value.TrackBehavior.ShouldBeFalse();
        }

        (await All("acme")).ShouldBeEmpty();
        (await Record("acme", "u1", View("amp"))).Reason.ShouldBe("tenant-off");
    }

    [Fact]
    public async Task Events_expire_after_the_retention_period_and_are_purged()
    {
        _options.BehaviorRetentionDays = 30;
        await Tracking("acme", on: true);
        await Record("acme", "u1", View("amp"));
        (await All("acme")).ShouldHaveSingleItem().ExpiresAt.ShouldBe(Start.AddDays(30));

        _clock.Now = Start.AddDays(31);
        await Record("acme", "u1", View("mobile"));

        var left = (await All("acme")).ShouldHaveSingleItem();
        left.Subject.ShouldBe("mobile"); // the first one was purged on the way
        left.ExpiresAt.ShouldBe(Start.AddDays(61));
    }

    [Fact]
    public async Task A_shorter_retention_also_applies_to_events_stored_under_a_longer_one()
    {
        _options.BehaviorRetentionDays = 365;
        await Tracking("acme", on: true);
        await Record("acme", "u1", View("amp"));
        (await All("acme")).ShouldHaveSingleItem().ExpiresAt.ShouldBe(Start.AddDays(365));

        // The operator moves to 90 days; 91 days later the event is no longer read, and the purge job removes it.
        _options.BehaviorRetentionDays = 90;
        _clock.Now = Start.AddDays(91);
        await using (var context = _db.For("acme"))
        {
            var mine = await new ListMyBehaviorHandler(Who("u1"), new EfRepository<AiBehaviorEvent>(context), Options.Create(_options), _clock)
                .Handle(new ListMyBehaviorQuery(), default);
            mine.Value.ShouldBeEmpty();

            var purged = await new PurgeBehaviorHandler(new EfRepository<AiBehaviorEvent>(context), Options.Create(_options), _clock)
                .Handle(new PurgeBehaviorCommand(), default);
            purged.Value.ShouldBe(1);
        }

        (await All("acme")).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_purge_keeps_events_inside_the_retention_and_touches_only_its_tenant()
    {
        await Tracking("acme", on: true);
        await Tracking("beta", on: true);
        await Record("acme", "u1", View("amp"));
        await Record("beta", "u1", View("amp"));
        _clock.Now = Start.AddDays(10);
        await Record("acme", "u1", View("mobile"));

        _clock.Now = Start.AddDays(95); // the first acme event is 95 days old, the second 85
        await using (var context = _db.For("acme"))
            (await new PurgeBehaviorHandler(new EfRepository<AiBehaviorEvent>(context), Options.Create(_options), _clock)
                .Handle(new PurgeBehaviorCommand(), default)).Value.ShouldBe(1);

        (await All("acme")).ShouldHaveSingleItem().Subject.ShouldBe("mobile");
        (await All("beta")).ShouldHaveSingleItem(); // another tenant's purge runs in its own scope
    }

    [Fact]
    public async Task The_default_retention_is_90_days_and_zero_keeps_events_until_deleted()
    {
        new AiOptions().BehaviorRetentionDays.ShouldBe(90);
        await Tracking("acme", on: true);
        await Record("acme", "u1", View("tablet"));
        (await All("acme")).ShouldHaveSingleItem().ExpiresAt.ShouldBe(Start.AddDays(90));
        await using (var context = _db.For("acme"))
            await new EfRepository<AiBehaviorEvent>(context).DeleteRangeAsync(new ExpiredBehaviorSpec(null));

        _options.BehaviorRetentionDays = 0;
        await Record("acme", "u1", View("amp"));
        (await All("acme")).ShouldHaveSingleItem().ExpiresAt.ShouldBeNull();
    }

    [Theory]
    [InlineData("view-switched", "a headline about floods")]
    [InlineData("view-switched", null)]
    [InlineData("selection-changed", "part-7")]
    [InlineData("shortcut-used", "My secret draft")]
    [InlineData("typed-text", null)]
    public async Task An_event_that_could_carry_text_or_an_unknown_kind_is_refused_and_nothing_is_stored(string type, string? subject)
    {
        await Tracking("acme", on: true);
        await using var context = _db.For("acme");
        var handler = new RecordBehaviorHandler(Who("u1"), new EfRepository<AiSettings>(context), new EfRepository<AiBehaviorPreference>(context),
            new EfRepository<AiBehaviorEvent>(context), Options.Create(_options), _clock);

        var result = await handler.Handle(new RecordBehaviorCommand(new RecordBehaviorRequest([new BehaviorEventInput(type, subject)])), default);

        result.IsSuccess.ShouldBeFalse();
        (await All("acme")).ShouldBeEmpty();
    }

    [Fact]
    public void An_event_has_no_free_text_field_and_every_text_field_is_bounded()
    {
        // The stored shape is the guarantee: only closed-list tokens and bounded keys, no body, no title, no free note.
        var texts = typeof(AiBehaviorEvent).GetProperties().Where(p => p.PropertyType == typeof(string)).Select(p => p.Name).Order().ToArray();
        texts.ShouldBe(["PostKind", "Subject", "TenantId", "Type", "UserId"]);
        BehaviorEvents.SubjectLength.ShouldBeLessThanOrEqualTo(24);
        BehaviorEventTypes.All.ShouldBe(["view-switched", "selection-changed", "saved", "published", "shortcut-used"]);
    }

    [Fact]
    public async Task A_user_reads_and_deletes_only_their_own_events()
    {
        await Tracking("acme", on: true);
        await Record("acme", "u1", View("amp"));
        await Record("acme", "u2", View("mobile"), View("tablet"));

        await using var context = _db.For("acme");
        var list = await new ListMyBehaviorHandler(Who("u2"), new EfRepository<AiBehaviorEvent>(context), Options.Create(_options), _clock).Handle(new ListMyBehaviorQuery(), default);
        list.Value.Select(e => e.Subject).Order().ShouldBe(["mobile", "tablet"]);

        var deleted = await new DeleteMyBehaviorHandler(Who("u2"), new EfRepository<AiBehaviorEvent>(context)).Handle(new DeleteMyBehaviorCommand(), default);
        deleted.Value.ShouldBe(2);
        (await All("acme")).ShouldHaveSingleItem().UserId.ShouldBe("u1");
    }

    [Fact]
    public async Task Another_tenants_events_are_never_seen()
    {
        await Tracking("acme", on: true);
        await Tracking("beta", on: true);
        await Record("acme", "u1", View("amp"));

        (await All("beta")).ShouldBeEmpty();
        await using var context = _db.For("beta");
        var privacy = await new GetBehaviorPrivacyHandler(Who("u1"), new EfRepository<AiSettings>(context), new EfRepository<AiBehaviorPreference>(context),
            new EfRepository<AiBehaviorEvent>(context), Options.Create(_options)).Handle(new GetBehaviorPrivacyQuery(), default);
        privacy.Value.StoredEvents.ShouldBe(0);
        privacy.Value.Active.ShouldBeTrue();
    }

    // ---- shortcut chips ----

    private async Task<NextShortcuts> Next(string tenant, string user, DeskInfo? desk, string? view = null, bool escalate = false)
    {
        await using var context = _db.For(tenant);
        var desks = Substitute.For<IDeskReader>();
        desks.GetAsync(user, Arg.Any<CallerCredentials>(), Arg.Any<CancellationToken>()).Returns(desk);
        var router = new AiRouter(new EfRepository<AiSettings>(context), new EfRepository<AiProvider>(context), new EfRepository<AiUsageRecord>(context),
            Substitute.For<IChatClientFactory>(), Options.Create(_options), _clock);
        var handler = new GetNextShortcutsHandler(Who(user, escalate), desks, new EfRepository<AiSettings>(context),
            new EfRepository<AiBehaviorPreference>(context), new EfRepository<AiBehaviorEvent>(context), router, Options.Create(_options), _clock);
        var result = await handler.Handle(new GetNextShortcutsQuery("post.news", view, new CallerCredentials("Bearer x", tenant)), default);
        result.IsSuccess.ShouldBeTrue();
        return result.Value;
    }

    private static string[] Ids(NextShortcuts next) => [.. next.Chips.Select(c => c.Id)];

    [Fact]
    public async Task The_chips_adapt_to_the_desk_role()
    {
        await Tracking("acme", on: false);

        var subEditor = await Next("acme", "u1", new DeskInfo("sub-editor", "Sub-editor", false, Guid.NewGuid()));
        var designer = await Next("acme", "u1", new DeskInfo("layout-designer", "Layout designer", false, Guid.NewGuid()));
        var reporter = await Next("acme", "u1", new DeskInfo("reporter", "Reporter", false, null));

        Ids(subEditor).Take(2).ShouldBe(["seo", "rephrase"]);
        Ids(designer).Take(2).ShouldBe(["explain", "style"]);
        Ids(reporter).First().ShouldBe("compose"); // a reporter writes first
        Ids(reporter).ShouldNotBe(Ids(designer));
        subEditor.RoleKey.ShouldBe("sub-editor");
        subEditor.Chips.First(c => c.Id == "rephrase").Reason.ShouldBe("role");
    }

    [Fact]
    public async Task Without_a_desk_the_chips_are_the_library_defaults()
    {
        var next = await Next("acme", "u1", null);

        Ids(next).ShouldBe(["seo", "compose", "rephrase", "explain"]);
        next.RoleKey.ShouldBeNull();
        next.Chips.ShouldAllBe(c => c.Reason == "default");
        next.Personalized.ShouldBeFalse();
    }

    [Fact]
    public async Task The_mobile_and_amp_views_favor_styling()
    {
        var plain = await Next("acme", "u1", null, view: "desktop");
        var mobile = await Next("acme", "u1", null, view: "mobile");

        Ids(plain).ShouldNotContain("style");
        Ids(mobile).ShouldContain("style");
    }

    [Fact]
    public async Task A_chip_the_tenant_turned_off_is_not_offered()
    {
        await Tracking("acme", on: false, new PolicyChange(Capabilities.Analyze, RoutingMode.Off, null, null));

        var next = await Next("acme", "u1", new DeskInfo("layout-designer", "Layout designer", false, null));

        Ids(next).ShouldNotContain("explain");
        Ids(next).ShouldNotContain("style");
    }

    [Fact]
    public async Task Deep_review_is_offered_only_with_the_escalate_right_and_an_allowed_route()
    {
        var chief = new DeskInfo("desk-chief", "Desk chief", true, null);
        await Tracking("acme", on: false);

        Ids(await Next("acme", "u1", chief, escalate: false)).ShouldNotContain("deep-review");
        // With the right but no external provider the route is refused, so the chip is not offered either.
        Ids(await Next("acme", "u1", chief, escalate: true)).ShouldNotContain("deep-review");
    }

    [Fact]
    public async Task The_users_own_recent_use_moves_a_chip_up_only_while_tracking_is_active_for_them()
    {
        await Tracking("acme", on: true);
        var reporter = new DeskInfo("clerk", null, false, null);
        for (var i = 0; i < 4; i++) await Record("acme", "u1", new BehaviorEventInput(BehaviorEventTypes.ShortcutUsed, "explain"));

        var tracked = await Next("acme", "u1", reporter);
        Ids(tracked).First().ShouldBe("seo");
        tracked.Chips.First(c => c.Id == "explain").Reason.ShouldBe("recent");
        Ids(tracked).IndexOf("explain").ShouldBeLessThan(Ids(await Next("acme", "u2", reporter)).IndexOf("explain") is var other and >= 0 ? other : int.MaxValue);
        tracked.Personalized.ShouldBeTrue();

        // Opting out deletes the events and ignores them: the same user gets the defaults again.
        await OptOut("acme", "u1", true);
        var after = await Next("acme", "u1", reporter);
        after.Personalized.ShouldBeFalse();
        after.Chips.ShouldAllBe(c => c.Reason == "default");
    }

    [Fact]
    public async Task Another_users_behavior_never_changes_my_chips()
    {
        await Tracking("acme", on: true);
        for (var i = 0; i < 6; i++) await Record("acme", "u2", new BehaviorEventInput(BehaviorEventTypes.ShortcutUsed, "style"));

        var mine = await Next("acme", "u1", null);

        Ids(mine).ShouldBe(["seo", "compose", "rephrase", "explain"]);
        mine.Personalized.ShouldBeFalse();
    }
}
