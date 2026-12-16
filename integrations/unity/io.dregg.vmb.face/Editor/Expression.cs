using System;
using System.Collections.Generic;
using System.Globalization;

namespace VrMocapBox.Integrations
{
    // Compile Descriptor arithmetic once in the editor. Never execute avatar text in Warudo.
    internal sealed class Expression
    {
        private readonly string text;
        private int pos;
        private Expression(string text) => this.text = text;

        internal static FaceTerm Input(string name, float weight = 1, bool invert = false)
        {
            var term = new FaceTerm { key = name, weight = weight, invert = invert };
            foreach (string side in new[] { "Left", "Right" })
            {
                if (!name.EndsWith(side, StringComparison.Ordinal)) continue;
                switch (name.Substring(0, name.Length - side.Length))
                {
                    case "EyeLookIn": term.key = "Eye" + side + "X"; term.direction = side == "Left" ? 1 : -1; break;
                    case "EyeLookOut": term.key = "Eye" + side + "X"; term.direction = side == "Left" ? -1 : 1; break;
                    case "EyeLookUp": term.key = "Eye" + side + "Y"; term.direction = 1; break;
                    case "EyeLookDown": term.key = "Eye" + side + "Y"; term.direction = -1; break;
                    case "EyeConstrict": term.key = "Pupil" + side; term.direction = -1; break;
                    case "EyeDilation": term.key = "Pupil" + side; term.direction = 1; break;
                }
            }
            return term;
        }

        private readonly List<string> code = new List<string>();
        private readonly List<FaceTerm> inputs = new List<FaceTerm>();
        private ISet<string> keys;
        private int tokens;

        public static FaceRule Compile(string target, string formula, ISet<string> allowed)
        {
            if (string.IsNullOrWhiteSpace(formula) || formula.Length > 1024)
                throw new FormatException("Empty or oversized expression");
            var parser = new Expression(formula) { keys = allowed };
            parser.Sum(0);
            if (parser.pos != formula.Length) throw new FormatException("Unexpected token at " + parser.pos);
            var rule = new FaceRule { target = target, terms = parser.inputs.ToArray(),
                program = parser.code.ToArray(), min = -1, max = 1 };
            rule.Prepare();
            return rule;
        }

        private char Peek
        {
            get
            {
                while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
                return pos == text.Length ? '\0' : text[pos];
            }
        }

        private void Token()
        {
            if (++tokens > 256) throw new FormatException("Too many expression tokens");
        }

        private void Require(char c)
        {
            if (Peek != c) throw new FormatException($"Expected '{c}' at {pos}");
            Token();
            pos++;
        }

        private void Sum(int depth)
        {
            Product(depth);
            while (Peek == '+' || Peek == '-')
            {
                Token();
                string op = text[pos++].ToString();
                Product(depth);
                code.Add(op);
            }
        }

        private void Product(int depth)
        {
            Atom(depth);
            while (Peek == '*' || Peek == '/')
            {
                Token();
                string op = text[pos++].ToString();
                Atom(depth);
                code.Add(op);
            }
        }

        private void Atom(int depth)
        {
            if (depth > 32) throw new FormatException("Expression too deep");
            char c = Peek;
            Token();
            if (c == '-') { pos++; Atom(depth); code.Add("neg"); return; }
            if (c == '(') { pos++; Sum(depth + 1); Require(')'); return; }
            int start = pos;
            if (char.IsLetter(c))
            {
                while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] == '_')) pos++;
                string name = text.Substring(start, pos - start);
                if (Peek == '(')
                {
                    int args = name == "abs" ? 1 : name == "min" || name == "max" ? 2 : name == "clamp" ? 3 : 0;
                    if (args == 0) throw new FormatException("Unknown function: " + name);
                    Require('(');
                    for (int i = 0; i < args; i++)
                    {
                        if (i > 0) Require(',');
                        Sum(depth + 1);
                    }
                    Require(')');
                    code.Add(name);
                    return;
                }
                if (!keys.Contains(name)) throw new FormatException("Unavailable tracking input: " + name);
                inputs.Add(Input(name));
                code.Add("input");
                return;
            }
            while (pos < text.Length && (char.IsDigit(text[pos]) || text[pos] == '.')) pos++;
            string literal = text.Substring(start, pos - start);
            if (literal.Length > 20 || !float.TryParse(literal, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out float number) || number > 10000)
                throw new FormatException("Invalid operand at " + start);
            code.Add(literal);
        }
    }
}
