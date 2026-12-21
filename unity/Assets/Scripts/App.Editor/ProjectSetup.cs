// Applies every player / XR setting the app depends on, so the project state is reproducible:
//   Unity.exe -batchmode -quit -projectPath unity -executeMethod ArMap.App.Editor.ProjectSetup.Apply
// Safe to run repeatedly. Works without the Android build module installed (it only writes settings).
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.XR.ARCore;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Management;

namespace ArMap.App.Editor
{
    public static class ProjectSetup
    {
        public const string ApplicationId = "com.zenithratech.armap";
        public const string ProductName = "AR Map";
        public const string CompanyName = "Zenithra Tech";
        const string CameraUsage = "The camera is used to find the floor and show the 3D map on it.";
        const string ArCoreLoaderType = "UnityEngine.XR.ARCore.ARCoreLoader";
        const string XrFolder = "Assets/XR";
        const string XrSettingsFolder = "Assets/XR/Settings";

        [MenuItem("AR Map/Apply Project Settings")]
        public static void Apply()
        {
            ApplyPlayerSettings();
            ApplyXrSettings();
            AssetDatabase.SaveAssets();
            Debug.Log("[ArMap] Project settings applied.");
        }

        static void ApplyPlayerSettings()
        {
            NamedBuildTarget android = NamedBuildTarget.Android;

            PlayerSettings.companyName = CompanyName;
            PlayerSettings.productName = ProductName;
            PlayerSettings.SetApplicationIdentifier(android, ApplicationId);
            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            // ARCore XR Plug-in 6.4 on Unity 6000.3+: "Required" with OpenGLES3 needs API 25.
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel25;
            // The data layer calls the Mappls API over HTTPS.
            PlayerSettings.Android.forceInternetPermission = true;

            // OpenGLES3 only: the long-standing ARCore path, and it keeps min API at 25 (Vulkan needs 29).
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });

            PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
            // Android has no manifest text for the camera prompt (the ARCore plug-in adds the CAMERA
            // permission itself); this string is what iOS would show.
            PlayerSettings.iOS.cameraUsageDescription = CameraUsage;

            SetActiveInputHandlerToInputSystem();
        }

        // 0 = old Input Manager, 1 = Input System package, 2 = both. There is no public API for it.
        static void SetActiveInputHandlerToInputSystem()
        {
            Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
            if (assets == null || assets.Length == 0) return;
            var so = new SerializedObject(assets[0]);
            SerializedProperty handler = so.FindProperty("activeInputHandler");
            if (handler != null && handler.intValue != 1)
            {
                handler.intValue = 1;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        static void ApplyXrSettings()
        {
            Directory.CreateDirectory(XrFolder);
            Directory.CreateDirectory(XrSettingsFolder);
            AssetDatabase.Refresh();

            // XR Plug-in Management: ARCore loader for Android.
            if (!EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget perTarget) || perTarget == null)
            {
                const string path = XrFolder + "/XRGeneralSettingsPerBuildTarget.asset";
                perTarget = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(path);
                if (perTarget == null)
                {
                    perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                    AssetDatabase.CreateAsset(perTarget, path);
                }
                EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);
            }

            const BuildTargetGroup group = BuildTargetGroup.Android;
            if (!perTarget.HasSettingsForBuildTarget(group)) perTarget.CreateDefaultSettingsForBuildTarget(group);
            if (!perTarget.HasManagerSettingsForBuildTarget(group)) perTarget.CreateDefaultManagerSettingsForBuildTarget(group);

            XRGeneralSettings general = perTarget.SettingsForBuildTarget(group);
            general.InitManagerOnStart = true;
            XRManagerSettings manager = perTarget.ManagerSettingsForBuildTarget(group);

            bool hasLoader = false;
            foreach (XRLoader loader in manager.activeLoaders)
            {
                if (loader != null && loader.GetType().FullName == ArCoreLoaderType) hasLoader = true;
            }
            if (!hasLoader && !XRPackageMetadataStore.AssignLoader(manager, ArCoreLoaderType, group))
                throw new System.InvalidOperationException("Could not assign the ARCore loader for Android.");

            EditorUtility.SetDirty(general);
            EditorUtility.SetDirty(manager);
            EditorUtility.SetDirty(perTarget);

            // ARCore: the app is useless without AR, so mark it Required.
            ARCoreSettings arcore = ARCoreSettings.currentSettings;
            if (arcore == null)
            {
                const string path = XrSettingsFolder + "/ARCoreSettings.asset";
                arcore = AssetDatabase.LoadAssetAtPath<ARCoreSettings>(path);
                if (arcore == null)
                {
                    arcore = ScriptableObject.CreateInstance<ARCoreSettings>();
                    AssetDatabase.CreateAsset(arcore, path);
                }
                ARCoreSettings.currentSettings = arcore;
            }
            arcore.requirement = ARCoreSettings.Requirement.Required;
            arcore.depth = ARCoreSettings.Requirement.Optional;
            EditorUtility.SetDirty(arcore);
        }
    }
}
