#if VMB_VRC && VMB_NDMF
using nadena.dev.ndmf;
using nadena.dev.ndmf.platform;
using UnityEditor;

namespace VrMocapBox.Integrations
{
    [InitializeOnLoad]
    internal static class NdmfAnalyzer
    {
        static NdmfAnalyzer()
        {
            FaceTrackingInspector.BuildCopy = (root, assets) =>
            {
                using (new OverrideTemporaryDirectoryScope(assets))
                    return AvatarProcessor.ProcessAvatar(root, AmbientPlatform.CurrentPlatform).Successful;
            };
        }
    }
}
#endif
