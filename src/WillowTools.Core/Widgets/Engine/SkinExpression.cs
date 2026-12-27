using System.Globalization;

namespace WillowTools.Core.Widgets.Engine;

/// <summary>
/// Arithmetic/formula evaluator for rainmeter style options and Calc measures.
/// Supports comparisons, logical operators, ternary expressions and the
/// standard Rainmeter math functions.
/// </summary>
internal static class SkinExpression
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
            parser.ExpectEnd();
            if (double.IsNaN(result) || double.IsInfinity(result))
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

    public static bool TryEvaluateBool(string? expression, Func<string, double?>? resolveIdentifier, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return fallback;
        }

        var text = expression.Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
        {
            text = text[1..^1];
        }

        if (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (text.Equals("false", StringComparison.OrdinalIgnoreCase) || text.Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain))
        {
            return Math.Abs(plain) > 0.000001;
        }

        return TryEvaluate(text, resolveIdentifier, out var value) && Math.Abs(value) > 0.000001;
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

        public void ExpectEnd()
        {
            SkipWhitespace();
            if (_pos < _text.Length)
            {
                throw new FormatException("Unexpected trailing input.");
            }
        }

        public double ParseExpression() => ParseTernary();

        private double ParseTernary()
        {
            var condition = ParseOr();
            SkipWhitespace();
            if (!TryConsume("?"))
            {
                return condition;
            }

            var whenTrue = ParseTernary();
            SkipWhitespace();
            if (!TryConsume(":"))
            {
                throw new FormatException("Expected ':'.");
            }

            var whenFalse = ParseTernary();
            return Math.Abs(condition) > 0.0000001 ? whenTrue : whenFalse;
        }

        private double ParseOr()
        {
            var left = ParseAnd();
            while (true)
            {
                SkipWhitespace();
                if (!TryConsume("||"))
                {
                    return left;
                }

                var right = ParseAnd();
                left = Math.Abs(left) > 0.0000001 || Math.Abs(right) > 0.0000001 ? 1 : 0;
            }
        }

        private double ParseAnd()
        {
            var left = ParseComparison();
            while (true)
            {
                SkipWhitespace();
                if (!TryConsume("&&"))
                {
                    return left;
                }

                var right = ParseComparison();
                left = Math.Abs(left) > 0.0000001 && Math.Abs(right) > 0.0000001 ? 1 : 0;
            }
        }

        private double ParseComparison()
        {
            var left = ParseAdditive();
            while (true)
            {
                SkipWhitespace();
                string? op = null;
                foreach (var candidate in new[] { "<=", ">=", "!=", "<>", "==", "=", "<", ">" })
                {
                    if (TryConsume(candidate))
                    {
                        op = candidate;
                        break;
                    }
                }

                if (op == null)
                {
                    return left;
                }

                var right = ParseAdditive();
                const double epsilon = 0.0000001;
                var result = op switch
                {
                    "<=" => left <= right + epsilon,
                    ">=" => left >= right - epsilon,
                    "!=" or "<>" => Math.Abs(left - right) > epsilon,
                    "=" or "==" => Math.Abs(left - right) <= epsilon,
                    "<" => left < right - epsilon,
                    ">" => left > right + epsilon,
                    _ => false
                };
                left = result ? 1 : 0;
            }
        }

        private double ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (true)
            {
                SkipWhitespace();
                if (TryConsume("+"))
                {
                    left += ParseMultiplicative();
                }
                else if (TryConsume("-"))
                {
                    left -= ParseMultiplicative();
                }
                else
                {
                    return left;
                }
            }
        }

        private double ParseMultiplicative()
        {
            var left = ParseUnary();
            while (true)
            {
                SkipWhitespace();
                if (TryConsume("*"))
                {
                    left *= ParseUnary();
                }
                else if (TryConsume("/"))
                {
                    left /= ParseUnary();
                }
                else if (TryConsume("%"))
                {
                    left %= ParseUnary();
                }
                else
                {
                    return left;
                }
            }
        }

        private double ParseUnary()
        {
            SkipWhitespace();
            if (TryConsume("-"))
            {
                return -ParseUnary();
            }

            if (TryConsume("+"))
            {
                return ParseUnary();
            }

            if (TryConsume("!"))
            {
                return Math.Abs(ParseUnary()) > 0.0000001 ? 0 : 1;
            }

            return ParsePower();
        }

        private double ParsePower()
        {
            var left = ParsePrimary();
            SkipWhitespace();
            if (TryConsume("^"))
            {
                var right = ParseUnary();
                return Math.Pow(left, right);
            }

            return left;
        }

        private double ParsePrimary()
        {
            SkipWhitespace();
            if (_pos >= _text.Length)
            {
                throw new FormatException("Unexpected end of expression.");
            }

            var ch = _text[_pos];
            if (ch == '(')
            {
                _pos++;
                var value = ParseExpression();
                SkipWhitespace();
                if (!TryConsume(")"))
                {
                    throw new FormatException("Missing ')'.");
                }

                return value;
            }

            if (char.IsDigit(ch) || ch == '.')
            {
                return ParseNumber();
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                var identifier = ParseIdentifier();
                SkipWhitespace();
                if (TryConsume("("))
                {
                    var args = new List<double>();
                    SkipWhitespace();
                    if (!TryConsume(")"))
                    {
                        while (true)
                        {
                            args.Add(ParseExpression());
                            SkipWhitespace();
                            if (TryConsume(")"))
                            {
                                break;
                            }

                            if (!TryConsume(","))
                            {
                                throw new FormatException("Expected ',' or ')'.");
                            }
                        }
                    }

                    return ApplyFunction(identifier, args);
                }

                if (string.Equals(identifier, "pi", StringComparison.OrdinalIgnoreCase))
                {
                    return Math.PI;
                }

                var resolved = _resolveIdentifier?.Invoke(identifier);
                if (resolved == null)
                {
                    throw new FormatException($"Unknown identifier '{identifier}'.");
                }

                return resolved.Value;
            }

            throw new FormatException($"Unexpected character '{ch}'.");
        }

        private double ParseNumber()
        {
            var start = _pos;
            var seenDot = false;
            while (_pos < _text.Length)
            {
                var ch = _text[_pos];
                if (char.IsDigit(ch))
                {
                    _pos++;
                }
                else if (ch == '.' && !seenDot)
                {
                    seenDot = true;
                    _pos++;
                }
                else
                {
                    break;
                }
            }

            var token = _text[start.._pos];
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                throw new FormatException($"Invalid number '{token}'.");
            }

            return number;
        }

        private string ParseIdentifier()
        {
            var start = _pos;
            while (_pos < _text.Length)
            {
                var ch = _text[_pos];
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '.')
                {
                    _pos++;
                }
                else
                {
                    break;
                }
            }

            return _text[start.._pos];
        }

        private static double ApplyFunction(string name, List<double> args)
        {
            if (name.Equals("Rand", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Random", StringComparison.OrdinalIgnoreCase))
            {
                return Random.Shared.NextDouble();
            }

            double A(int index) => index < args.Count ? args[index] : 0;

            return name.ToLowerInvariant() switch
            {
                "abs" => Math.Abs(A(0)),
                "atan2" => Math.Atan2(A(0), A(1)),
                "ceil" => Math.Ceiling(A(0)),
                "cos" => Math.Cos(A(0)),
                "exp" => Math.Exp(A(0)),
                "floor" => Math.Floor(A(0)),
                "ln" => Math.Log(A(0)),
                "log" => Math.Log10(A(0)),
                "log10" => Math.Log10(A(0)),
                "max" => Math.Max(A(0), A(1)),
                "min" => Math.Min(A(0), A(1)),
                "pow" => Math.Pow(A(0), A(1)),
                "rad" => A(0) * Math.PI / 180.0,
                "round" => args.Count > 1
                    ? Math.Round(A(0), Math.Clamp((int)A(1), 0, 15), MidpointRounding.AwayFromZero)
                    : Math.Round(A(0), MidpointRounding.AwayFromZero),
                "sin" => Math.Sin(A(0)),
                "sqrt" => Math.Sqrt(A(0)),
                "tan" => Math.Tan(A(0)),
                "trunc" => Math.Truncate(A(0)),
                "frac" => A(0) - Math.Truncate(A(0)),
                "clamp" => Math.Clamp(A(0), A(1), A(2)),
                _ => throw new FormatException($"Unknown function '{name}'.")
            };
        }

        private bool TryConsume(string token)
        {
            if (_pos + token.Length > _text.Length)
            {
                return false;
            }

            if (string.CompareOrdinal(_text, _pos, token, 0, token.Length) != 0)
            {
                return false;
            }

            _pos += token.Length;
            return true;
        }

        private void SkipWhitespace()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
            {
                _pos++;
            }
        }
    }
}
