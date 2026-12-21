// Command-line APK build for device-qa:
//   Unity.exe -batchmode -quit -projectPath unity -buildTarget Android -executeMethod ArMap.App.Editor.BuildScript.BuildAndroid
// Add -development for a development build. Output: unity/Builds/ArMap.apk (git-ignored).
using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace ArMap.App.Editor
{
    public static class BuildScript
    {
        public const string OutputPath = "Builds/ArMap.apk";

        [MenuItem("AR Map/Build Android APK")]
        public static void BuildAndroid()
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android))
                Fail("Android Build Support is not installed for this editor.");

            ProjectSetup.Apply();
            if (!File.Exists(SceneBuilder.ScenePath)) SceneBuilder.BuildMainScene();

            Directory.CreateDirectory(Path.GetDirectoryName(OutputPath));
            EditorUserBuildSettings.buildAppBundle = false;

            var options = new BuildPlayerOptions
            {
                scenes = new[] { SceneBuilder.ScenePath },
                locationPathName = OutputPath,
                target = BuildTarget.Android,
                targetGroup = BuildTargetGroup.Android,
                options = Array.IndexOf(Environment.GetCommandLineArgs(), "-development") >= 0
                    ? BuildOptions.Development
                    : BuildOptions.None,
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;
            if (summary.result != BuildResult.Succeeded)
                Fail("Android build " + summary.result + " with " + summary.totalErrors + " error(s).");
            // summary.totalSize is the size of the build inputs; report the file that was written.
            Debug.Log("[ArMap] APK built: " + Path.GetFullPath(OutputPath) + " (" + new FileInfo(OutputPath).Length + " bytes)");
        }

        static void Fail(string message)
        {
            Debug.LogError("[ArMap] " + message);
            if (Application.isBatchMode) EditorApplication.Exit(1);
            throw new InvalidOperationException(message);
        }
    }
}
