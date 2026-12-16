using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace VrMocapBox.Integrations
{
    // Lower per-shape contributions into Profile v1 instructions at export time.
    internal sealed class ShapeCompiler
    {
        internal enum Kind { Value, Lower, Upper }
        internal sealed class Part
        {
            public Kind kind;
            public FaceTerm mapping;
            public FaceRule source, weight;
            public float scale = 1;
        }

        private readonly List<string> code = new List<string>();
        private readonly List<FaceTerm> terms = new List<FaceTerm>();

        private void Emit(FaceRule rule)
        {
            // Only Descriptor inputs enter here. They have zero offset.
            terms.AddRange(rule.terms);
            if (rule.program != null) code.AddRange(rule.program);
            else
            {
                for (int i = 0; i < rule.terms.Length; i++)
                {
                    code.Add("input");
                    if (i > 0) code.Add(rule.combine == "Max" ? "max" :
                        rule.combine == "Min" ? "min" : rule.combine == "Multiply" ? "*" : "+");
                }
            }
            code.Add("0"); code.Add("1"); code.Add("clamp");
        }

        private void EmitPart(Part part)
        {
            // A disabled upper bound must leave the shape free to reach 1.
            bool upper = part.kind == Kind.Upper;
            if (upper) { code.Add("1"); code.Add("1"); }
            Emit(part.source);
            if (upper) code.Add("-");
            if (part.weight != null) { Emit(part.weight); code.Add("*"); }
            if (part.scale != 1)
            {
                code.Add(part.scale.ToString("0.################", CultureInfo.InvariantCulture));
                code.Add("*");
            }
            if (upper) code.Add("-");
        }

        internal FaceRule Compile(string target, string mesh, List<Part> parts)
        {
            var result = new FaceRule { target = target, mesh = mesh };
            if (parts.All(p => p.mapping != null && p.weight == null))
            {
                // Ordinary mappings keep their full multiplier, including values above 1.
                result.terms = parts.Select(p => p.mapping).ToArray();
                result.combine = "Max";
                return result;
            }
            code.Add("0");
            foreach (Kind kind in new[] { Kind.Value, Kind.Lower, Kind.Upper })
            foreach (var part in parts.Where(p => p.kind == kind))
            {
                if (part.mapping != null)
                {
                    terms.Add(part.mapping);
                    code.Add("input");
                    if (part.weight != null) { Emit(part.weight); code.Add("*"); }
                }
                else EmitPart(part);
                code.Add(kind == Kind.Upper ? "min" : "max");
            }
            result.terms = terms.ToArray();
            result.program = code.ToArray();
            result.Prepare();
            return result;
        }
    }
}
