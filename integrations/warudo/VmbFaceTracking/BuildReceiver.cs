using System.IO;
using UnityEditor;
using UMod.ModTools.Export;

public static class BuildReceiver
{
    public static void VmbFaceTracking() => Build(nameof(VmbFaceTracking));
    public static void VmbEmbedTest() => Build(nameof(VmbEmbedTest));

    private static void Build(string name)
    {
        Unity.CodeEditor.CodeEditor.CurrentEditor.SyncAll();
        var settings = AssetDatabase.LoadAssetAtPath<ExportSettings>("Assets/Packages/UMod/ExportSettings.asset");
        var profile = settings.CreateNewExportProfile();
        profile.ModName = name;
        profile.ModAuthor = "VrMocapBox";
        profile.ModDescription = "VMB Face Tracking";
        profile.ModVersion = "0.1.0";
        profile.ModAssetsPath = "Assets/" + name;
        profile.ModExportPath = Directory.CreateDirectory("Output").FullName;
        // Unity builds the SDK stubs with split modules. uMod's AssemblyBuilder
        // uses the monolithic UnityEngine reference instead. Align the SDK
        // reference for the synchronous compiler only, never the player or Mod.
        const string stub = "Library/ScriptAssemblies/Warudo.Plugins.Core.dll";
        var original = File.ReadAllBytes(stub);
        var cecil = System.Reflection.Assembly.LoadFrom(Directory.GetFiles("Library/PackageCache",
            "Mono.Cecil.dll", SearchOption.AllDirectories)[0]);
        var moduleType = cecil.GetType("Mono.Cecil.ModuleDefinition");
        using var input = new MemoryStream(original);
        using var output = new MemoryStream();
        using var module = (System.IDisposable)moduleType.GetMethod("ReadModule", new[] { typeof(Stream) })
            .Invoke(null, new object[] { input });
        var resolver = moduleType.GetProperty("AssemblyResolver").GetValue(module);
        foreach (var assembly in System.AppDomain.CurrentDomain.GetAssemblies())
            if (!assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
                resolver.GetType().GetMethod("AddSearchDirectory").Invoke(resolver,
                    new object[] { Path.GetDirectoryName(assembly.Location) });
        foreach (var reference in (System.Collections.IEnumerable)moduleType.GetProperty("AssemblyReferences").GetValue(module))
        {
            var property = reference.GetType().GetProperty("Name");
            if ((string)property.GetValue(reference) == "UnityEngine.AnimationModule")
                property.SetValue(reference, "UnityEngine");
        }
        moduleType.GetMethod("Write", new[] { typeof(Stream) }).Invoke(module, new object[] { output });
        try
        {
            File.WriteAllBytes(stub, output.ToArray());
            UMod.BuildEngine.ModToolsUtil.StartBuild(settings);
        }
        finally { File.WriteAllBytes(stub, original); }
    }
}
