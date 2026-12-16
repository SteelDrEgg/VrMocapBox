
namespace VrMocapBox.Integrations
{
    using System;
    using System.Linq;
    using System.Reflection;
    using System.Text;
    using UnityEngine;
    using UnityEngine.Animations;
    using UnityEngine.Playables;
    using Warudo.Core.Scenes;
    using Warudo.Plugins.Core.Assets.Character;

    // Isolated diagnostic: where do controller-driven eye muscle curves get lost?
    // Ticks a private scene by hand and samples the left eye at each update stage.
    public partial class VmbFaceTrackingPlugin
    {
        private const string EyeSource = "character://data/Characters/SaltBakeTestP28.warudo";
        private static readonly string[] Stages = { "postUpdate", "afterAnimator", "afterLate", "afterPostLate" };
        private Scene eyeScene;
        private CharacterAsset eyeChar;
        private int eyeStep;
        private float eyeDeadline, eyeStable, eyePhaseEnd;
        private readonly Quaternion[] eyeMain = new Quaternion[4], eyeClone = new Quaternion[4];
        private readonly Quaternion[][] eyeNeutral = { new Quaternion[4], new Quaternion[4] };
        private bool eyeGaze;

        public override void OnPreUpdate() { base.OnPreUpdate(); Tick(s => s.PreUpdate()); }

        public override void OnUpdate()
        {
            base.OnUpdate();
            Tick(s => s.Update());
            if (eyeStep < 0) return;
            try { EyeStep(); }
            catch (Exception e) { Debug.LogError("[VMB] Eye probe failed: " + e); EyeFinish(); }
        }

        public override void OnPostUpdate()
        {
            base.OnPostUpdate();
            Tick(s => s.PostUpdate());
            if (!EyeReady) return;
            SetGaze(eyeChar.Animator);
            SetGaze(Field<Animator>(eyeChar, "CloneAnimator"));
            Sample(0);
        }

        public override void OnLateUpdate()
        {
            base.OnLateUpdate();
            if (EyeReady) Sample(1);
            Tick(s => s.LateUpdate());
            if (EyeReady) Sample(2);
        }

        public override void OnPostLateUpdate()
        {
            base.OnPostLateUpdate();
            Tick(s => s.PostLateUpdate());
            if (EyeReady) Sample(3);
        }

        private bool EyeReady => eyeStep >= 3 && eyeChar?.Animator;

        private void Tick(Action<Scene> step)
        {
            if (eyeScene == null) return;
            try { step(eyeScene); }
            catch (Exception e) { Debug.LogError("[VMB] Eye probe tick failed: " + e); EyeFinish(); }
        }

        private void EyeStep()
        {
            float now = Time.realtimeSinceStartup;
            if (eyeStep == 0)
            {
                Debug.Log("[VMB] Eye probe started: " + EyeSource);
                eyeScene = new Scene { Name = "VMB eye probe" };
                eyeChar = eyeScene.AddAsset<CharacterAsset>();
                eyeChar.SetDataInput(nameof(eyeChar.Source), EyeSource, true);
                eyeDeadline = now + 40;
                eyeStep = 1;
                return;
            }
            if (eyeStep == 1)
            {
                if (now > eyeDeadline) throw new Exception("Character did not load");
                if (!eyeChar.Animator) { eyeStable = 0; return; }
                if (eyeStable == 0) eyeStable = now;
                if (now - eyeStable < 3) return;
                Debug.Log("[VMB] Eye probe dump\n" + Dump());
                eyeGaze = false;
                eyePhaseEnd = now + 3;
                eyeStep = 3;
                return;
            }
            if (now < eyePhaseEnd) return;
            if (eyeStep == 3)
            {
                Array.Copy(eyeMain, eyeNeutral[0], 4);
                Array.Copy(eyeClone, eyeNeutral[1], 4);
                Debug.Log("[VMB] Eye probe neutral " + Report(false));
                eyeGaze = true;
                eyePhaseEnd = now + 3;
                eyeStep = 4;
            }
            else if (eyeStep == 4)
            {
                Debug.Log("[VMB] Eye probe gaze " + Report(true));
                eyeGaze = false;
                eyePhaseEnd = now + 3;
                eyeStep = 5;
            }
            else
            {
                Debug.Log("[VMB] Eye probe released " + Report(true));
                EyeFinish();
            }
        }

