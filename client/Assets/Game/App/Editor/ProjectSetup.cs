using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.ARFoundation;

namespace Game.App.Editor
{
    /// <summary>
    /// Applique les réglages du projet qui ne s'écrivent pas à la main : réglages joueur, assets URP,
    /// loaders XR, scènes du build. Idempotent. En CI :
    /// <c>-batchmode -quit -executeMethod Game.App.Editor.ProjectSetup.Apply</c>.
    /// </summary>
    public static class ProjectSetup
    {
        // Annexe F de docs/spec.md : la valeur de référence est tools/app-config.json.
        // Ce fichier n'existe pas encore ; quand il existera, lire l'identifiant depuis lui.
        const string ApplicationId = "dev.unbot.app";
        const string ProductName = "Unbot";
        const string MinimumIosVersion = "16.0"; // docs/versions.md
        const AndroidSdkVersions MinimumAndroidSdk = AndroidSdkVersions.AndroidApiLevel29; // docs/versions.md

        const string CameraUsage = "Unbot shows robots in your surroundings through the camera. "
            + "Images are processed on your device and are never recorded or sent.";
        const string LocationUsage = "Unbot uses your approximate location to pick the game area you are in. "
            + "Your precise position is never sent.";

        const string MainScene = "Assets/Game/App/Scenes/Main.unity";
        const string RenderingFolder = "Assets/Game/App/Rendering";
        const string RendererPath = RenderingFolder + "/UnbotRenderer.asset";
        const string PipelinePath = RenderingFolder + "/UnbotPipeline.asset";

        // Même clé que XRGeneralSettings.k_SettingsKey ; écrite en clair parce que ce champ est
        // obsolète depuis XR Plug-in Management 4.7 et que son remplaçant n'existe pas avant.
        const string XrSettingsKey = "com.unity.xr.management.loader_settings";
        const string XrSettingsPath = "Assets/XR/XRGeneralSettingsPerBuildTarget.asset";

        [MenuItem("Unbot/Appliquer la configuration du projet")]
        public static void Apply()
        {
            ApplyPlayerSettings();
            ApplyRenderPipeline();
            ApplyXrLoaders();
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(MainScene, true) };
            AssetDatabase.SaveAssets();
            Debug.Log("ProjectSetup : configuration appliquée.");
        }

        static void ApplyPlayerSettings()
        {
            PlayerSettings.productName = ProductName;
            PlayerSettings.companyName = ProductName;
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;

            foreach (var target in new[] { NamedBuildTarget.Android, NamedBuildTarget.iOS })
            {
                PlayerSettings.SetApplicationIdentifier(target, ApplicationId);
                PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.IL2CPP);
            }

            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = MinimumAndroidSdk;
            // ARCore 6.3.5 : Vulkan en premier, OpenGLES3 en repli quand l'AR est requise.
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android,
                new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 });

            PlayerSettings.iOS.targetOSVersionString = MinimumIosVersion;
            PlayerSettings.iOS.cameraUsageDescription = CameraUsage;
            PlayerSettings.iOS.locationUsageDescription = LocationUsage;
        }

        static void ApplyRenderPipeline()
        {
            if (!AssetDatabase.IsValidFolder(RenderingFolder))
                AssetDatabase.CreateFolder("Assets/Game/App", "Rendering");

            var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererPath);
            if (renderer == null)
            {
                renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
                AssetDatabase.CreateAsset(renderer, RendererPath);
                ResourceReloader.ReloadAllNullIn(renderer, UniversalRenderPipelineAsset.packagePath);
            }

            renderer.depthPrimingMode = DepthPrimingMode.Disabled; // exigé par XR Simulation
            AddRendererFeature<ARBackgroundRendererFeature>(renderer);
            AddRendererFeature<ARCommandBufferSupportRendererFeature>(renderer); // ARCore sous Vulkan
            EditorUtility.SetDirty(renderer);

            var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
            if (pipeline == null)
            {
                pipeline = UniversalRenderPipelineAsset.Create(renderer);
                AssetDatabase.CreateAsset(pipeline, PipelinePath);
            }

            GraphicsSettings.defaultRenderPipeline = pipeline;
        }

        // Reprend ScriptableRendererDataEditor.AddComponent d'URP 17.3 : la feature est un sous-asset,
        // référencé par la liste et par la table de ses identifiants locaux.
        static void AddRendererFeature<T>(ScriptableRendererData renderer) where T : ScriptableRendererFeature
        {
            if (renderer.TryGetRendererFeature<T>(out _))
                return;

            var feature = ScriptableObject.CreateInstance<T>();
            feature.name = typeof(T).Name;
            AssetDatabase.AddObjectToAsset(feature, renderer);
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out string _, out long localId);

            var serialized = new SerializedObject(renderer);
            var features = serialized.FindProperty("m_RendererFeatures");
            features.arraySize++;
            features.GetArrayElementAtIndex(features.arraySize - 1).objectReferenceValue = feature;
            var map = serialized.FindProperty("m_RendererFeatureMap");
            map.arraySize++;
            map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        static void ApplyXrLoaders()
        {
            var settings = LoadOrCreateXrSettings();
            AssignLoader(settings, BuildTargetGroup.Android, "UnityEngine.XR.ARCore.ARCoreLoader");
            AssignLoader(settings, BuildTargetGroup.iOS, "UnityEngine.XR.ARKit.ARKitLoader");
            // XR Simulation, pour le mode Play de l'éditeur et les tests PlayMode.
            AssignLoader(settings, BuildTargetGroup.Standalone, "UnityEngine.XR.Simulation.SimulationLoader");
        }

        static XRGeneralSettingsPerBuildTarget LoadOrCreateXrSettings()
        {
            if (EditorBuildSettings.TryGetConfigObject(XrSettingsKey, out XRGeneralSettingsPerBuildTarget settings)
                && settings != null)
                return settings;

            settings = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(XrSettingsPath);
            if (settings == null)
            {
                if (!AssetDatabase.IsValidFolder("Assets/XR"))
                    AssetDatabase.CreateFolder("Assets", "XR");
                settings = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                AssetDatabase.CreateAsset(settings, XrSettingsPath);
            }

            EditorBuildSettings.AddConfigObject(XrSettingsKey, settings, true);
            return settings;
        }

        static void AssignLoader(XRGeneralSettingsPerBuildTarget settings, BuildTargetGroup group, string loaderType)
        {
            if (!settings.HasManagerSettingsForBuildTarget(group))
                settings.CreateDefaultManagerSettingsForBuildTarget(group);
            if (XRPackageMetadataStore.IsLoaderAssigned(loaderType, group))
                return;
            if (!XRPackageMetadataStore.AssignLoader(settings.ManagerSettingsForBuildTarget(group), loaderType, group))
                throw new InvalidOperationException($"Impossible d'activer {loaderType} pour {group}.");
        }
    }
}
