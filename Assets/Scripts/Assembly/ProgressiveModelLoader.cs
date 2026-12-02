using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// ProgressiveModelLoader: Tải trước phòng Lab (địa hình/bàn), sau đó tải bất đồng bộ từng cụm model 3D
/// (AssetBundles) từ Vercel/StreamingAssets để giảm thời gian chờ khi mở WebGL.
/// </summary>
public class ProgressiveModelLoader : MonoBehaviour
{
    [Serializable]
    public class BundleStage
    {
        public string id;
        public string displayName;
        public string bundleFileName;
        public bool autoLoadOnStart = true;
    }

    [Header("Progressive Stages")]
    public string baseBundleUrl = ""; // Để trống sẽ tự dùng Application.streamingAssetsPath + "/Bundles"
    public List<BundleStage> stages = new List<BundleStage>
    {
        new BundleStage { id = "bridge", displayName = "Cụm Mặt cầu & Trụ cầu", bundleFileName = "bridge_base.bundle", autoLoadOnStart = true },
        new BundleStage { id = "dragon", displayName = "Cụm Đầu, Thân & Đuôi Rồng", bundleFileName = "dragon_parts.bundle", autoLoadOnStart = true },
    };

    private readonly HashSet<string> _loadedIds = new HashSet<string>();

    void Start()
    {
        if (string.IsNullOrEmpty(baseBundleUrl))
            baseBundleUrl = Application.streamingAssetsPath.TrimEnd('/') + "/Bundles";

        StartCoroutine(LoadAutoStages());
    }

    public void LoadModuleById(string id)
    {
        if (_loadedIds.Contains(id)) return;
        foreach (var stage in stages)
        {
            if (stage.id == id)
            {
                StartCoroutine(LoadStageRoutine(stage));
                return;
            }
        }
    }

    IEnumerator LoadAutoStages()
    {
        foreach (var stage in stages)
        {
            if (stage.autoLoadOnStart && !_loadedIds.Contains(stage.id))
                yield return LoadStageRoutine(stage);
        }
    }

    IEnumerator LoadStageRoutine(BundleStage stage)
    {
        string url = $"{baseBundleUrl.TrimEnd('/')}/{stage.bundleFileName}";
        HUD.ShowMessage($"Đang tải {stage.displayName}...", 3f);
        KineverseBridge.NotifyWebState("bundle_loading", stage.id);

        using (UnityWebRequest req = UnityWebRequestAssetBundle.GetAssetBundle(url))
        {
            var op = req.SendWebRequest();
            while (!op.isDone)
            {
                int pct = Mathf.RoundToInt(op.progress * 100f);
                KineverseBridge.NotifyWebState("bundle_progress", $"{stage.id}:{pct}");
                yield return null;
            }

            if (req.result != UnityWebRequest.Result.Success)
            {
                // Nếu chưa build AssetBundle (scene đang dùng prefab sẵn), bỏ qua êm ái
                Debug.Log($"[ProgressiveModelLoader] Không tìm thấy bundle {url} ({req.error}), dùng model sẵn trong scene nếu có.");
                yield break;
            }

            AssetBundle bundle = DownloadHandlerAssetBundle.GetContent(req);
            if (bundle == null) yield break;

            foreach (GameObject prefab in bundle.LoadAllAssets<GameObject>())
            {
                var instance = Instantiate(prefab);
                instance.name = prefab.name;
            }
            bundle.Unload(false);
            _loadedIds.Add(stage.id);

            if (AssemblyManager.Instance != null)
                AssemblyManager.Instance.InitializeWithTemplate();

            HUD.ShowMessage($"Đã tải xong {stage.displayName}", 2.5f);
            KineverseBridge.NotifyWebState("bundle_ready", stage.id);
        }
    }
}
