using soft.square.net.WebApi.Modules.Ai.Core;
using soft.square.net.WebApi.Modules.Ai.UseCases.Jobs;
using soft.square.net.WebApi.Modules.Ai.UseCases.Seo;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Compose;

/// <summary>POST /compose: start a compose or rephrase job for one text value (202 with the job id; the text streams as <c>ai.chunk</c>).</summary>
public sealed record StartComposeCommand(ComposeRequest Request, CallerCredentials Caller) : ICommand<Result<JobStarted>>;

public sealed class StartComposeHandler(JobStarter starter) : ICommandHandler<StartComposeCommand, Result<JobStarted>>
{
    public async ValueTask<Result<JobStarted>> Handle(StartComposeCommand command, CancellationToken ct)
    {
        var r = command.Request;
        if (r.PostId <= 0) return Invalid(nameof(r.PostId), "Name the post.");
        if (string.IsNullOrWhiteSpace(r.Part) || (!r.Part.StartsWith("prop:", StringComparison.Ordinal) && !r.Part.StartsWith("content:", StringComparison.Ordinal)))
            return Invalid(nameof(r.Part), "Name a part: prop:{key} or content:{id}.");
        if (!TextModes.IsKnown(r.Mode)) return Invalid(nameof(r.Mode), "The mode is compose or rephrase.");
        if (r.Culture is not ({ Length: 2 } or { Length: 5 })) return Invalid(nameof(r.Culture), "The culture is a language code such as 'ar' or 'en'.");
        if (r.Style is { } style && !ComposeStyles.IsKnown(style))
            return Invalid(nameof(r.Style), $"The style is one of: {string.Join(", ", ComposeStyles.All)}.");
        if (r.Instruction is { Length: > ComposeRequest.MaxInstruction })
            return Invalid(nameof(r.Instruction), $"Keep the instruction under {ComposeRequest.MaxInstruction} characters.");
        return await starter.StartAsync(Capabilities.Compose, r, command.Caller, ct);
    }

    private static Result<JobStarted> Invalid(string field, string message) => Result<JobStarted>.Invalid(new ValidationError(field, message));
}

/// <summary>GET /compose/values?postId=&amp;part=: the text values of a part the assistant may write (for the panel's picker).</summary>
public sealed record ListComposeValuesQuery(int PostId, string Part, CallerCredentials Caller) : IQuery<Result<IReadOnlyList<ComposeValueInfo>>>;

/// <summary>One writable value: its key and title, whether it is rich text, its limit and what the caller may do to rich text.</summary>
public sealed record ComposeValueInfo(string Key, string Label, bool RichText, bool Required, int? MaxLength, string Level, bool Empty, int BaseVersion);

public sealed class ListComposeValuesHandler(IComposeValues values) : IQueryHandler<ListComposeValuesQuery, Result<IReadOnlyList<ComposeValueInfo>>>
{
    public async ValueTask<Result<IReadOnlyList<ComposeValueInfo>>> Handle(ListComposeValuesQuery query, CancellationToken ct)
    {
        if (query.PostId <= 0 || string.IsNullOrWhiteSpace(query.Part))
            return Result<IReadOnlyList<ComposeValueInfo>>.Invalid(new ValidationError(nameof(query.Part), "Name the post and a part."));
        try
        {
            var found = await values.ReadAsync(query.PostId, query.Part, null, query.Caller, ct);
            return found.Code == "not-found"
                ? Result<IReadOnlyList<ComposeValueInfo>>.NotFound(found.Message ?? "The part was not found, or you may not see it.")
                : Result<IReadOnlyList<ComposeValueInfo>>.Success([.. found.Values.Select(v => new ComposeValueInfo(v.Key, v.Label, v.RichText, v.Required,
                    v.MaxLength, ComposeCapability.LevelName(v.Level), RichTextRules.Plain(v.Current).Length == 0, v.BaseVersion))]);
        }
        catch (ModuleUnavailableException e)
        {
            return Result<IReadOnlyList<ComposeValueInfo>>.Unavailable(e.Message);
        }
    }
}

