using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.Localization;
using soft.square.net.ModularBlazor.Abstractions;
using soft.square.net.ModularBlazor.Abstractions.MudTail;
using soft.square.net.WebApi.Modules.Ai.Client;

namespace soft.square.net.Module.Ai;

/// <summary>
/// What every page and panel of this module shares: the API client on the host's "WebApi" HttpClient (the gateway,
/// with the access token), the module's texts, one-call-at-a-time state and readable error messages.
/// </summary>
public abstract class AiPageBase : ComponentBase
{
    [Inject] protected IHttpClientFactory HttpClients { get; set; } = default!;
    [Inject] protected MudTailRuntime MudTail { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;
    [Inject] protected IStringLocalizerFactory Texts { get; set; } = default!;

    /// <summary>The module's texts: <c>L["English text"]</c> (i18n/{culture}.json).</summary>
    protected IStringLocalizer L => Texts.Create(typeof(AiPageBase));

    /// <summary>The module's routes (/api/ai/...) reach the pool that runs the module through the gateway.</summary>
    protected AiClient Api => new(HttpClients.CreateClient(HttpClientNames.WebApi));

    protected bool Busy { get; private set; }
    protected string? Error { get; set; }

    /// <summary>Runs one API call: busy flag, error message and toast, and <paramref name="then"/> when it succeeded.</summary>
    protected async Task<bool> RunAsync(Func<Task> call, Func<Task>? then = null, bool toast = true)
    {
        Busy = true;
        Error = null;
        StateHasChanged();
        try
        {
            await call();
        }
        catch (AccessTokenNotAvailableException ex)
        {
            ex.Redirect(); // the session ended: sign in again and come back
            return false;
        }
        catch (Exception ex)
        {
            Error = Describe(ex);
            if (toast) await MudTail.ToastAsync(Error, "error");
            return false;
        }
        finally
        {
            Busy = false;
            StateHasChanged();
        }

        if (then is not null) await then();
        StateHasChanged();
        return true;
    }

    protected string Describe(Exception ex) => ex switch
    {
        AiApiException { StatusCode: 400 } api when Mentions(api, "tenant") =>
            L["Sign in to an organisation: the assistant's settings belong to one."],
        AiApiException { StatusCode: 401 } => L["Sign in again: the access token was not accepted."],
        AiApiException { StatusCode: 403 } api =>
            ProblemDetail(api) ?? L["Your account lacks the permission for this in this organisation."],
        AiApiException { StatusCode: 409 } api => ProblemDetail(api) ?? L["Someone changed it meanwhile. Reload and try again."],
        AiApiException { StatusCode: 429 } => L["The assistant is busy. Try again in a moment."],
        AiApiException { StatusCode: 503 } api => ProblemDetail(api) ?? L["No model is available right now."],
        AiApiException api => ProblemDetail(api) ?? L["The request failed ({0}).", api.StatusCode],
        HttpRequestException => L["The server cannot be reached."],
        _ => ex.Message,
    };

    /// <summary>The "detail" (else "title") of a problem-details response body, if it is one.</summary>
    private static string? ProblemDetail(AiApiException api)
    {
        if (string.IsNullOrWhiteSpace(api.Response) || !api.Response.TrimStart().StartsWith('{')) return null;
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(api.Response);
            foreach (var name in new[] { "detail", "title" })
                if (json.RootElement.TryGetProperty(name, out var value) && value.GetString() is { Length: > 0 } text)
                    return text;
        }
        catch (System.Text.Json.JsonException) { }
        return null;
    }

    private static bool Mentions(AiApiException api, string word) =>
        (api.Response ?? "").Contains(word, StringComparison.OrdinalIgnoreCase);

    protected static string When(DateTimeOffset? at) => at?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "";
}