        private void SetGaze(Animator a)
        {
            if (!a || !a.isActiveAndEnabled || !a.runtimeAnimatorController) return;
            foreach (var p in a.parameters)
            {
                if (p.type == AnimatorControllerParameterType.Float)
                {
                    if (p.name == "FT/v2/EyeLeftX" || p.name == "FT/v2/EyeRightX") a.SetFloat(p.nameHash, eyeGaze ? 0.6f : 0);
                    else if (p.name == "FT/v2/EyeY") a.SetFloat(p.nameHash, eyeGaze ? 0.4f : 0);
                    else if (p.name == "EyeTrackingActive") a.SetFloat(p.nameHash, 1);
                }
                else if (p.type == AnimatorControllerParameterType.Bool && p.name == "UserEyeTracking")
                    a.SetBool(p.nameHash, true);
            }
        }

        private void Sample(int stage)
        {
            eyeMain[stage] = Eye(eyeChar.Animator);
            eyeClone[stage] = Eye(Field<Animator>(eyeChar, "CloneAnimator"));
        }

        private static Quaternion Eye(Animator a)
        {
            var t = a && a.isHuman ? a.GetBoneTransform(HumanBodyBones.LeftEye) : null;
            return t ? t.localRotation : new Quaternion(0, 0, 0, 0);
        }

        private string Report(bool compare)
        {
            var sb = new StringBuilder();
            var a = eyeChar.Animator;
            sb.Append($"main.G/EyeLeftX={Param(a, "MSFT/G/EyeLeftX")} main.FT/EyeLeftX={Param(a, "FT/v2/EyeLeftX")}");
            var c = Field<Animator>(eyeChar, "CloneAnimator");
            sb.Append($" clone.G/EyeLeftX={Param(c, "MSFT/G/EyeLeftX")}");
            for (int i = 0; i < 4; i++)
            {
                sb.Append($"\n  {Stages[i]}: main={Euler(eyeMain[i])} clone={Euler(eyeClone[i])}");
                if (compare)
                    sb.Append($" | delta main={Angle(eyeNeutral[0][i], eyeMain[i]):F2} clone={Angle(eyeNeutral[1][i], eyeClone[i]):F2}");
            }
            return sb.ToString();
        }

        private static string Param(Animator a, string name)
        {
            if (!a || !a.runtimeAnimatorController || !a.isActiveAndEnabled) return "n/a";
            return a.parameters.Any(p => p.name == name) ? a.GetFloat(name).ToString("F3") : "missing";
        }

        private static float Angle(Quaternion x, Quaternion y) =>
            x.w == 0 && x.x == 0 || y.w == 0 && y.x == 0 ? float.NaN : Quaternion.Angle(x, y);

        private static string Euler(Quaternion q)
        {
            if (q.w == 0 && q.x == 0 && q.y == 0 && q.z == 0) return "none";
            var e = q.eulerAngles;
            float N(float v) => v > 180 ? v - 360 : v;
            return $"({N(e.x):F2},{N(e.y):F2},{N(e.z):F2})";
        }

