// Editor only. Copies MAPPLS_PUBLISHABLE_KEY from the repo's .env (one level above the Unity
// project) into the git-ignored runtime asset Assets/Resources/MapplsKey.txt.
// Runs before every build and from the menu AR Map > Install Mappls Key.
// The key itself is never logged.
using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace ArMap.Mappls.EditorTools
{
    public sealed class MapplsKeyInstaller : IPreprocessBuildWithReport
    {
        const string EnvVariable = "MAPPLS_PUBLISHABLE_KEY";

        public int callbackOrder { get { return -1000; } }

        public void OnPreprocessBuild(BuildReport report)
        {
            try
            {
                Install();
            }
            catch (MapplsException e)
            {
                throw new BuildFailedException("Mappls key: " + e.Message);
            }
        }

        [MenuItem("AR Map/Install Mappls Key")]
        static void InstallFromMenu()
        {
            try
            {
                Install();
                Debug.Log("Mappls publishable key installed at " + MapplsKeyStore.AssetPath + " (git-ignored).");
            }
            catch (MapplsException e)
            {
                Debug.LogError("Mappls key: " + e.Message);
            }
        }

        /// <summary>Throws MapplsException with a message that never contains the key.</summary>
        public static void Install()
        {
            string projectDir = Path.GetDirectoryName(Application.dataPath);  // .../unity
            string envPath = Path.Combine(Path.GetDirectoryName(projectDir), ".env");
            string assetFile = Path.Combine(projectDir, MapplsKeyStore.AssetPath);

            string key = ReadEnvValue(envPath, EnvVariable);
            if (key == null)
            {
                // No .env entry (for example a build machine): an already installed, valid asset is fine.
                if (File.Exists(assetFile))
                {
                    MapplsKeyRules.RequirePublishable(File.ReadAllText(assetFile));
                    return;
                }
                throw new MapplsException(EnvVariable + " was not found in " + envPath +
                    ". Add the publishable mpk_ key there (create it in the Mappls console, restricted to the Android application id).");
            }

            try
            {
                key = MapplsKeyRules.RequirePublishable(key);
            }
            catch (MapplsException e)
            {
                throw new MapplsException(EnvVariable + " in " + envPath + " is not usable: " + e.Message);
            }

            if (File.Exists(assetFile) && File.ReadAllText(assetFile).Trim() == key) return; // already current

            Directory.CreateDirectory(Path.GetDirectoryName(assetFile));
            File.WriteAllText(assetFile, key);
            AssetDatabase.ImportAsset(MapplsKeyStore.AssetPath, ImportAssetOptions.ForceUpdate);
        }

        /// <summary>Value of NAME=value in a .env file, or null. Handles `export `, quotes and comments.</summary>
        static string ReadEnvValue(string path, string name)
        {
            if (!File.Exists(path)) return null;
            foreach (string rawLine in File.ReadAllLines(path))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("export ", StringComparison.Ordinal)) line = line.Substring(7).TrimStart();
                if (!line.StartsWith(name, StringComparison.Ordinal)) continue;
                string rest = line.Substring(name.Length).TrimStart();
                if (!rest.StartsWith("=", StringComparison.Ordinal)) continue;
                string value = rest.Substring(1).Trim();
                int comment = value.IndexOf(" #", StringComparison.Ordinal);
                if (comment >= 0) value = value.Substring(0, comment).Trim();
                value = value.Trim('"', '\'');
                return value.Length == 0 ? null : value;
            }
            return null;
        }
    }
}
