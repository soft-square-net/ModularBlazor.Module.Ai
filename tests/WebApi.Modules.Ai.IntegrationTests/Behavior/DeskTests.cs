using System.Text.Json;
using soft.square.net.WebApi.Modules.Ai.Core.BehaviorAggregate;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Ai.UseCases.Shortcuts;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Behavior;

public sealed class DeskTests
{
    private const string Unit = "7d1f2c34-0000-4000-8000-000000000001";

    private static JsonElement Shifts(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void The_desk_is_the_role_in_the_running_shift_the_user_is_on()
    {
        var shifts = Shifts($$"""
            [
              { "running": false, "ended": false, "unitId": null, "rota": [ { "userId": "u1", "roleKey": "reporter", "isLead": false } ] },
              { "running": true, "ended": false, "unitId": "{{Unit}}", "rota": [
                  { "userId": "u9", "roleKey": "desk-chief", "isLead": true },
                  { "userId": "u1", "roleKey": "sub-editor", "isLead": false } ] }
            ]
            """);

        var desk = ShiftsDeskReader.Find(shifts, "u1");

        desk.ShouldBe(new DeskInfo("sub-editor", null, false, Guid.Parse(Unit)));
    }

    [Fact]
    public void Off_shift_or_in_an_ended_shift_there_is_no_desk()
    {
        ShiftsDeskReader.Find(Shifts("[]"), "u1").ShouldBeNull();
        ShiftsDeskReader.Find(Shifts("""[ { "running": true, "ended": true, "rota": [ { "userId": "u1", "roleKey": "reporter" } ] } ]"""), "u1").ShouldBeNull();
        ShiftsDeskReader.Find(Shifts("""[ { "running": true, "ended": false, "rota": [ { "userId": "u2", "roleKey": "reporter" } ] } ]"""), "u1").ShouldBeNull();
        ShiftsDeskReader.Find(Shifts("{}"), "u1").ShouldBeNull();
    }

    [Fact]
    public void Every_library_chip_is_a_shortcut_an_event_may_name()
    {
        ShortcutLibrary.Defaults.Select(d => d.Id).Order().ShouldBe(BehaviorEvents.Shortcuts.Order());
        BehaviorEvents.SubjectFor(BehaviorEventTypes.ShortcutUsed, "seo").ShouldBeTrue();
        BehaviorEvents.SubjectFor(BehaviorEventTypes.ShortcutUsed, "anything else").ShouldBeFalse();
        BehaviorEvents.SubjectFor(BehaviorEventTypes.ViewSwitched, "amp").ShouldBeTrue();
        BehaviorEvents.SubjectFor(BehaviorEventTypes.SelectionChanged, null).ShouldBeTrue();
        BehaviorEvents.SubjectFor(BehaviorEventTypes.SelectionChanged, "part-7").ShouldBeFalse();
    }
}
