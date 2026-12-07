using System.Text.Json.Nodes;
using ModularBlazor.Ai.Training;
using soft.square.net.WebApi.Modules.Ai.Core.SettingsAggregate;
using soft.square.net.WebApi.Modules.Ai.Core.TrainingAggregate;
using soft.square.net.WebApi.Modules.Ai.UseCases.Training;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Training;

/// <summary>Shared adapters: registered on contribute data only, named by dataset hashes only, and retired by a withdrawal deadline.</summary>
public sealed class SharedAdapterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly string Mine = new('a', 64);
    private static readonly string Theirs = new('b', 64);
    private static readonly string Third = new('c', 64);

    private static TrainingDataset Dataset(TrainingConsent level = TrainingConsent.Contribute, string? hash = null) =>
        Fakes.WithId(TrainingDataset.Create("seo", 1, level, 3, "{}", hash ?? Mine, "x\n", "admin", Now), 1);

    private static AdapterVersion Shared(params string[] sources) =>
        Fakes.WithId(AdapterVersion.RegisterShared("seo", "qwen3:4b", "qwen3-4b-seo-shared-1", Dataset(), sources.Length > 0 ? sources : [Mine, Theirs], "trainer", Now), 1);

    [Fact]
    public void A_shared_adapter_keeps_only_the_sorted_hashes_and_counts_its_contributors()
    {
        var adapter = Shared(Theirs.ToUpperInvariant(), Mine, Mine);

        adapter.Kind.ShouldBe(AdapterKind.Shared);
        adapter.SourceHashes.ShouldBe([Mine, Theirs]);
        var dto = AdapterDto.From(adapter);
        dto.Kind.ShouldBe("shared");
        dto.Contributors.ShouldBe(2);
        AdapterDto.From(Fakes.WithId(AdapterVersion.Register("seo", "qwen3:4b", "own-v1", Dataset(TrainingConsent.OwnAdapter), "t", Now), 2)).Kind.ShouldBe("own");
    }

    [Fact]
    public void A_shared_adapter_needs_a_contribute_dataset_that_is_one_of_at_least_two_sources()
    {
        Should.Throw<DomainException>(() => AdapterVersion.RegisterShared("seo", "qwen3:4b", "s", Dataset(TrainingConsent.OwnAdapter), [Mine, Theirs], "t", Now));
        Should.Throw<DomainException>(() => Shared(Mine)).Message.ShouldContain("at least 2");
        Should.Throw<DomainException>(() => Shared(Theirs, Third)).Message.ShouldContain("not one of");
        Should.Throw<DomainException>(() => Shared(Mine, "acme-news")).Message.ShouldContain("SHA-256");
    }

    [Fact]
    public void A_withdrawal_sets_a_deadline_the_earliest_one_stays_and_past_it_the_adapter_does_not_serve()
    {
        var adapter = Shared(Mine, Theirs, Third);

        adapter.Withdraw(new string('d', 64), Now.AddDays(1)).ShouldBeFalse(); // not a source
        adapter.RetireBy.ShouldBeNull();
        adapter.Withdraw(Theirs, Now.AddDays(14)).ShouldBeTrue();
        adapter.Withdraw(Third, Now.AddDays(20)).ShouldBeTrue();
        adapter.RetireBy.ShouldBe(Now.AddDays(14));
        adapter.ServesAt(Now.AddDays(13)).ShouldBeTrue();
        adapter.ServesAt(Now.AddDays(14)).ShouldBeFalse();
    }

    [Fact]
    public void A_withdrawn_candidate_is_not_promoted_and_an_own_adapter_has_nothing_to_withdraw()
    {
        var adapter = Shared();
        adapter.Withdraw(Theirs, Now.AddDays(14));

        Should.Throw<DomainException>(() => adapter.Promote(null, "qwen3:4b", 10, Now)).Message.ShouldContain("withdrew");
        var own = AdapterVersion.Register("seo", "qwen3:4b", "own-v1", Dataset(TrainingConsent.OwnAdapter), "t", Now);
        Should.Throw<DomainException>(() => own.Withdraw(Mine, Now));
    }

    // ---- the tool's shared steps ---------------------------------------------------------------------------------------

    [Fact]
    public void Each_source_tenant_has_its_own_token_variable() =>
        TrainingSteps.TokenVariable("acme-news").ShouldBe("AI_TRAINING_TOKEN_ACME_NEWS");

    [Fact]
    public void The_newest_contribute_dataset_is_the_one_shared()
    {
        var list = JsonNode.Parse("""
            [ { "id": 9, "version": 4, "consentLevel": "own-adapter" }, { "id": 7, "version": 3, "consentLevel": "contribute" },
              { "id": 5, "version": 2, "consentLevel": "contribute" } ]
            """)!.AsArray();

        TrainingSteps.LatestContribute(list)!["id"]!.GetValue<int>().ShouldBe(7);
        TrainingSteps.LatestContribute(JsonNode.Parse("""[ { "id": 1, "version": 1, "consentLevel": "own-adapter" } ]""")!.AsArray()).ShouldBeNull();
    }

    [Fact]
    public void A_source_withdrew_when_its_tenant_stopped_contributing_or_its_dataset_is_gone()
    {
        SharedSource[] sources = [new("acme", 1, 1, Mine), new("globex", 2, 1, Theirs), new("initech", 3, 1, Third)];
        var now = new Dictionary<string, (string Consent, IReadOnlyCollection<string> Hashes)>
        {
            ["acme"] = ("contribute", [Mine.ToUpperInvariant()]),
            ["globex"] = ("own-adapter", [Theirs]),
            ["initech"] = ("contribute", [new string('e', 64)]),
        };

        TrainingSteps.Withdrawn(sources, now).Select(s => s.Tenant).ShouldBe(["globex", "initech"]);
    }

    [Fact]
    public void The_shared_serving_name_depends_on_the_sources_only_and_names_no_tenant()
    {
        var name = TrainingSteps.SharedServingName("qwen3:4b", "seo", [Theirs, Mine]);

        name.ShouldStartWith("qwen3-4b-seo-shared-");
        name.Length.ShouldBe("qwen3-4b-seo-shared-".Length + 8);
        TrainingSteps.SharedServingName("qwen3:4b", "seo", [Mine, Theirs]).ShouldBe(name);
        TrainingSteps.SharedServingName("qwen3:4b", "seo", [Mine, Third]).ShouldNotBe(name);
    }
}
