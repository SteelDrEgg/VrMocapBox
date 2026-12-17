namespace VrMocapBox.Integrations
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    public sealed class FaceProfile
    {
        public const int CurrentVersion = 2;
        public int version;
        public string mode;
        public FaceRule[] rules;
        public FaceParameter[] parameters;
        public EyeLimits eyeBones;
        public EyeLimits optionalEyeBones;

        // Keep computed values out of the JSON shared by the Editor and Warudo.
        internal bool IsVrcft => mode == "vrcft";
        internal int TargetCount => (IsVrcft ? parameters?.Length : rules?.Length) ?? 0;

        public void Validate()
        {
            if (version != 1 && version != CurrentVersion)
                throw new FormatException("Unsupported face profile version " + version);
            if (version == 1 ? mode != null : mode != "native" && !IsVrcft)
                throw new FormatException("Invalid face profile mode for v" + version);
            if (TargetCount == 0 || TargetCount > 2048 || (IsVrcft ? rules != null : parameters != null))
                throw new FormatException("Missing, mixed or excessive face profile targets");
            eyeBones?.Validate();
            optionalEyeBones?.Validate();
            if (IsVrcft)
            {
                ValidateParameters();
                return;
            }
            int instructions = 0;
            var targets = new HashSet<string>();
            foreach (var rule in rules)
            {
                if (rule == null || string.IsNullOrWhiteSpace(rule.target) ||
                    !targets.Add((rule.mesh ?? "") + ":" + rule.target) ||
                    !Finite(rule.offset) || rule.terms == null || (rule.program == null && rule.terms.Length == 0) ||
                    (rule.min.HasValue && !Finite(rule.min.Value)) || (rule.max.HasValue && !Finite(rule.max.Value)) ||
                    rule.min > rule.max || (rule.combine != null && rule.combine != "Max" &&
                    rule.combine != "Min" && rule.combine != "Multiply"))
                    throw new FormatException("Invalid or duplicate target");
                if (rule.program != null)
                {
                    if (rule.combine != null || (instructions += rule.program.Length) > 2048)
                        throw new FormatException("Invalid expression combine mode or instruction budget");
                }
                foreach (var term in rule.terms)
                    if (term == null || string.IsNullOrWhiteSpace(term.key) || !Finite(term.weight) ||
                        term.direction < -1 || term.direction > 1)
                        throw new FormatException("Invalid term for " + rule.target);
                rule.Prepare();
            }
        }

        private void ValidateParameters()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var groups = new Dictionary<string, FaceParameter.Bits>(StringComparer.Ordinal);
            bool expression = false;
            foreach (var p in parameters)
            {
                if (p == null || string.IsNullOrWhiteSpace(p.name) || !names.Add(p.name) ||
                    !Vrcft.TryParse(p.name, out p.Key, out p.Bit))
                    throw new FormatException("Unknown or duplicate VRCFT input: " + p?.name);
                bool active = Vrcft.IsSwitch(p.Key);
                if (p.type != "Float" && p.type != "Bool" ||
                    !active && (p.type == "Bool") != (p.Bit != 0) ||
                    !Finite(p.defaultValue) || p.type == "Bool" && p.defaultValue != 0 && p.defaultValue != 1)
                    throw new FormatException("Invalid VRCFT type or default: " + p.name);
                expression |= !active;
                p.Group = null;
                if (p.Bit == 0) continue;

                // Quantization is per fully qualified input. Different prefixes may
                // declare the same expression at different resolutions.
                string path = p.name.Substring(0, p.name.LastIndexOf('/') + 1) + p.Key;
                if (!groups.TryGetValue(path, out var bits))
                    groups.Add(path, bits = new FaceParameter.Bits());
                if (p.Bit < 0) bits.Signed = true;
                else bits.Mask |= p.Bit;
                p.Group = bits;
            }
            foreach (var pair in groups)
            {
                int mask = pair.Value.Mask;
                if (mask == 0 || (mask & (mask + 1)) != 0)
                    throw new FormatException("Incomplete VRCFT binary group: " + pair.Key);
            }
            if (!expression) throw new FormatException("No VRCFT expressions");
        }

        private static bool Finite(float value) => !float.IsInfinity(value) && !float.IsNaN(value);
    }

    public sealed class FaceParameter
    {
        public string name, type;
        public float defaultValue = float.NaN;

        internal sealed class Bits
        {
            internal int Mask;
            internal bool Signed;
        }

        internal string Key;
        internal int Bit;
        internal Bits Group;
    }

    // Optional for normalized humanoids whose FX does not rotate the eyes in Warudo.
    public sealed class EyeLimits
    {
        public float inward, outward, up, down;

        public void Validate()
        {
            foreach (float limit in new[] { inward, outward, up, down })
                if (!(limit > 0 && limit <= 90)) throw new FormatException("Invalid eye limit in degrees");
        }

        private static float Degrees(float tangent) => (float)(Math.Atan(tangent) * 180 / Math.PI);
        public float Yaw(float x, bool left) =>
            Math.Max(left ? -outward : -inward, Math.Min(left ? inward : outward, Degrees(x)));
        public float Pitch(float y) => Math.Max(-up, Math.Min(down, -Degrees(y)));
    }

    public sealed class FaceRule
    {
        public string target;
        public string mesh; // Relative renderer path. Omit for an Animator float.
        public float offset;
        public float? min, max;
        public string combine; // null = sum
        public FaceTerm[] terms;

        private float Clamp(float value) => Math.Max(min ?? float.MinValue, Math.Min(max ?? float.MaxValue, value));
        public string[] program; // Postfix operations. Each input consumes the next mapped term.
        private float[] stack, constants;
        private float rest;

        internal void Prepare()
        {
            if (program == null) return;
            if (program.Length == 0 || program.Length > 256) throw new FormatException("Invalid program length");
            int depth = 0, inputs = 0;
            constants = new float[program.Length];
            stack = new float[32];
            for (int i = 0; i < program.Length; i++)
            {
                int args = 0;
                switch (program[i])
                {
                    case "input": inputs++; break;
                    case "neg": case "abs": args = 1; break;
                    case "+": case "-": case "*": case "/": case "min": case "max": args = 2; break;
                    case "clamp": args = 3; break;
                    default:
                        if (!float.TryParse(program[i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                            out constants[i]) || !(constants[i] >= 0 && constants[i] <= 10000))
                            throw new FormatException("Invalid expression token for " + target);
                        break;
                }
                if (depth < args || (depth = depth - args + 1) > stack.Length)
                    throw new FormatException("Invalid expression stack for " + target);
            }
            if (depth != 1 || inputs != terms.Length) throw new FormatException("Invalid expression inputs for " + target);
            rest = Run(null);
        }

        public float Neutral() => program == null ? Evaluate(null) : rest;

        // Evaluated on Warudo's main thread. Reuse the bounded stack across frames.
        private float Run(IReadOnlyDictionary<string, float> frame)
        {
            int n = 0, input = 0;
            for (int i = 0; i < program.Length; i++)
            {
                string op = program[i];
                switch (op)
                {
                    case "input": stack[n++] = terms[input++].Read(frame); break;
                    case "neg": stack[n - 1] = -stack[n - 1]; break;
                    case "abs": stack[n - 1] = Math.Abs(stack[n - 1]); break;
                    case "clamp":
                        float hi = stack[--n], lo = stack[--n];
                        stack[n - 1] = Math.Max(lo, Math.Min(hi, stack[n - 1]));
                        break;
                    case "+": case "-": case "*": case "/": case "min": case "max":
                        float b = stack[--n], a = stack[n - 1];
                        stack[n - 1] = op == "+" ? a + b : op == "-" ? a - b : op == "*" ? a * b :
                            op == "/" ? (b == 0 ? 0 : a / b) : op == "min" ? Math.Min(a, b) : Math.Max(a, b);
                        break;
                    default: stack[n++] = constants[i]; break;
                }
                if (float.IsInfinity(stack[n - 1]) || float.IsNaN(stack[n - 1])) stack[n - 1] = 0;
            }
            return Clamp(stack[0] + offset);
        }

        public float Evaluate(IReadOnlyDictionary<string, float> frame)
        {
            if (program != null) return Run(frame);
            float result = 0;
            bool first = true;
            foreach (var term in terms)
            {
                float value = term.Read(frame);
                if (first) result = value;
                else if (combine == "Max") result = Math.Max(result, value);
                else if (combine == "Min") result = Math.Min(result, value);
                else if (combine == "Multiply") result *= value;
                else result += value;
                first = false;
            }
            result += offset;
            return float.IsNaN(result) || float.IsInfinity(result) ? Clamp(offset) : Clamp(result);
        }
    }

    public sealed class FaceTerm
    {
        public string key;
        public float weight = 1;
        public bool invert;

        internal float Read(IReadOnlyDictionary<string, float> frame)
        {
            float value = 0;
            if (frame != null) frame.TryGetValue(key, out value);
            if (direction != 0) value = Math.Max(0f, Math.Min(1f, value * direction));
            return (invert ? 1 - value : value) * weight;
        }

        public int direction; // 0 = signed, +1 or -1 selects one half of a merged axis.
    }
}
