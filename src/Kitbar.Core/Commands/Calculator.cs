// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;

namespace Kitbar.Core.Commands;

/// <summary>Small recursive-descent calculator for the command bar. Never throws.</summary>
public static partial class Calculator
{
    [GeneratedRegex(@"^(?<a>.+?)\s*%\s*of\s+(?<b>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PercentOf();

    private static readonly Dictionary<string, Func<double, double>> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sqrt"] = Math.Sqrt, ["sin"] = Math.Sin, ["cos"] = Math.Cos, ["tan"] = Math.Tan,
        ["log"] = Math.Log10, ["ln"] = Math.Log, ["abs"] = Math.Abs,
        ["round"] = v => Math.Round(v, MidpointRounding.AwayFromZero), ["floor"] = Math.Floor, ["ceil"] = Math.Ceiling,
    };

    private static readonly Dictionary<string, double> Constants = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pi"] = Math.PI, ["π"] = Math.PI, ["e"] = Math.E,
    };

    /// <summary>
    /// Evaluates an arithmetic expression. Returns false for anything that is not a real calculation,
    /// including a bare number or constant, so the bar does not show a result for plain input.
    /// </summary>
    public static bool TryEvaluate(string input, out double result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(input)) return false;
        var text = input.Trim();
        if (text.StartsWith('=')) text = text[1..].Trim();
        if (text.Length == 0) return false;

        var m = PercentOf().Match(text);
        if (m.Success)
        {
            if (!TryEval(m.Groups["a"].Value, false, out var pct) || !TryEval(m.Groups["b"].Value, false, out var of))
                return false;
            return Finite(pct / 100.0 * of, out result);
        }

        return TryEval(text, true, out result);
    }

    /// <summary>Formats with up to 10 decimals, no trailing zeros, no grouping, invariant culture.</summary>
    public static string Format(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return value.ToString(CultureInfo.InvariantCulture);
        var rounded = Math.Round(value, 10);
        if (rounded == 0)
            return value == 0 ? "0" : value.ToString("G10", CultureInfo.InvariantCulture);
        return rounded.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    private static bool Finite(double v, out double result)
    {
        result = v;
        return !double.IsNaN(v) && !double.IsInfinity(v);
    }

    private static bool TryEval(string text, bool requireOperation, out double result)
    {
        result = 0;
        try
        {
            var tokens = Tokenize(text);
            if (tokens is null || tokens.Count == 0) return false;
            var parser = new Parser(tokens);
            var value = parser.ParseExpression();
            if (!parser.AtEnd) return false;
            if (requireOperation && !parser.SawOperation) return false;
            return Finite(value, out result);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private enum Kind { Number, Ident, Op, LParen, RParen }

    private readonly record struct Token(Kind Kind, string Text, double Value = 0);

    private static List<Token>? Tokenize(string s)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (char.IsAsciiDigit(c) || c == '.')
            {
                int start = i;
                while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == '.')) i++;
                if (!double.TryParse(s.AsSpan(start, i - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var num))
                    return null;
                tokens.Add(new Token(Kind.Number, s[start..i], num));
                continue;
            }
            if (char.IsLetter(c))
            {
                int start = i;
                while (i < s.Length && char.IsLetter(s[i])) i++;
                var word = s[start..i];
                if (word.Equals("x", StringComparison.OrdinalIgnoreCase)) tokens.Add(new Token(Kind.Op, "*"));
                else tokens.Add(new Token(Kind.Ident, word));
                continue;
            }
            switch (c)
            {
                case '+' or '-' or '*' or '/' or '%' or '^': tokens.Add(new Token(Kind.Op, c.ToString())); break;
                case '×': tokens.Add(new Token(Kind.Op, "*")); break;
                case '÷': tokens.Add(new Token(Kind.Op, "/")); break;
                case '−': tokens.Add(new Token(Kind.Op, "-")); break;
                case '(': tokens.Add(new Token(Kind.LParen, "(")); break;
                case ')': tokens.Add(new Token(Kind.RParen, ")")); break;
                default: return null;
            }
            i++;
        }
        return tokens;
    }

    private sealed class Parser(List<Token> tokens)
    {
        private const int MaxDepth = 256;
        private int _pos;
        private int _depth;

        public bool SawOperation { get; private set; }
        public bool AtEnd => _pos >= tokens.Count;

        private Token? Peek => _pos < tokens.Count ? tokens[_pos] : null;

        private bool AcceptOp(string op)
        {
            if (Peek is { Kind: Kind.Op } t && t.Text == op) { _pos++; return true; }
            return false;
        }

        // expression := term (('+' | '-') term)*
        public double ParseExpression()
        {
            var value = ParseTerm();
            while (true)
            {
                if (AcceptOp("+")) { SawOperation = true; value += ParseTerm(); }
                else if (AcceptOp("-")) { SawOperation = true; value -= ParseTerm(); }
                else return value;
            }
        }

        // term := unary (('*' | '/' | '%') unary)*
        private double ParseTerm()
        {
            var value = ParseUnary();
            while (true)
            {
                if (AcceptOp("*")) { SawOperation = true; value *= ParseUnary(); }
                else if (AcceptOp("/"))
                {
                    SawOperation = true;
                    var d = ParseUnary();
                    if (d == 0) throw new FormatException("division by zero");
                    value /= d;
                }
                else if (AcceptOp("%"))
                {
                    SawOperation = true;
                    var d = ParseUnary();
                    if (d == 0) throw new FormatException("modulo by zero");
                    value %= d;
                }
                else return value;
            }
        }

        // unary := ('-' | '+') unary | power   (so -3^2 == -(3^2))
        private double ParseUnary()
        {
            if (++_depth > MaxDepth) throw new FormatException("too deeply nested");
            try
            {
                if (AcceptOp("-")) return -ParseUnary();
                if (AcceptOp("+")) return ParseUnary();
                return ParsePower();
            }
            finally
            {
                _depth--;
            }
        }

        // power := primary ('^' unary)?   (right associative)
        private double ParsePower()
        {
            var b = ParsePrimary();
            if (AcceptOp("^")) { SawOperation = true; return Math.Pow(b, ParseUnary()); }
            return b;
        }

        private double ParsePrimary()
        {
            var t = Peek ?? throw new FormatException("unexpected end");
            _pos++;
            switch (t.Kind)
            {
                case Kind.Number:
                    return t.Value;
                case Kind.LParen:
                {
                    var v = ParseExpression();
                    Expect(Kind.RParen);
                    return v;
                }
                case Kind.Ident when Functions.TryGetValue(t.Text, out var fn):
                {
                    Expect(Kind.LParen);
                    var arg = ParseExpression();
                    Expect(Kind.RParen);
                    SawOperation = true;
                    return fn(arg);
                }
                case Kind.Ident when Constants.TryGetValue(t.Text, out var c):
                    return c;
                default:
                    throw new FormatException($"unexpected '{t.Text}'");
            }
        }

        private void Expect(Kind kind)
        {
            if (Peek is { } t && t.Kind == kind) { _pos++; return; }
            throw new FormatException($"expected {kind}");
        }
    }
}