        private string Dump()
        {
            var sb = new StringBuilder();
            DumpAnimator(sb, "main", eyeChar.Animator);
            DumpAnimator(sb, "clone", Field<Animator>(eyeChar, "CloneAnimator"));
            foreach (var name in new[] { "disableAnimator", "BypassIK", "LookAtEnabled", "LookAtWeight", "LookAtEyesWeight", "LookAtClampEyesWeight", "cloneAnimationSmoothTime" })
                sb.AppendLine($"character.{name}={Field<object>(eyeChar, name)}");
            var ik = Field<Component>(eyeChar, "LookAtIK");
            var solver = Field<object>(ik, "solver");
            var eyes = Field<Array>(solver, "eyes");
            sb.AppendLine($"lookAtIK={(ik ? ik.gameObject.name : "null")} enabled={(ik is Behaviour b ? b.enabled.ToString() : "?")} " +
                $"weight={Field<object>(solver, "IKPositionWeight")} eyesWeight={Field<object>(solver, "eyesWeight")} eyes={eyes?.Length}");
            return sb.ToString();
        }

        private static void DumpAnimator(StringBuilder sb, string label, Animator a)
        {
            if (!a) { sb.AppendLine($"{label}: none"); return; }
            var eye = a.isHuman ? a.GetBoneTransform(HumanBodyBones.LeftEye) : null;
            sb.AppendLine($"{label}: go={a.gameObject.name} active={a.isActiveAndEnabled} human={a.isHuman} avatar={(a.avatar ? a.avatar.name : "null")} " +
                $"controller={(a.runtimeAnimatorController ? a.runtimeAnimatorController.name : "null")} update={a.updateMode} cull={a.cullingMode} " +
                $"leftEye={(eye ? eye.name : "null")} rightEye={(a.isHuman && a.GetBoneTransform(HumanBodyBones.RightEye) ? "ok" : "null")}");
            if (a.runtimeAnimatorController && a.isActiveAndEnabled)
                sb.AppendLine($"  params gaze={string.Join(",", a.parameters.Select(p => p.name).Where(n => n.Contains("Eye") && (n.Contains("X") || n.Contains("Y"))))}");
            var graph = a.playableGraph;
            if (!graph.IsValid()) { sb.AppendLine("  graph invalid"); return; }
            sb.AppendLine($"  graph playing={graph.IsPlaying()} outputs={graph.GetOutputCount()}");
            for (int i = 0; i < graph.GetOutputCount(); i++)
            {
                var o = graph.GetOutput(i);
                sb.AppendLine($"  output {i} {o.GetPlayableOutputType()?.Name} weight={o.GetWeight()}");
                DumpPlayable(sb, o.GetSourcePlayable(), 2);
            }
        }

        private static void DumpPlayable(StringBuilder sb, Playable p, int depth)
        {
            if (!p.IsValid() || depth > 8) return;
            sb.Append(' ', depth * 2).Append(p.GetPlayableType()?.Name).Append(" inputs=").Append(p.GetInputCount());
            if (p.IsPlayableOfType<AnimatorControllerPlayable>())
            {
                var c = (AnimatorControllerPlayable)p;
                sb.Append(" layers=").Append(c.GetLayerCount());
            }
            sb.AppendLine();
            bool layered = p.IsPlayableOfType<AnimationLayerMixerPlayable>();
            for (int i = 0; i < p.GetInputCount(); i++)
            {
                sb.Append(' ', depth * 2 + 1).Append($"[{i}] w={p.GetInputWeight(i):F2}");
                if (layered) sb.Append(" additive=").Append(((AnimationLayerMixerPlayable)p).IsLayerAdditive((uint)i));
                sb.AppendLine();
                DumpPlayable(sb, p.GetInput(i), depth + 1);
            }
        }

        private static T Field<T>(object o, string name) where T : class
        {
            for (var t = o?.GetType(); t != null; t = t.BaseType)
            {
                const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                var field = t.GetField(name, f);
                if (field != null) return field.GetValue(o) as T;
                var prop = t.GetProperty(name, f);
                if (prop != null && prop.GetIndexParameters().Length == 0) return prop.GetValue(o) as T;
            }
            return null;
        }

        private void EyeFinish()
        {
            eyeStep = -1;
            var s = eyeScene;
            eyeScene = null;
            s?.Destroy();
            Debug.Log("[VMB] Eye probe finished");
        }

        protected override void OnDestroy()
        {
            EyeFinish();
            base.OnDestroy();
        }
    }
}
