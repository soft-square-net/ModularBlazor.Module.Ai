using System.Text.RegularExpressions;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Safety;

/// <summary>
/// Removes what should never reach an external provider from the text of a request: e-mail addresses, phone numbers, card and
/// account numbers, long digit runs (identity and phone numbers, Arabic-Indic digits too), API keys and bearer tokens, and
/// the secret parts of URLs (user info, <c>token=</c>, <c>key=</c>...). Each is replaced by a short label (<c>[email]</c>),
/// so the model still sees that something stood there. Pattern based: it lowers the risk, it is not a guarantee, which is why
/// an external call also needs the tenant's policy, the lock being off, and the user's permission.
/// </summary>
public static partial class Redaction
{
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var result = UrlUserInfo().Replace(text, "${scheme}[secret]@"); // before e-mail: user:pw@host looks like an address
        result = UrlSecret().Replace(result, m => m.Groups["head"].Value + "[secret]");
        result = Email().Replace(result, "[email]");
        result = Secret().Replace(result, "[secret]");
        result = Iban().Replace(result, "[account]");
        result = Digits().Replace(result, m => CountDigits(m.Value) >= 7 ? "[number]" : m.Value);
        return result;
    }

    private static int CountDigits(string value) => value.Count(char.IsDigit);

    [GeneratedRegex(@"[\p{L}\p{N}._%+\-]+@[\p{L}\p{N}.\-]+\.[\p{L}]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex(@"(?<head>[?&](?:token|key|apikey|api_key|access_token|secret|password|pwd|sig|signature)=)[^&\s""'<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlSecret();

    [GeneratedRegex(@"(?<scheme>https?://)[^\s/@""'<>]+@", RegexOptions.IgnoreCase)]
    private static partial Regex UrlUserInfo();

    [GeneratedRegex(@"\b(?:sk|pk|rk|ghp|xox[abp])[-_][A-Za-z0-9_\-]{12,}\b|\bBearer\s+[A-Za-z0-9._\-]{16,}|\beyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{5,}")]
    private static partial Regex Secret();

    [GeneratedRegex(@"\b[A-Z]{2}\d{2}(?:[ ]?[A-Z0-9]{4}){3,7}(?:[ ]?[A-Z0-9]{1,4})?\b")]
    private static partial Regex Iban();

    // A run of digits that may be split by single spaces, dashes, dots or brackets, and may start with +: seven or more digits.
    [GeneratedRegex(@"\+?\p{Nd}(?:[ \-.() ]?\p{Nd}){6,}")]
    private static partial Regex Digits();
}
