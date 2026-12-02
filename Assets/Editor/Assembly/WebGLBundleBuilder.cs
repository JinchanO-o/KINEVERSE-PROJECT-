using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Editor tool đóng gói các cụm model 3D thành AssetBundles chuẩn WebGL vào StreamingAssets/Bundles
/// để hỗ trợ Progressive Loading (tải địa hình trước, tải model lắp ghép sau).
/// </summary>
public static class WebGLBundleBuilder
{
    private const string OutputDir = "Assets/StreamingAssets/Bundles";
    private const string WebGLPlayerDir = @"E:\0. Study_code\2. Applications\utt-nckh\kineverse-ai\web-main\unity-build";

    [MenuItem("Tools/Assembly/Build WebGL Player")]
    public static void BuildWebGLPlayer()
    {
        var opts = new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/Main.unity" },
            locationPathName = WebGLPlayerDir,
            target = BuildTarget.WebGL,
            options = BuildOptions.None
        };
        BuildReport report = BuildPipeline.BuildPlayer(opts);
        if (report.summary.result != BuildResult.Succeeded)
        {
            Debug.LogError("[WebGLBundleBuilder] WebGL build failed: " + report.summary.result);
            if (Application.isBatchMode) EditorApplication.Exit(1);
            return;
        }
        Debug.Log($"[WebGLBundleBuilder] WebGL build succeeded ({report.summary.totalSize} bytes) -> {WebGLPlayerDir}");
    }

    [MenuItem("Tools/Assembly/Build WebGL Progressive Bundles")]
    public static void BuildWebGLBundles()
    {
        if (!Directory.Exists(OutputDir))
            Directory.CreateDirectory(OutputDir);

        var builds = new[]
        {
            new AssetBundleBuild
            {
                assetBundleName = "bridge_base.bundle",
                assetNames = new[]
                {
                    "Assets/Model 3d/mat_cau.fbx",
                    "Assets/Model 3d/tru_cau.fbx",
                    "Assets/Model 3d/tru_cau 1.fbx"
                }
            },
            new AssetBundleBuild
            {
                assetBundleName = "dragon_parts.bundle",
                assetNames = new[]
                {
                    "Assets/Model 3d/dau_rong.fbx",
                    "Assets/Model 3d/than_rong.fbx",
                    "Assets/Model 3d/duoi_rong.fbx",
                    "Assets/Model 3d/A3.fbx"
                }
            }
        };

        BuildPipeline.BuildAssetBundles(
            OutputDir,
            builds,
            BuildAssetBundleOptions.ChunkBasedCompression,
            BuildTarget.WebGL
        );
        AssetDatabase.Refresh();
        Debug.Log($"[WebGLBundleBuilder] Đã xuất AssetBundles WebGL vào {OutputDir}");
    }
}
