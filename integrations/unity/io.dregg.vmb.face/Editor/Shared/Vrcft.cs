namespace VrMocapBox.Integrations
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    // VRCFaceTracking 4d8ca22 / 3d36379, UnifiedExpressionsParameters,
    // UnifiedSimpleExpressions and BinaryBaseParameter. Keep the allowlist and
    // the conversion in one place for both the exporter and the receiver.
    internal static class Vrcft
    {
        private static readonly Dictionary<string, Func<Sample, float>> Expressions = BuildExpressions();

        public static bool IsSwitch(string key) =>
            key == "EyeTrackingActive" || key == "ExpressionTrackingActive" || key == "LipTrackingActive";

        // Called at export and bind time only. Return the original leaf without
        // the suffix. 0 = direct, -1 = sign, positive = binary place value.
        public static bool TryParse(string name, out string key, out int bit)
        {
            key = null;
            bit = 0;
            if (string.IsNullOrEmpty(name)) return false;
            var path = name.Split('/');
            int last = path.Length - 1;
            for (int i = 0; i < last; i++)
            {
                if (path[i].Length == 0 || path[i] == "Drive" || path[i] == "Generated" || path[i] == "MSFT" ||
                    (path[i] == "OSCm" && path[i + 1] == "Proxy")) return false;
            }
            string leaf = path[last];
            bool active = IsSwitch(leaf);
            if (!active && (last == 0 || path[last - 1] != "v2")) return false;
            // VRCFT excludes a preceding version marker from the user prefix.
            int prefix = active ? last - 1 : last - 2;
            if (prefix >= 0)
            {
                string segment = path[prefix];
                int end = BeforeDigits(segment);
                if (end > 0 && end < segment.Length && segment[end - 1] == 'v') return false;
            }
            if (active) { key = leaf; return true; }

            int suffix = BeforeDigits(leaf);
            int weight = 0;
            if (suffix < leaf.Length)
            {
                if (leaf[suffix] == '0' || !int.TryParse(leaf.Substring(suffix), NumberStyles.None,
                    CultureInfo.InvariantCulture, out weight) || weight > (1 << 29) || (weight & (weight - 1)) != 0)
                    return false;
            }
            else if (leaf.EndsWith("Negative", StringComparison.Ordinal))
            {
                suffix -= "Negative".Length;
                weight = -1;
            }
            string expression = leaf.Substring(0, suffix);
            if (!Expressions.ContainsKey(expression)) return false;
            key = expression;
            bit = weight;
            return true;
        }

        private static int BeforeDigits(string text)
        {
            int i = text.Length;
            while (i > 0 && text[i - 1] >= '0' && text[i - 1] <= '9') i--;
            return i;
        }

        // VRCFT partitions [0, 1] into 2^n buckets. The avatar's decoder
        // divides by 2^n - 1. Negative values are discarded on unsigned groups.
        public static float Encode(float value, int bit, int mask, bool hasNegative)
        {
            if (bit == 0) return value;
            if (!hasNegative && value < 0f) return 0f;
            if (bit == -1) return value < 0f ? 1f : 0f;
            float magnitude = Math.Abs(value);
            int quantized = magnitude > .99999f ? mask : (int)(magnitude * (mask + 1));
            return (quantized & bit) != 0 ? 1f : 0f;
        }

        public static float Evaluate(string key, IReadOnlyDictionary<string, float> frame, PupilRange pupils = null)
            => Expressions[key](new Sample(frame, pupils));

        // One range per binding. VRCFT normalizes the binocular diameter over
        // time. Hold neutral until a range exists because the native blob
        // reports both untracked pupils and a 5 mm diameter as zero.
        internal sealed class PupilRange
        {
            private float min = float.MaxValue, max;
            public void Reset() { min = float.MaxValue; max = 0; }
            public float Normalize(float diameter)
            {
                min = Math.Min(min, diameter);
                max = Math.Max(max, diameter);
                return max == min ? .5f : (diameter - min) / (max - min);
            }
        }

        private readonly struct Sample
        {
            private readonly IReadOnlyDictionary<string, float> frame;
            private readonly PupilRange pupils;
            public Sample(IReadOnlyDictionary<string, float> frame, PupilRange pupils)
            {
                this.frame = frame;
                this.pupils = pupils;
            }

            public float this[string name] => frame != null && frame.TryGetValue(name, out float v) ? v : 0f;
            public float Mean(string a, string b) => (this[a] + this[b]) * .5f;
            public float Mean(string a, string b, string c, string d) => (this[a] + this[b] + this[c] + this[d]) * .25f;
            public float Openness(bool left) => 1f - this[left ? "EyeClosedLeft" : "EyeClosedRight"];
            public float Open => (Openness(true) + Openness(false)) * .5f;

            // VMB supplies millimeters or signed normalized values. VRCFT's
            // Diameter parameters use centimeters, Dilation uses a learned range.
            public float? Millimeters(bool left)
            {
                float mm = this[left ? "PupilDiameterLeft" : "PupilDiameterRight"];
                if (mm > 0) return mm;
                if (frame != null && frame.TryGetValue(left ? "PupilLeft" : "PupilRight", out float weight))
                    return (Math.Max(-1f, Math.Min(1f, weight)) + 1f) * 5f;
                return null;
            }

            public float Dilation()
            {
                float? left = Millimeters(true), right = Millimeters(false);
                if (!left.HasValue && !right.HasValue) return .5f;
                float mean = left.GetValueOrDefault() * .5f + right.GetValueOrDefault() * .5f;
                return pupils == null ? mean * .1f : pupils.Normalize(mean);
            }

            public float BrowDown(bool left) =>
                .75f * this[left ? "BrowLowererLeft" : "BrowLowererRight"] +
                .25f * this[left ? "BrowPinchLeft" : "BrowPinchRight"];
            public float BrowUp(bool left) =>
                .6f * this[left ? "BrowOuterUpLeft" : "BrowOuterUpRight"] +
                .4f * this[left ? "BrowInnerUpLeft" : "BrowInnerUpRight"];
            public float Raised(bool left) =>
                Math.Min(1f, left ? Mean("BrowOuterUpLeft", "BrowInnerUpLeft") :
                    Mean("BrowOuterUpRight", "BrowInnerUpRight"));
            public float BrowExpression(bool left) => Raised(left) - BrowDown(left);
            public float Smile(bool left) =>
                .8f * this[left ? "MouthCornerPullLeft" : "MouthCornerPullRight"] +
                .2f * this[left ? "MouthCornerSlantLeft" : "MouthCornerSlantRight"];
            public float Sad(bool left) => Math.Max(this[left ? "MouthFrownLeft" : "MouthFrownRight"],
                this[left ? "MouthStretchLeft" : "MouthStretchRight"]);
        }

        // Name construction and delegate creation happen once, never per frame.
        private static Dictionary<string, Func<Sample, float>> BuildExpressions()
        {
            var map = new Dictionary<string, Func<Sample, float>>(StringComparer.Ordinal);
            void Direct(string key) => map.Add(key, f => f[key]);
            void Mean(string key, string first, string second) => map.Add(key, f => f.Mean(first, second));
            void Difference(string key, string positive, string negative) => map.Add(key, f => f[positive] - f[negative]);

            foreach (string key in new[]
            {
                "JawOpen", "JawForward", "JawBackward", "JawClench", "JawMandibleRaise", "MouthClosed",
                "MouthRaiserUpper", "MouthRaiserLower", "TongueOut", "TongueUp", "TongueDown", "TongueRoll",
                "TongueBendDown", "TongueCurlUp", "TongueSquish", "TongueFlat", "SoftPalateClose", "ThroatSwallow",
                "EyeLeftX", "EyeLeftY", "EyeRightX", "EyeRightY"
            }) Direct(key);

            foreach (string side in new[] { "Left", "Right" })
            {
                foreach (string pair in new[]
                {
                    "EyeSquint", "EyeWide", "BrowPinch", "BrowLowerer", "BrowInnerUp", "BrowOuterUp",
                    "NasalDilation", "NasalConstrict", "CheekSquint", "CheekPuff", "CheekSuck", "Jaw",
                    "LipSuckUpper", "LipSuckLower", "LipSuckCorner", "LipFunnelUpper", "LipFunnelLower",
                    "LipPuckerUpper", "LipPuckerLower", "MouthUpperUp", "MouthUpperDeepen", "NoseSneer",
                    "MouthLowerDown", "MouthUpper", "MouthLower", "MouthCornerPull", "MouthCornerSlant",
                    "MouthFrown", "MouthStretch", "MouthDimple", "MouthPress", "MouthTightener",
                    "Tongue", "TongueTwist", "NeckFlex"
                }) Direct(pair + side);

                bool left = side == "Left";
                string wide = "EyeWide" + side, frown = "MouthFrown" + side;
                map.Add("PupilDiameter" + side, f => f.Millimeters(left).GetValueOrDefault() * .1f);
                map.Add("EyeOpen" + side, f => f.Openness(left));
                map.Add("EyeClosed" + side, f => 1f - f.Openness(left));
                map.Add("EyeLid" + side, f => f.Openness(left) * .75f + f[wide] * .25f);
                map.Add("BrowUp" + side, f => f.BrowUp(left));
                map.Add("BrowDown" + side, f => f.BrowDown(left));
                map.Add("BrowExpression" + side, f => f.BrowExpression(left));
                map.Add("MouthSmile" + side, f => f.Smile(left));
                map.Add("MouthSad" + side, f => f.Sad(left));
                map.Add("SmileFrown" + side, f => f.Smile(left) - f[frown]);
                map.Add("SmileSad" + side, f => f.Smile(left) - f.Sad(left));
                Difference("CheekPuffSuck" + side, "CheekPuff" + side, "CheekSuck" + side);
                Difference("MouthTightenerStretch" + side, "MouthTightener" + side, "MouthStretch" + side);
                Difference("MouthCornerY" + side, "MouthCornerSlant" + side, frown);
                Difference("LipSuckFunnelUpper" + side, "LipSuckUpper" + side, "LipFunnelUpper" + side);
                Difference("LipSuckFunnelLower" + side, "LipSuckLower" + side, "LipFunnelLower" + side);
                Mean("LipPucker" + side, "LipPuckerUpper" + side, "LipPuckerLower" + side);
            }

            Mean("EyeX", "EyeLeftX", "EyeRightX");
            Mean("EyeY", "EyeLeftY", "EyeRightY");
            map.Add("PupilDiameter", f =>
                (f.Millimeters(true).GetValueOrDefault() + f.Millimeters(false).GetValueOrDefault()) * .05f);
            map.Add("PupilDilation", f => f.Dilation());
            map.Add("EyeOpen", f => f.Open);
            map.Add("EyeClosed", f => 1f - f.Open);
            map.Add("EyeLid", f => f.Open * .75f + f.Mean("EyeWideLeft", "EyeWideRight") * .25f);
            map.Add("EyeWide", f => Math.Max(f["EyeWideLeft"], f["EyeWideRight"]));
            map.Add("EyeSquint", f => Math.Max(f["EyeSquintLeft"], f["EyeSquintRight"]));
            map.Add("EyesSquint", map["EyeSquint"]);
            map.Add("BrowUp", f => (f.BrowUp(true) + f.BrowUp(false)) * .5f);
            map.Add("BrowDown", f => (f.BrowDown(true) + f.BrowDown(false)) * .5f);
            // Keep VRCFT's arithmetic order at binary quantization boundaries.
            map.Add("BrowExpression", f => (f.BrowExpression(false) + f.Raised(true) - f.BrowDown(true)) * .5f);

            foreach (string key in new[]
            {
                "BrowInnerUp", "BrowOuterUp", "CheekSquint", "CheekSuck", "MouthUpperUp",
                "MouthLowerDown", "MouthStretch", "MouthTightener", "MouthPress", "MouthDimple", "NoseSneer"
            }) Mean(key, key + "Left", key + "Right");
            foreach (string key in new[] { "Jaw", "MouthUpper", "MouthLower", "Tongue" })
                Difference(key + "X", key + "Right", key + "Left");
            Difference("JawZ", "JawForward", "JawBackward");
            Difference("TongueY", "TongueUp", "TongueDown");
            Difference("TongueArchY", "TongueCurlUp", "TongueBendDown");
            Difference("TongueShape", "TongueFlat", "TongueSquish");
            foreach (string key in new[] { "LipSuck", "LipFunnel", "LipPucker" })
            {
                string ur = key + "UpperRight", ul = key + "UpperLeft", lr = key + "LowerRight", ll = key + "LowerLeft";
                Mean(key + "Upper", ur, ul);
                Mean(key + "Lower", lr, ll);
                map.Add(key, f => f.Mean(ur, ul, lr, ll));
            }
            map.Add("LipSuckFunnelUpper", f => f.Mean("LipSuckUpperLeft", "LipSuckUpperRight") -
                f.Mean("LipFunnelUpperLeft", "LipFunnelUpperRight"));
            map.Add("LipSuckFunnelLower", f => f.Mean("LipSuckLowerLeft", "LipSuckLowerRight") -
                f.Mean("LipFunnelLowerLeft", "LipFunnelLowerRight"));
            map.Add("CheekPuffSuck", f => f.Mean("CheekPuffLeft", "CheekPuffRight") -
                f.Mean("CheekSuckLeft", "CheekSuckRight"));
            map.Add("MouthX", f => f.Mean("MouthUpperRight", "MouthLowerRight") -
                f.Mean("MouthUpperLeft", "MouthLowerLeft"));
            map.Add("MouthOpen", f => f.Mean("MouthUpperUpRight", "MouthUpperUpLeft", "MouthLowerDownRight", "MouthLowerDownLeft"));
            map.Add("MouthTightenerStretch", f => f.Mean("MouthTightenerLeft", "MouthTightenerRight") -
                f.Mean("MouthStretchLeft", "MouthStretchRight"));
            map.Add("MouthCornerY", f => (f["MouthCornerSlantLeft"] - f["MouthFrownLeft"] +
                f["MouthCornerSlantRight"] - f["MouthFrownRight"]) * .5f);
            map.Add("SmileFrown", f => (f.Smile(false) + f.Smile(true)) * .5f -
                f["MouthFrownRight"] * .5f - f["MouthFrownLeft"] * .5f);
            map.Add("SmileSad", f => (f.Smile(true) + f.Smile(false)) * .5f - (f.Sad(true) + f.Sad(false)) * .5f);
            return map;
        }
    }
}
