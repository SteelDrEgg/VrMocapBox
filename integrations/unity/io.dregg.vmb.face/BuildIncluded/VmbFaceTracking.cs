using UnityEngine;

namespace VrMocapBox
{
    [DisallowMultipleComponent, AddComponentMenu("VMB/VMB FT Exporter")]
    public sealed class VmbFaceTracking : MonoBehaviour
    {
        public bool IncludeInactiveMeshes;
        [HideInInspector] public string ProfileJson;
    }
}
