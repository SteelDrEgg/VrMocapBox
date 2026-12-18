namespace VrMocapBox.Integrations
{
    using System;
    using System.Collections.Generic;

    internal static class InputMapping
    {
        public static bool Signed(string key) =>
            key == "EyeLeftX" || key == "EyeRightX" || key == "EyeLeftY" || key == "EyeRightY" ||
            key == "PupilLeft" || key == "PupilRight";

        public static readonly HashSet<string> Parameters = new HashSet<string>(TrackingInputs.FaceKeys)
        {
            "EyeLeftX", "EyeRightX", "EyeLeftY", "EyeRightY", "PupilLeft", "PupilRight",
            "EyeClosedLeft", "EyeClosedRight", "EyeWideLeft", "EyeWideRight", "EyeSquintLeft", "EyeSquintRight"
        };

        // Read only the original sample. Missing keys must not activate a tracking module.
        public static bool Apply(IReadOnlyDictionary<string, float> raw, Dictionary<string, float> output,
            string key, float min, float center, float max, float low, float middle, float high)
        {
            bool signed = Signed(key);
            if (!Parameters.Contains(key) || !(min < max) || !Finite(min) || !Finite(max) ||
                !Finite(low) || !Finite(high) || (signed && (!(min < center && center < max) || !Finite(middle))))
                return false;
            if (raw.TryGetValue(key, out float x))
                output[key] = !signed ? Map(x, min, max, low, high)
                    : x < center ? Map(x, min, center, low, middle) : Map(x, center, max, middle, high);
            return true;
        }

        private static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);

        private static float Map(double x, double a, double b, float low, float high)
        {
            if (x <= a) return low;
            if (x >= b) return high;
            return (float)(low + ((double)high - low) * ((x - a) / (b - a)));
        }
    }
}
