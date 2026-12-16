using System;
using Newtonsoft.Json;
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Vmb.Face.Pumkin")]

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Vmb.Face.Analysis")]

namespace VrMocapBox.Integrations
{
    internal static class ProfileJson
    {
        internal static string Serialize(FaceProfile profile)
        {
            if (profile == null) throw new FormatException("Empty profile");
            profile.Validate();
            var json = JsonConvert.SerializeObject(profile, Formatting.Indented,
                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
            if (System.Text.Encoding.UTF8.GetByteCount(json) > 1048576)
                throw new FormatException("Profile exceeds Warudo receiver limit of 1 MiB");
            return json;
        }
    }
}
