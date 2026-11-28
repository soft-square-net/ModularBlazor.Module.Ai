using System.Text.Json;
using soft.square.net.WebApi.Modules.Ai.Client;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests.Panel;

/// <summary>The Assistant panel's model of a keywords suggestion (the client's types, as the panel reads them).</summary>
public sealed class KeywordChoicesTests
{
    private static KeywordsPatch Patch(bool? matched, bool multiple = true, params KeywordCandidate[] candidates) => new()
    {
        Candidates = candidates,
        Fields = [new KeywordValue { Key = "keywords", Multiple = multiple }],
        Matched = matched
    };

    private static KeywordCandidate Name(string label, bool exact = false, params (int Id, string Name)[] matches) => new()
    {
        Label = label,
        Culture = "ar",
        Exact = exact,
        Matches = [.. matches.Select(m => new ConceptMatch { Id = m.Id, Name = m.Name, Type = "Place", Score = 1 })]
    };

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Rows_show_each_name_with_its_matches_and_mark_only_the_exact_one()
    {
        var patch = Patch(true, true,
            Name("القاهرة", exact: true, (2, "القاهرة"), (3, "القاهرة الكبرى")),
            Name("فيضانات", exact: false, (9, "فيضان")),
            Name("سيول"));

        var rows = KeywordChoices.Rows(patch);

        rows.Select(r => r.State).ShouldBe([KeywordRowState.Matched, KeywordRowState.Matched, KeywordRowState.NoMatch]);
        rows[0].Choices.Select(c => c.Exact).ShouldBe([true, false]);
        rows[1].Choices.Single().Exact.ShouldBeFalse();
        rows[2].Choices.ShouldBeEmpty();
    }

    [Fact]
    public void Only_exact_matches_start_ticked()
    {
        var patch = Patch(true, true, Name("القاهرة", true, (2, "القاهرة"), (3, "x")), Name("فيضانات", false, (9, "فيضان")));

        KeywordChoices.Initial(patch).ShouldBe([2]);
    }

    [Fact]
    public void Without_Keywords_the_names_are_hints_and_nothing_is_ticked()
    {
        var patch = Patch(false, true, Name("القاهرة", true, (2, "القاهرة")));

        KeywordChoices.Rows(patch).Single().State.ShouldBe(KeywordRowState.Hint);
        KeywordChoices.Initial(patch).ShouldBeEmpty();
        KeywordChoices.Initial(Patch(null, true, Name("Cairo"))).ShouldBeEmpty(); // an older server: no "matched"
    }

    [Fact]
    public void Ticked_concepts_are_added_to_the_list_once_keeping_the_ones_there()
    {
        var content = Json("""{ "headline": "h", "keywords": ["41", "2"] }""");

        var into = KeywordChoices.Into(content, Patch(true), [2, 7, 7]);

        into.GetProperty("keywords").EnumerateArray().Select(e => e.GetString()).ShouldBe(["41", "2", "7"]);
        into.GetProperty("headline").GetString().ShouldBe("h");
    }

    [Fact]
    public void A_single_value_is_only_set_when_empty()
    {
        KeywordChoices.Into(Json("""{ "keywords": "" }"""), Patch(true, multiple: false), [7, 8]).GetProperty("keywords").GetString().ShouldBe("7");
        KeywordChoices.Into(Json("""{ "keywords": "41" }"""), Patch(true, multiple: false), [7]).GetProperty("keywords").GetString().ShouldBe("41");
    }

    [Fact]
    public void Nothing_ticked_or_no_Keyword_value_leaves_the_values_as_they_are()
    {
        var content = Json("""{ "keywords": ["41"] }""");

        KeywordChoices.Into(content, Patch(true), []).GetRawText().ShouldBe(content.GetRawText());
        KeywordChoices.Into(content, new KeywordsPatch { Matched = true }, [7]).GetRawText().ShouldBe(content.GetRawText());
    }

    [Fact]
    public void The_picker_gets_the_names_for_each_Keyword_value()
    {
        var patch = Patch(true, true, Name("القاهرة"), Name(" القاهرة "), Name("Cairo"));

        var suggestions = KeywordChoices.Suggestions(patch);
        suggestions.Keys.ShouldBe(["keywords"]);
        suggestions["keywords"].ShouldBe(["القاهرة", "Cairo"]);
        KeywordChoices.Suggestions(new KeywordsPatch { Candidates = [Name("x")] }).ShouldBeEmpty();
    }
}
