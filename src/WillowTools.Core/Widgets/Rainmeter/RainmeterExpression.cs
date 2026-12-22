using System.Globalization;
using System.Text;

namespace WillowTools.Core.Widgets.Rainmeter;

/// <summary>
/// Tiny arithmetic evaluator used for Rainmeter option formulas such as
/// <c>(150*#Scale#)</c> and Calc measure formulas like
/// <c>Trunc((MeasureDuration - MeasurePosition)/60)</c>.
/// </summary>
internal static class RainmeterExpression
{
    public static bool TryEvaluate(string? expression, Func<string, double?>? resolveIdentifier, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(expression))
        {
            return true;
        }

        try
        {
            var parser = new Parser(expression, resolveIdentifier);
            var result = parser.ParseExpression();
            parser.SkipWhitespace();
            if (!parser.IsAtEnd || double.IsNaN(result) || double.IsInfinity(result))
            {
                return false;
            }

            value = result;
            return true;
        }
        catch
        {
            value = 0;
            return false;
        }
    }

    private sealed class Parser
    {
        private readonly string _text;
        private readonly Func<string, double?>? _resolveIdentifier;
        private int _pos;

        public Parser(string text, Func<string, double?>? resolveIdentifier)
        {
            _text = text;
            _resolveIdentifier = resolveIdentifier;
        }

        public bool IsAtEnd => _pos >= _text.Length;

        public void SkipWhitespace()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
            {
                _pos++;
            }
        }

        public double ParseExpression()
        {
            var value = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                if (Match('+'))
                {
                    value += ParseTerm();
                }
                else if (Match('-'))
                {
                    value -= ParseTerm();
                }
                else
                {
                    return value;
                }
            }
        }

        private double ParseTerm()
        {
            var value = ParseUnary();
            while (true)
            {
                SkipWhitespace();
                if (Match('*'))
                {
                    value *= ParseUnary();
                }
                else if (Match('/'))
                {
                    value /= ParseUnary();
                }
                else if (Match('%'))
                {
                    value %= ParseUnary();
                }
                else
                {
                    return value;
                }
            }
        }

        private double ParseUnary()
        {
            if (Match('+'))
            {
                return ParseUnary();
            }

            if (Match('-'))
            {
                return -ParseUnary();
            }

            return ParsePrimary();
        }

        private double ParsePrimary()
        {
            SkipWhitespace();
            if (Match('('))
            {
                var inner = ParseExpression();
                SkipWhitespace();
                if (!Match(')'))
                {
                    throw new FormatException("Missing closing parenthesis.");
                }

                return inner;
            }

            if (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.'))
            {
                return ParseNumber();
            }

            if (_pos < _text.Length && (char.IsLetter(_text[_pos]) || _text[_pos] == '_'))
            {
                var start = _pos;
                while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_'))
                {
                    _pos++;
                }

                var name = _text[start.._pos];
                SkipWhitespace();
                if (_pos < _text.Length && _text[_pos] == '(')
                {
                    _pos++;
                    var args = new List<double>();
                    SkipWhitespace();
                    if (!Match(')'))
                    {
                        do
                        {
                            args.Add(ParseExpression());
                            SkipWhitespace();
                        }
                        while (Match(','));
                        if (!Match(')'))
                        {
                            throw new FormatException("Missing closing parenthesis.");
                        }
                    }

                    return ApplyFunction(name, args);
                }

                if (name.Equals("PI", StringComparison.OrdinalIgnoreCase))
                {
                    return Math.PI;
                }

                var resolved = _resolveIdentifier?.Invoke(name);
                if (resolved.HasValue)
                {
                    return resolved.Value;
                }

                throw new FormatException($"Unknown identifier '{name}'.");
            }

            throw new FormatException("Unexpected token.");
        }

        private double ParseNumber()
        {
            var start = _pos;
            var seenDot = false;
            while (_pos < _text.Length)
            {
                var c = _text[_pos];
                if (char.IsDigit(c))
                {
                    _pos++;
                }
                else if (c == '.' && !seenDot)
                {
                    seenDot = true;
                    _pos++;
                }
                else
                {
                    break;
                }
            }

            if (_pos < _text.Length && (_text[_pos] == 'e' || _text[_pos] == 'E'))
            {
                var save = _pos;
                _pos++;
                if (_pos < _text.Length && (_text[_pos] == '+' || _text[_pos] == '-'))
                {
                    _pos++;
                }

                var exponentStart = _pos;
                while (_pos < _text.Length && char.IsDigit(_text[_pos]))
                {
                    _pos++;
                }

                if (_pos == exponentStart)
                {
                    _pos = save;
                }
            }

            var token = _text[start.._pos];
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                throw new FormatException($"Invalid number '{token}'.");
            }

            return value;
        }

        private static double ApplyFunction(string name, List<double> args)
        {
            double Arg(int index) => index < args.Count ? args[index] : throw new FormatException($"Missing argument for {name}.");
            var lower = name.ToLowerInvariant();
            return lower switch
            {
                "abs" => Math.Abs(Arg(0)),
                "ceil" => Math.Ceiling(Arg(0)),
                "floor" => Math.Floor(Arg(0)),
                "round" => args.Count > 1 ? Math.Round(Arg(0), (int)Arg(1)) : Math.Round(Arg(0)),
                "trunc" or "truncate" => Math.Truncate(Arg(0)),
                "frac" => Arg(0) - Math.Truncate(Arg(0)),
                "sqrt" => Math.Sqrt(Arg(0)),
                "pow" => Math.Pow(Arg(0), Arg(1)),
                "min" => Math.Min(Arg(0), Arg(1)),
                "max" => Math.Max(Arg(0), Arg(1)),
                "sin" => Math.Sin(Arg(0)),
                "cos" => Math.Cos(Arg(0)),
                "tan" => Math.Tan(Arg(0)),
                "ln" => Math.Log(Arg(0)),
                "log" => Math.Log10(Arg(0)),
                "exp" => Math.Exp(Arg(0)),
                "sign" => Math.Sign(Arg(0)),
                _ => throw new FormatException($"Unknown function '{name}'.")
            };
        }

        private bool Match(char expected)
        {
            SkipWhitespace();
            if (_pos < _text.Length && _text[_pos] == expected)
            {
                _pos++;
                return true;
            }

            return false;
        }
    }
}

/// <summary>
/// Reads Rainmeter skin files. Rainmeter accepts UTF-8 and legacy ANSI files,
/// and many older skins (including Mond's Weather.ini) are not valid UTF-8.
/// </summary>
internal static class RainmeterTextFile
{
    public static string ReadAllText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Latin-1 maps the 0xA0-0xFF range identically to Windows-1252 and
            // keeps the common degree/currency glyphs intact without extra packages.
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