/// <summary>
/// POST /compose/apply: the editor's go-ahead for a composed text, as they may have changed it. <see cref="BaseVersion"/> is the
/// version the suggestion was made for.
/// </summary>
public sealed record ComposeApplyRequest(int PostId, string Part, string Key, string Text, int BaseVersion);

/// <summary>What was saved: the text as Content got it (cleaned to the caller's right) and the level of that right.</summary>
public sealed record ComposeApplied(string Text, string Level, bool Cleaned);

public sealed record ApplyComposeCommand(ComposeApplyRequest Request, CallerCredentials Caller) : ICommand<Result<ComposeApplied>>;

/// <summary>
/// Saves a composed text through Content as the editor (the way the studio's in-place edit does): the value is read again, the text
/// is cleaned again to what the caller may write, and Content has the last word on rights, version and the field's rules. A moved
/// version is a 409 and nothing is saved; the module never saves a value Content would not let the editor type.
/// </summary>
public sealed class ApplyComposeHandler(IComposeValues values) : ICommandHandler<ApplyComposeCommand, Result<ComposeApplied>>
{
    public async ValueTask<Result<ComposeApplied>> Handle(ApplyComposeCommand command, CancellationToken ct)
    {
        var r = command.Request;
        if (r.PostId <= 0 || string.IsNullOrWhiteSpace(r.Part) || string.IsNullOrWhiteSpace(r.Key))
            return Result<ComposeApplied>.Invalid(new ValidationError(nameof(r.Part), "Name the post, the part and the value."));
        if (string.IsNullOrWhiteSpace(r.Text)) return Result<ComposeApplied>.Invalid(new ValidationError(nameof(r.Text), "There is no text to save."));

        try
        {
            var found = await values.ReadAsync(r.PostId, r.Part, r.Key, command.Caller, ct);
            if (found.Values.Count != 1)
                return found.Code == "not-found"
                    ? Result<ComposeApplied>.NotFound(found.Message ?? "The value was not found, or you may not see it.")
                    : Result<ComposeApplied>.Invalid(new ValidationError(nameof(r.Key), found.Message ?? "The assistant cannot write that value."));
            var value = found.Values[0];

            if (value.BaseVersion != r.BaseVersion)
                return Result<ComposeApplied>.Conflict("The text changed since this was suggested: ask again on the new version.");
            if (value.RichText && value.Level == RichLevel.None)
                return Result<ComposeApplied>.Forbidden("You may not change rich text here (content.richtext.basic or content.richtext.full).");
            if (value.RichText && value.Level == RichLevel.Basic && RichTextRules.HasFullFormatting(value.Current))
                return Result<ComposeApplied>.Forbidden("This text has links, headings, lists or quotes, which your rich text right does not let you change.");

            var text = value.RichText ? RichTextRules.Clean(r.Text.Trim(), value.Level) : RichTextRules.Plain(r.Text);
            if (RichTextRules.Plain(text).Length == 0) return Result<ComposeApplied>.Invalid(new ValidationError(nameof(r.Text), "There is no text to save."));
            var length = value.RichText ? RichTextRules.Plain(text).Length : text.Length;
            if (value.MaxLength is { } max && length > max)
                return Result<ComposeApplied>.Invalid(new ValidationError(nameof(r.Text), $"The text is longer than the {max} characters this value allows."));

            var saved = await values.SaveAsync(value, text, command.Caller, ct);
            return saved.Status switch
            {
                ComposeSaveStatus.Saved => new ComposeApplied(text, ComposeCapability.LevelName(value.Level), Cleaned: !string.Equals(text, r.Text.Trim(), StringComparison.Ordinal)),
                ComposeSaveStatus.Conflict => Result<ComposeApplied>.Conflict(saved.Message ?? "The text changed in Content meanwhile: ask again on the new version."),
                ComposeSaveStatus.Forbidden => Result<ComposeApplied>.Forbidden(saved.Message ?? "Content does not let you change this value."),
                _ => Result<ComposeApplied>.Invalid(new ValidationError(nameof(r.Text), saved.Message ?? "Content refused the text."))
            };
        }
        catch (ModuleUnavailableException e)
        {
            return Result<ComposeApplied>.Unavailable(e.Message);
        }
    }
}
