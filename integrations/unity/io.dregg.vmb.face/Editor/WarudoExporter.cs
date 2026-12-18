#if UNITY_EDITOR_WIN && VMB_VRC
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace VrMocapBox.Integrations
{
    internal static class WarudoProject
    {
        internal const string Version = "2021.3.45f2";
        private const string Marker = ".vmb-warudo-project";
        private const string Signature = "io.dregg.vmb.face/warudo/2";
        private const string PackageName = "app.warudo.modtool";
        private const string Revision = "e5038890371487ea9a144b5ea759c8dbfd17e84a";
        internal static readonly string Cache = "Library/PackageCache/" + PackageName + "@" + Revision.Substring(0, 10);
        internal const string Embedded = "Packages/" + PackageName;
        internal const string Reinitialize = "Initialize again with the complete official Warudo SDK 0.14.5.1 ZIP.";
        private const string Settings = "ProjectSettings/ProjectVersion.txt";
        private const string Core = "Warudo/Scripts/Warudo/Core/Server/Service.cs";
        private static readonly string[] Roots = { "Assets", "Packages", "ProjectSettings" };

        internal static string FindEditor()
        {
            var hub = Directory.GetParent(EditorApplication.applicationPath).Parent.Parent;
            return Path.Combine(hub.FullName, Version, "Editor", "Unity.exe");
        }

        internal static void CheckEditor(string editor)
        {
            if (!File.Exists(editor) || !string.Equals(Path.GetFileName(editor), "Unity.exe", StringComparison.OrdinalIgnoreCase)
                || FileVersionInfo.GetVersionInfo(editor).ProductVersion?.Split('_')[0] != Version)
                throw new IOException("Select Unity " + Version + " (Unity.exe).");
        }

        private static void Validate(string path, bool initialized = false)
        {
            var package = Path.Combine(path, Embedded);
            if (!File.Exists(Path.Combine(package, "package.json")))
                throw new IOException("Unsupported SDK or missing Mod Tool cache. " + Reinitialize);
            foreach (var file in new[] { Settings, "Packages/manifest.json", "Packages/packages-lock.json",
                         Embedded + "/" + Core, Embedded + "/Warudo Mod Tools/Scripts/Editor/ModToolsMenu.cs",
                         Embedded + "/Packages/UMod/Plugin/Editor/UMod-BuildEngine.dll" })
                if (!File.Exists(Path.Combine(path, file))) throw new IOException("Missing SDK file: " + file + ". " + Reinitialize);
            if (File.ReadLines(Path.Combine(path, Settings)).FirstOrDefault() != "m_EditorVersion: " + Version)
                throw new IOException("Expected Unity " + Version + ". " + Reinitialize);
            var info = JObject.Parse(File.ReadAllText(Path.Combine(package, "package.json")));
            var entry = JObject.Parse(File.ReadAllText(Path.Combine(path, "Packages/packages-lock.json")))["dependencies"]?[PackageName];
            // Unity rewrites the Git lock entry after importing the private embedded copy.
            bool pinned = (string)entry?["source"] == "git" && (string)entry["hash"] == Revision;
            bool local = initialized && (string)entry?["source"] == "embedded" && (string)entry["version"] == "file:" + PackageName;
            if ((!pinned && !local) || (string)info["name"] != PackageName || (string)info["version"] != "0.14.5")
                throw new IOException("Unexpected Warudo Mod Tool revision. " + Reinitialize);
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(Path.Combine(package, Core)))
                if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") !=
                    "2336C10D9ED3985D720A0B52BAAA56F9DBAA609168BE7D28B5CD4B44A549F109")
                    throw new IOException("Warudo Core fingerprint mismatch. " + Reinitialize);
        }

        internal static bool IsCurrent(string path) =>
            File.Exists(Path.Combine(path, Marker)) && File.ReadAllText(Path.Combine(path, Marker)) == Signature;

        internal static FileStream Acquire(string path)
        {
            if (!IsCurrent(path)) throw new IOException("Outdated or unrecognized VMB build project. " + Reinitialize);
            FileStream lease;
            try { lease = File.Open(Path.Combine(path, ".vmb-lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException e) { throw new IOException("Build project busy. Wait for the other export and retry.", e); }
            try
            {
                try { CheckIdle(path); }
                catch (IOException e) { throw new IOException("Close the SDK project in Unity 2021 and retry.", e); }
                Validate(path, true);
                return lease;
            }
            catch { lease.Dispose(); throw; }
        }

        private static void CheckIdle(string path)
        {
            var file = Path.Combine(path, "Temp/UnityLockfile");
            if (File.Exists(file))
                using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }

        internal static void CopyTree(string source, string target)
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked SDK paths are unsupported: " + source);
            if (File.Exists(source)) { File.Copy(source, target); return; }
            Directory.CreateDirectory(target);
            foreach (var child in Directory.EnumerateFileSystemEntries(source))
                CopyTree(child, Path.Combine(target, Path.GetFileName(child)));
        }

        private static void Extract(string source, string target)
        {
            using (var zip = ZipFile.OpenRead(source))
            {
                var version = zip.Entries.Single(e => e.FullName == Settings || e.FullName.EndsWith("/" + Settings));
                var prefix = version.FullName.Substring(0, version.FullName.Length - Settings.Length);
                foreach (var entry in zip.Entries)
                {
                    if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal) || entry.Name.Length == 0) continue;
                    var relative = entry.FullName.Substring(prefix.Length);
                    if (relative.StartsWith(Cache + "/", StringComparison.Ordinal))
                        relative = Embedded + relative.Substring(Cache.Length);
                    else if (!Roots.Any(root => relative.StartsWith(root + "/", StringComparison.Ordinal))) continue;
                    else if (relative.StartsWith(Embedded + "/", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Unexpected embedded Mod Tool. " + Reinitialize);
                    if (relative.IndexOfAny(new[] { ':', '\\' }) >= 0 || relative.Split('/').Any(p => p.TrimEnd(' ', '.').Length == 0))
                        throw new IOException("Invalid SDK path: " + relative);
                    var file = Path.GetFullPath(Path.Combine(target, relative));
                    if (!file.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Invalid SDK path: " + relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    entry.ExtractToFile(file);
                }
            }
        }

        internal static string Create(string source, string parent)
        {
            source = Path.GetFullPath(source);
            parent = Path.GetFullPath(parent);
            bool folder = Directory.Exists(source);
            if (folder)
            {
                CheckIdle(source);
                if (!Directory.Exists(Path.Combine(source, Cache)) || Directory.Exists(Path.Combine(source, Embedded)))
                    throw new IOException("Expected the original SDK project with its Mod Tool cache. " + Reinitialize);
                if (Roots.Append(Cache).Any(root => (parent + "\\").StartsWith(Path.GetFullPath(Path.Combine(source, root)) + "\\", StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Build directory inside SDK.");
            }
            // Leave room for deeply nested Mod Tool paths under Windows MAX_PATH.
            var target = Path.Combine(parent, Guid.NewGuid().ToString("N").Substring(0, 12));
            if (Directory.Exists(target)) throw new IOException("Build directory already exists. Retry setup.");
            Directory.CreateDirectory(target);
            try
            {
                if (folder)
                {
                    foreach (var root in Roots) CopyTree(Path.Combine(source, root), Path.Combine(target, root));
                    CopyTree(Path.Combine(source, Cache), Path.Combine(target, Embedded));
                }
                else Extract(source, target);
                Validate(target);
                File.WriteAllText(Path.Combine(target, Marker), Signature);
                return target;
            }
            catch { Directory.Delete(target, true); throw; }
        }
    }

    internal sealed class WarudoExporter : EditorWindow
    {
        private const string Key = "io.dregg.vmb.face.warudo.";
        private string editor, project, directory, version = "1.0.0";
        private Texture2D icon;
        private bool settingsOpen, advanced;
        private Vector2 scroll;
        private static string status
        {
            get => SessionState.GetString(Key + "status", "");
            set => SessionState.SetString(Key + "status", value);
        }
        private GameObject avatar;
        private string modName = "", author = "";

        [MenuItem("Tools/VMB/Warudo Exporter")]
        private static void Open() => GetWindow<WarudoExporter>("Warudo Exporter");

        private void OnEnable()
        {
            editor = EditorPrefs.GetString(Key + "editor", WarudoProject.FindEditor());
            project = EditorPrefs.GetString(Key + "project", "");
            directory = EditorPrefs.GetString(Key + "directory",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Warudo Mods"));
            settingsOpen = !Directory.Exists(project) || !File.Exists(editor);
            if (Directory.Exists(project) && !WarudoProject.IsCurrent(project))
            {
                settingsOpen = true;
                status = WarudoProject.Reinitialize;
                project = "";
            }
        }

        private void OnInspectorUpdate()
        {
            if (WarudoBuild.Current != null || avatar) Repaint();
        }

        private void OnGUI()
        {
            var job = WarudoBuild.Current;
            scroll = EditorGUILayout.BeginScrollView(scroll);
            if (job != null)
            {
                EditorGUILayout.HelpBox(job.Phase, MessageType.Info);
                if (GUILayout.Button("Cancel export")) job.Cancel();
            }
            else if (status.Length > 0) EditorGUILayout.HelpBox(status, MessageType.Info);
            using (new EditorGUI.DisabledScope(job != null)) DrawSettings();
            using (new EditorGUILayout.HorizontalScope())
            {
                var log = SessionState.GetString(Key + "log", "");
                var output = EditorPrefs.GetString(Key + "output", "");
                using (new EditorGUI.DisabledScope(!File.Exists(log)))
                    if (GUILayout.Button("View Unity 2021 log")) EditorUtility.OpenWithDefaultApp(log);
                using (new EditorGUI.DisabledScope(!File.Exists(output)))
                    if (GUILayout.Button("Show last successful export")) EditorUtility.RevealInFinder(output);
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawSettings()
        {
            var configured = Directory.Exists(project) && File.Exists(editor);
            settingsOpen = EditorGUILayout.Foldout(settingsOpen, configured ? "Settings" : "Settings · Setup required", true);
            if (settingsOpen) DrawSetup();
            if (!configured) return;

            EditorGUILayout.Space();
            var selected = (GameObject)EditorGUILayout.ObjectField("Avatar", avatar, typeof(GameObject), true);
            if (selected != avatar)
            {
                avatar = selected;
                modName = avatar ? avatar.name : "";
                icon = null;
                version = "1.0.0";
            }
            if (avatar && !EditorUtility.IsPersistent(avatar) &&
                avatar.GetComponent<VRC.SDK3.Avatars.Components.VRCAvatarDescriptor>())
                DrawFaceTracking();
            modName = EditorGUILayout.TextField("Mod name", modName);
            author = EditorGUILayout.TextField("Author", author);
            version = EditorGUILayout.TextField("Version", version);
            icon = (Texture2D)EditorGUILayout.ObjectField("Icon (PNG / JPEG)", icon, typeof(Texture2D), false);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel("Output");
                GUILayout.Label(new GUIContent(directory, directory), EditorStyles.textField, GUILayout.ExpandWidth(true), GUILayout.MinWidth(30));
                if (GUILayout.Button("Browse…", GUILayout.Width(75)))
                {
                    var path = EditorUtility.OpenFolderPanel("Select output folder", Directory.Exists(directory) ? directory : "", "");
                    if (path.Length > 0) EditorPrefs.SetString(Key + "directory", directory = path);
                }
            }
            EditorGUILayout.Space();
            var error = WarudoTask.InputError(avatar, modName.Trim(), author.Trim(), version.Trim(), icon);
            var outputError = !Path.IsPathRooted(directory);
            if (error != null || outputError)
                EditorGUILayout.HelpBox(error ?? "Choose an output folder.", avatar ? MessageType.Warning : MessageType.Info);
            using (new EditorGUI.DisabledScope(error != null || EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                using (new EditorGUI.DisabledScope(outputError))
                    if (GUILayout.Button("Export Warudo Mod", GUILayout.Height(32))) Stage(true);
                advanced = EditorGUILayout.Foldout(advanced, "Advanced", true);
                if (advanced)
                {
                    EditorGUILayout.HelpBox("Replace staged input without running Unity 2021. Only use trusted assets.", MessageType.Info);
                    if (GUILayout.Button("Stage Warudo Task")) Stage(false);
                }
            }
        }

        private void DrawFaceTracking()
        {
            var component = avatar.GetComponent<VmbFaceTracking>();
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(new GUIContent("FT Profile", "Face Tracking Profile"));
                GUILayout.Label(!component ? "None" : component.enabled ? component.Mode.ToString() : "Disabled");
                using (new EditorGUI.DisabledScope(EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode))
                {
                    if (!GUILayout.Button(component ? "Edit" : "Add", GUILayout.Width(75))) return;
                    if (!component) component = Undo.AddComponent<VmbFaceTracking>(avatar);
                    if (component) UnityEditorInternal.InternalEditorUtility.SetIsInspectorExpanded(component, true);
                    Selection.activeGameObject = avatar;
                    EditorGUIUtility.PingObject(avatar);
                }
            }
        }

        private void DrawSetup()
        {
            EditorGUILayout.LabelField("Unity " + WarudoProject.Version, EditorStyles.boldLabel);
            EditorGUILayout.SelectableLabel(editor, GUILayout.Height(20));
            if (GUILayout.Button("Select Unity.exe"))
            {
                var file = EditorUtility.OpenFilePanel("Unity 2021", "", "exe");
                if (file.Length > 0) editor = file;
            }
            EditorGUILayout.HelpBox("Use the official Warudo SDK 0.14.5.1 ZIP or its extracted project with Library/PackageCache intact. Setup creates a private copy.", MessageType.Info);
            if (GUILayout.Button("Initialize from SDK ZIP")) Setup(EditorUtility.OpenFilePanel("Warudo SDK", "", "zip"));
            if (GUILayout.Button("Initialize from SDK project")) Setup(EditorUtility.OpenFolderPanel("Warudo SDK", "", ""));
            if (project.Length > 0)
            {
                EditorGUILayout.LabelField(project, EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Check setup")) Setup(null);
            }
        }

        private void Stage(bool build)
        {
            var phase = "Setup / input";
            try
            {
                WarudoProject.CheckEditor(editor);
                var destination = Path.Combine(directory, modName.Trim() + ".warudo");
                if (build && !Path.IsPathRooted(directory)) throw new IOException("Choose an output folder.");
                bool replace = build && File.Exists(destination);
                if (replace && !EditorUtility.DisplayDialog("Replace existing mod?",
                    destination + "\n\nReplace this file after a successful build?", "Replace", "Cancel")) return;
                var task = WarudoTask.Stage(project, avatar, modName.Trim(), author.Trim(), step =>
                {
                    phase = step;
                    if (EditorUtility.DisplayCancelableProgressBar("Warudo", step,
                        step == "Publishing input" ? 0.9f : step == "Migration" ? 0.5f : 0.1f))
                        throw new OperationCanceledException();
                }, version.Trim(), icon);
                var tracking = task.profileMode == "none" ? "No face profile" :
                    task.profileMode == "vrcft" ? $"VRCFT · {task.animatorTargets} inputs" :
                    $"Native · {task.animatorTargets} Animator targets, {task.shapeTargets} blendshapes";
                var summary = $"{tracking} · {task.dependencies.Count} assets.";
                status = $"Staged {task.modName} ({task.id})\n{summary}";
                EditorPrefs.SetString(Key + "editor", editor);
                phase = "Unity 2021 launch";
                if (build) WarudoBuild.Start(editor, project, task, message =>
                {
                    UnityEngine.Debug.Log("[VMB] " + message);
                    if (WarudoBuild.Current != null)
                        SessionState.SetString(Key + "log", WarudoBuild.Current.Log);
                    if (message.StartsWith("Built ", StringComparison.Ordinal))
                    {
                        var file = message.Substring(6);
                        try
                        {
                            WarudoBuild.Publish(file, destination, replace);
                            file = destination;
                            message = "Exported " + file;
                        }
                        catch (Exception e)
                        {
                            message = "Output copy failed: " + e.Message + "\nVerified build: " + file;
                            UnityEngine.Debug.LogWarning(message);
                        }
                        EditorPrefs.SetString(Key + "output", file);
                        message += "\n" + summary;
                    }
                    status = message;
                    if (this) Repaint();
                });
            }
            catch (OperationCanceledException) { status = "Cancelled during " + phase; }
            catch (Exception e) { status = phase + " failed: " + e.Message; UnityEngine.Debug.LogException(e); }
            finally { EditorUtility.ClearProgressBar(); }
        }

        private void Setup(string source)
        {
            if (source == "") return;
            try
            {
                WarudoProject.CheckEditor(editor);
                EditorUtility.DisplayProgressBar("Warudo SDK", "Checking build project…", 0.5f);
                var path = source == null ? project : WarudoProject.Create(source,
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VMB", "Warudo"));
                using (WarudoProject.Acquire(path))
                {
                    EditorPrefs.SetString(Key + "project", project = path);
                    EditorPrefs.SetString(Key + "editor", editor);
                    settingsOpen = false;
                    status = "Build project ready.";
                }
            }
            catch (Exception e) { status = "SDK setup failed: " + e.Message; UnityEngine.Debug.LogException(e); }
            finally { EditorUtility.ClearProgressBar(); }
        }
    }
}
#endif
