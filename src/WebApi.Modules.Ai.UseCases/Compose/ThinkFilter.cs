using System.Text;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Compose;

/// <summary>
/// Removes a reasoning model's <c>&lt;think&gt;…&lt;/think&gt;</c> from a stream of text pieces, so the editor only sees (and
/// the job only streams) the answer. A tag cut across two pieces is held back until it can be told. Compose turns the model's
/// thinking off where the provider can; this is for the models that think aloud anyway.
/// </summary>
public sealed class ThinkFilter
{
    private const string Open = "<think>";
    private const string Close = "</think>";
    private readonly StringBuilder _held = new();
    private bool _inside;

    /// <summary>The visible part of the next piece (possibly empty).</summary>
    public string Push(string piece)
    {
        _held.Append(piece);
        var shown = new StringBuilder();
        while (true)
        {
            var text = _held.ToString();
            var tag = _inside ? Close : Open;
            var at = text.IndexOf(tag, StringComparison.Ordinal);
            if (at >= 0)
            {
                if (!_inside) shown.Append(text, 0, at);
                _held.Clear().Append(text, at + tag.Length, text.Length - at - tag.Length);
                _inside = !_inside;
                continue;
            }

            // No whole tag: keep a tail that could start one, and pass on the rest.
            var keep = PartialTail(text, tag);
            if (!_inside) shown.Append(text, 0, text.Length - keep);
            _held.Clear().Append(text, text.Length - keep, keep);
            return shown.ToString();
        }
    }

    /// <summary>What is still held at the end of the stream (a tail that never became a tag); nothing while inside a think block.</summary>
    public string Flush()
    {
        var rest = _inside ? "" : _held.ToString();
        _held.Clear();
        return rest;
    }

    private static int PartialTail(string text, string tag)
    {
        for (var length = Math.Min(tag.Length - 1, text.Length); length > 0; length--)
            if (text.AsSpan(text.Length - length).SequenceEqual(tag.AsSpan(0, length))) return length;
        return 0;
    }
}
