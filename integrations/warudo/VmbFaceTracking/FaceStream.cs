namespace VrMocapBox.Integrations
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    // vmb-face carries sparse scalar values, not device availability flags.
    internal static class TrackingInputs
    {
        public static bool Eyes(IReadOnlyDictionary<string, float> frame) =>
            frame.ContainsKey("EyeClosedLeft") || frame.ContainsKey("EyeClosedRight") ||
            frame.ContainsKey("EyeLeftX") || frame.ContainsKey("EyeRightX") ||
            frame.ContainsKey("EyeLeftY") || frame.ContainsKey("EyeRightY") ||
            frame.ContainsKey("EyeWideLeft") || frame.ContainsKey("EyeWideRight") ||
            frame.ContainsKey("EyeSquintLeft") || frame.ContainsKey("EyeSquintRight");

        internal static readonly string[] FaceKeys =
        {
            "BrowPinchRight", "BrowPinchLeft", "BrowLowererRight", "BrowLowererLeft",
            "BrowInnerUpRight", "BrowInnerUpLeft", "BrowOuterUpRight", "BrowOuterUpLeft",
            "NasalDilationRight", "NasalDilationLeft", "NasalConstrictRight", "NasalConstrictLeft",
            "CheekSquintRight", "CheekSquintLeft", "CheekPuffRight", "CheekPuffLeft",
            "CheekSuckRight", "CheekSuckLeft", "JawOpen", "JawRight",
            "JawLeft", "JawForward", "JawBackward", "JawClench",
            "JawMandibleRaise", "MouthClosed", "LipSuckUpperRight", "LipSuckUpperLeft",
            "LipSuckLowerRight", "LipSuckLowerLeft", "LipSuckCornerRight", "LipSuckCornerLeft",
            "LipFunnelUpperRight", "LipFunnelUpperLeft", "LipFunnelLowerRight", "LipFunnelLowerLeft",
            "LipPuckerUpperRight", "LipPuckerUpperLeft", "LipPuckerLowerRight", "LipPuckerLowerLeft",
            "MouthUpperUpRight", "MouthUpperUpLeft", "MouthUpperDeepenRight", "MouthUpperDeepenLeft",
            "NoseSneerRight", "NoseSneerLeft", "MouthLowerDownRight", "MouthLowerDownLeft",
            "MouthUpperRight", "MouthUpperLeft", "MouthLowerRight", "MouthLowerLeft",
            "MouthCornerPullRight", "MouthCornerPullLeft", "MouthCornerSlantRight", "MouthCornerSlantLeft",
            "MouthFrownRight", "MouthFrownLeft", "MouthStretchRight", "MouthStretchLeft",
            "MouthDimpleRight", "MouthDimpleLeft", "MouthRaiserUpper", "MouthRaiserLower",
            "MouthPressRight", "MouthPressLeft", "MouthTightenerRight", "MouthTightenerLeft",
            "TongueOut", "TongueUp", "TongueDown", "TongueRight",
            "TongueLeft", "TongueRoll", "TongueBendDown", "TongueCurlUp",
            "TongueSquish", "TongueFlat", "TongueTwistRight", "TongueTwistLeft",
            "SoftPalateClose", "ThroatSwallow", "NeckFlexRight", "NeckFlexLeft",
        };

        public static bool Face(IReadOnlyDictionary<string, float> frame)
        {
            foreach (var key in FaceKeys)
                if (frame.ContainsKey(key)) return true;
            return false;
        }

        private static readonly Dictionary<string, string> Opposite = BuildOpposites();

        private static Dictionary<string, string> BuildOpposites()
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            void Pair(string left)
            {
                var right = left.Replace("Left", "Right");
                map.Add(left, right);
                map.Add(right, left);
            }
            foreach (var key in FaceKeys)
                if (key.EndsWith("Left", StringComparison.Ordinal)) Pair(key);
            Pair("EyeLeftX");
            Pair("EyeLeftY");
            Pair("EyeClosedLeft");
            Pair("EyeWideLeft");
            Pair("EyeSquintLeft");
            Pair("PupilLeft");
            Pair("PupilDiameterLeft");
            return map;
        }

        public static void Mirror(IReadOnlyDictionary<string, float> input, Dictionary<string, float> output)
        {
            output.Clear();
            foreach (var item in input)
            {
                var key = Opposite.TryGetValue(item.Key, out var other) ? other : item.Key;
                output[key] = key == "EyeLeftX" || key == "EyeRightX" ? -item.Value : item.Value;
            }
        }
    }

    // OSC subset emitted by VmbFaceOutput. Bound work and memory even on an untrusted UDP port.
    internal sealed class FaceStream
    {
        private Dictionary<string, float> pending = new Dictionary<string, float>();
        private Dictionary<string, float> current = new Dictionary<string, float>();
        private double started, last;
        private bool sequenced;
        public bool Incompatible { get; private set; }
        public bool Live => current.Count != 0;
        public int Sequence { get; private set; }
        public int Frames { get; private set; }
        public int Gaps { get; private set; }
        public IReadOnlyDictionary<string, float> Values => current;

        public void Tick(double now)
        {
            if (pending.Count != 0 && now - started >= 0.25) pending.Clear();
            if (now - last >= 0.5)
            {
                current.Clear();
                sequenced = false;
            }
        }

        public void Read(byte[] data, int length, double now)
        {
            Tick(now);
            if (length < 4 || length > 1400 || (length & 3) != 0) return;
            if (data[0] != '#') { Message(data, 0, length, now); return; }
            if (length < 16 || Encoding.ASCII.GetString(data, 0, 8) != "#bundle\0") return;
            int pos = 16;
            while (pos <= length - 4)
            {
                int size = Integer(data, pos);
                pos += 4;
                if (size <= 0 || size > length - pos || (size & 3) != 0) return;
                Message(data, pos, pos + size, now);
                pos += size;
            }
        }

        private static int Integer(byte[] data, int i) =>
            data[i] << 24 | data[i+1] << 16 | data[i+2] << 8 | data[i+3];

        private static string Text(byte[] data, ref int pos, int end)
        {
            int start = pos;
            while (pos < end && data[pos] != 0)
            {
                if (pos - start >= 64 || data[pos] < 32 || data[pos] > 126) return null;
                pos++;
            }
            if (pos >= end) return null;
            int n = pos - start;
            do { if (data[pos++] != 0) return null; } while ((pos & 3) != 0);
            return Encoding.ASCII.GetString(data, start, n);
        }

        private void Message(byte[] data, int pos, int end, double now)
        {
            string address = Text(data, ref pos, end);
            if (address == null) return;
            string tags = Text(data, ref pos, end);
            if (address == "/VMB/Hello" && tags == ",s")
            {
                string version = Text(data, ref pos, end);
                if (version == null || pos != end) return;
                Incompatible = version != "1";
                if (Incompatible) { current.Clear(); pending.Clear(); sequenced = false; }
                return;
            }
            if (Incompatible) return;
            if (address == "/VMB/Face/Val" && tags == ",sf")
            {
                string key = Text(data, ref pos, end);
                if (string.IsNullOrEmpty(key) || pos != end - 4) return;
                float value = BitConverter.Int32BitsToSingle(Integer(data, pos));
                if (float.IsNaN(value) || float.IsInfinity(value)) return;
                // VMB sends each key once. A repeat before End suggests a lost boundary.
                if (pending.ContainsKey(key)) pending.Clear();
                if (pending.Count == 0) started = now;
                if (pending.Count < 128) pending[key] = value;
            }
            else if (address == "/VMB/Face/End" && tags == ",i" && pos == end - 4)
            {
                int seq = Integer(data, pos);
                // A sender restart starts at zero. Otherwise reject stale or duplicate End.
                if (sequenced && (seq == Sequence || (seq != 0 && unchecked(seq - Sequence) < 0)))
                {
                    pending.Clear();
                    return;
                }
                if (sequenced && seq != unchecked(Sequence + 1)) Gaps++;
                sequenced = true;
                Sequence = seq;
                if (pending.Count == 0) return;
                var old = current;
                current = pending;
                pending = old;
                pending.Clear();
                last = now;
                Frames++;
            }
        }
    }
}
