using System.Globalization;
using System.Text;

namespace soft.square.net.WebApi.Modules.Ai.UseCases.Compose;

/// <summary>
/// Reads the value of the <c>"text"</c> property out of a streamed JSON object (<c>{"text": "…"}</c>) while it arrives, so a text
/// the model is held to write inside a JSON schema can still be shown as it is written. Compose asks for that shape because a
/// grammar-constrained answer cannot start with reasoning ("Okay, let me think…"), whatever the model or its server does with a
/// thinking switch. Escapes (<c>\n</c>, <c>\"</c>, <c>\uXXXX</c>) are decoded, also when cut across two pieces.
/// </summary>
public sealed class JsonTextStream
{
    private const string Key = "\"text\"";
    private readonly StringBuilder _head = new();
    private readonly StringBuilder _escape = new();
    private State _state = State.Seeking;
    private bool _inEscape;

    private enum State { Seeking, AfterKey, InString, Done }

    /// <summary>True once the text value has started: the model answered in the shape asked for.</summary>
    public bool Started => _state is State.InString or State.Done;

    /// <summary>True when the closing quote of the text has been read.</summary>
    public bool Complete => _state == State.Done;

    /// <summary>The decoded part of the text in this piece (possibly empty).</summary>
    public string Push(string piece)
    {
        var shown = new StringBuilder();
        foreach (var c in piece)
        {
            switch (_state)
            {
                case State.Seeking:
                    _head.Append(c);
                    if (_head.Length > 4096) _head.Remove(0, _head.Length - Key.Length);
                    if (_head.Length >= Key.Length && _head.ToString(_head.Length - Key.Length, Key.Length) == Key) _state = State.AfterKey;
                    break;
                case State.AfterKey:
                    if (c == '"') _state = State.InString;
                    else if (c is not (':' or ' ' or '\t' or '\r' or '\n')) { _state = State.Seeking; _head.Clear(); } // not the value we want
                    break;
                case State.InString:
                    if (_inEscape)
                    {
                        if (_escape.Length == 0 && c != 'u')
                        {
                            shown.Append(c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', _ => c });
                            _inEscape = false;
                        }
                        else
                        {
                            _escape.Append(c);
                            if (_escape.Length == 5) // u + 4 hex digits
                            {
                                if (int.TryParse(_escape.ToString(1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) shown.Append((char)code);
                                _escape.Clear();
                                _inEscape = false;
                            }
                        }
                    }
                    else if (c == (char)92) // a backslash
                    {
                        _inEscape = true;
                    }
                    else if (c == '"')
                    {
                        _state = State.Done;
                    }
                    else
                    {
                        shown.Append(c);
                    }
                    break;
            }
        }
        return shown.ToString();
    }
}
