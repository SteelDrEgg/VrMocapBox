using UnityEngine;

namespace VrMocapBox
{
    public enum FaceTrackingMode { Auto, Native, VRCFT }

    [DisallowMultipleComponent, AddComponentMenu("VMB/VMB FT Exporter")]
    public sealed class VmbFaceTracking : MonoBehaviour
    {
        [Tooltip("Auto uses enabled VRChat native face tracking first, then VRCFT inputs on the built avatar.")]
        public FaceTrackingMode Mode;
        public bool IncludeInactiveMeshes;
        [HideInInspector] public string ProfileJson;

        // Expose the component enable checkbox even though all work is editor-only.
        private void OnEnable() { }
    }
}
