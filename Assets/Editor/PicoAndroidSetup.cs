using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.Management;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Management;
using Unity.XR.PXR;

/// <summary>
/// PICO Android 打包配置：启用 PICO XR Loader + Android/IL2CPP/ARM64 设置并输出 APK。
/// 菜单：Tools/Pico Android/1. 配置 Pico XR 与 Android 设置；2. 打包 Pico APK
/// </summary>
[InitializeOnLoad]
public static class PicoAndroidSetup
{
    private const string FlagPath = "Assets/Editor/.pico_build.flag";
    private const string ConfigFlagPath = "Assets/Editor/.pico_config.flag";
    private const string ScenePath = "Assets/Scenes/Campus.unity";
    private static string ApkPath => Path.Combine(Path.GetDirectoryName(Application.dataPath), "Builds", "Pico", "campus_pico.apk");
    private const string BundleId = "com.nbut.campus3d";
    private static bool _busy;

    static PicoAndroidSetup()
    {
        EditorApplication.update -= OnUpdate;
        EditorApplication.update += OnUpdate;
    }

    private static void OnUpdate()
    {
        if (!_busy && !EditorApplication.isPlaying && File.Exists(ConfigFlagPath))
        {
            File.Delete(ConfigFlagPath);
            ConfigureAndroidAndXR();
            return;
        }
        if (_busy || EditorApplication.isPlaying || !File.Exists(FlagPath)) return;
        _busy = true;
        try
        {
            File.Delete(FlagPath);
            ConfigureAndroidAndXR();
            BuildApk();
        }
        catch (Exception e)
        {
            Debug.LogError("[PicoAndroidSetup] 执行失败: " + e);
        }
        finally
        {
            _busy = false;
        }
    }

    [MenuItem("Tools/Pico Android/1. 配置 Pico XR 与 Android 设置")]
    public static void ConfigureAndroidAndXR()
    {
        // 1) 切到 Android 平台
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
        {
            bool ok = EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
            Debug.Log("[PicoAndroidSetup] 切换 Android 平台: " + ok);
        }

        // 2) 启用 XR Plugin Management 的 PICO Loader（仅 Android）
        if (!EditorBuildSettings.TryGetConfigObject<XRGeneralSettingsPerBuildTarget>(
                XRGeneralSettings.k_SettingsKey, out var perTarget) || perTarget == null)
        {
            perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
            string dir = "Assets/XR/Settings";
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            AssetDatabase.CreateAsset(perTarget, dir + "/XRGeneralSettingsPerBuildTarget.asset");
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);
        }
        var gs = perTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
        if (gs == null)
        {
            gs = ScriptableObject.CreateInstance<XRGeneralSettings>();
            gs.name = "Android Settings";
            perTarget.SetSettingsForBuildTarget(BuildTargetGroup.Android, gs);
            AssetDatabase.AddObjectToAsset(gs, perTarget);
        }
        gs.InitManagerOnStart = true;
        var mgr = gs.Manager;
        if (mgr == null)
        {
            mgr = ScriptableObject.CreateInstance<XRManagerSettings>();
            mgr.name = "Android Providers";
            gs.Manager = mgr;
            AssetDatabase.AddObjectToAsset(mgr, perTarget);
        }
        bool hasPico = false;
        foreach (var l in mgr.activeLoaders)
            if (l is PXR_Loader) { hasPico = true; break; }
        if (!hasPico)
        {
            var loader = ScriptableObject.CreateInstance<PXR_Loader>();
            loader.name = "PXR Loader";
            AssetDatabase.AddObjectToAsset(loader, perTarget);
            mgr.TryAddLoader(loader);
        }
        EditorUtility.SetDirty(perTarget);
        EditorUtility.SetDirty(gs);
        EditorUtility.SetDirty(mgr);
        AssetDatabase.SaveAssets();

        // 3) Android Player 设置（PICO SDK 要求 minSdk >= 26、OpenGLES3/Vulkan、64 位）
        PlayerSettings.productName = "浙大宁波理工学院3D校园";
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, BundleId);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
        PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
        PlayerSettings.runInBackground = true;
        EditorUserBuildSettings.development = false;
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        AssetDatabase.SaveAssets();
        Debug.Log("[PicoAndroidSetup] 配置完成：Android / IL2CPP / ARM64 / minSdk29 / OpenGLES3 / PXR_Loader / " + BundleId);
    }

    [MenuItem("Tools/Pico Android/2. 打包 Pico APK")]
    public static void BuildApk()
    {
        ConfigureAndroidAndXR();
        string dir = Path.GetDirectoryName(ApkPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
        var options = new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = ApkPath,
            target = BuildTarget.Android,
            options = BuildOptions.None
        };
        Debug.Log("[PicoAndroidSetup] 开始打包 APK -> " + ApkPath);
        var report = BuildPipeline.BuildPlayer(options);
        Debug.Log("[PicoAndroidSetup] 打包结束: " + report.summary.result
            + " | errors=" + report.summary.totalErrors
            + " | warnings=" + report.summary.totalWarnings
            + " | size=" + (report.summary.totalSize / 1048576) + "MB");
    }
}
