using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace HairGlossStudio.Editor
{
    /// <summary>
    /// 選ばれた髪の解析結果を持ち、画像と材質を作る。
    /// 同じ元材質を使う部位は1組にまとめるので、材質が部位ごとに分かれない。
    /// </summary>
    public sealed class HairGlossProcessor
    {
        public sealed class ApplyResult
        {
            public int appliedSlots, revertedSlots, materials, keptEdits;
            public string folder;
            public readonly List<string> warnings = new List<string>();
        }

        private readonly GameObject root;
        private readonly List<HairMaterialTarget> targets;
        private readonly Dictionary<Material, List<HairSlot>> groups = new Dictionary<Material, List<HairSlot>>();
        private readonly HairFlowAnalyzer.Context context;
        private readonly Dictionary<(Material, int), HairAnalysis> analyses = new Dictionary<(Material, int), HairAnalysis>();
        private readonly Dictionary<(Material, int, StrandRelief), float[]> strands = new Dictionary<(Material, int, StrandRelief), float[]>();

        public IEnumerable<Material> Originals => groups.Keys;

        public HairGlossProcessor(GameObject root, List<HairMaterialTarget> targets)
        {
            this.root = root;
            this.targets = targets;
            foreach (HairMaterialTarget t in targets.Where(t => t.isSelected && t.IsSupported && t.renderer != null))
            {
                if (!groups.TryGetValue(t.originalMaterial, out List<HairSlot> slots))
                {
                    groups[t.originalMaterial] = slots = new List<HairSlot>();
                }
                slots.Add(new HairSlot { renderer = t.renderer, submeshIndex = t.submeshIndex });
            }
            context = HairFlowAnalyzer.CreateContext(
                HairTargetDetector.FindHead(root),
                groups.Values.SelectMany(s => s).Select(s => s.renderer).Distinct());
        }

        public HairAnalysis GetAnalysis(Material original, int size)
        {
            if (!analyses.TryGetValue((original, size), out HairAnalysis a))
            {
                analyses[(original, size)] = a = HairFlowAnalyzer.Analyze(context, original, groups[original], size);
            }
            return a;
        }

        /// <summary>輪と影のマスクをメモリ上に作る。MatCap は呼び出し側で入れる。</summary>
        public HairGlossTextures CreateMasks(Material original, HairGlossSettings settings, int size)
        {
            HairAnalysis a = GetAnalysis(original, size);
            var textures = new HairGlossTextures();
            GlossPlan plan = LilToonMaterialConfigurator.ComputePlan(original, settings, a.averageColor);
            if (!a.hasCoverage || plan.ringSlot == null) return textures;

            if (!strands.TryGetValue((original, size, settings.relief), out float[] strand))
            {
                strands[(original, size, settings.relief)] = strand = HairTextureGenerator.StrandPattern(a, settings.relief);
            }
            float lift = LilToonMaterialConfigurator.FrontLift(plan, a.averageColor);
            try
            {
                textures.ringMask = HairTextureGenerator.CreateMask("HairGlossRing", size, HairTextureGenerator.RingMask(a, strand, settings, lift));
                if (plan.shadeSlot != null)
                {
                    textures.shadeMask = HairTextureGenerator.CreateMask("HairGlossShade", size, HairTextureGenerator.ShadeMask(a, strand, settings));
                }
                return textures;
            }
            catch
            {
                textures.DestroyMasks();
                throw;
            }
        }

        /// <summary>この材質にツヤを入れられない理由。入れられるなら null。</summary>
        public string GetProblem(Material original, HairGlossSettings settings, int size)
        {
            if (targets.Where(t => t.isSelected && t.isApplied && t.originalMaterial == original)
                .Select(t => t.currentMaterial).Distinct().Skip(1).Any())
                return "複数の異なる適用版が選ばれています。部位を分けて適用してください";
            if (!settings.enableAngelRing && !settings.softGlow) return "「天使の輪」と「淡い光」が両方オフです";
            HairAnalysis a = GetAnalysis(original, size);
            if (!a.hasCoverage) return "メッシュの UV を読み取れませんでした";
            return LilToonMaterialConfigurator.ComputePlan(original, settings, a.averageColor).ringSlot == null
                ? "MatCap とメインカラーの枠がすべて使用中です"
                : null;
        }

        // ウィンドウを開いたまま、外部で材質やスロットが変わった場合に古い選択を適用しない。
        internal bool TargetsAreCurrent()
        {
            if (root == null) return false;
            var renderers = new HashSet<Renderer>(root.GetComponentsInChildren<Renderer>(true));
            foreach (var group in targets.Where(t => t.IsSupported && (t.isApplied || t.isSelected)).GroupBy(t => t.renderer))
            {
                if (group.Key == null || !renderers.Contains(group.Key)) return false;
                var mesh = HairTargetDetector.GetMesh(group.Key);
                var mats = group.Key.sharedMaterials;
                foreach (var t in group)
                {
                    int slot = t.submeshIndex;
                    if (mesh == null || mesh != t.mesh || t.currentMaterial == null || t.originalMaterial == null ||
                        slot < 0 || slot >= mesh.subMeshCount || slot >= mats.Length || mats[slot] != t.currentMaterial) return false;
                }
            }
            return true;
        }

        internal int KeepEdits(Material fresh, Material original, GlossPlan plan)
        {
            var previous = targets.FirstOrDefault(t => t.isSelected && t.originalMaterial == original &&
                t.record != null && t.record.baseline != null);
            if (previous == null) return 0;
            return LilToonMaterialConfigurator.KeepManualEdits(fresh, original, previous.currentMaterial, previous.record.baseline, plan.written);
        }

        // ---------------------------------------------------------------- 適用

        public ApplyResult Apply(HairGlossSettings settings)
        {
            string rootFolder = NormalizeFolder(settings.outputFolder);
            var result = new ApplyResult { folder = $"{rootFolder}/{HairTextureGenerator.SanitizeFileName(root.name)}" };
            var generated = new Dictionary<Material, Material>();
            if (!TargetsAreCurrent())
            {
                result.warnings.Add("一覧を開いた後に材質が変わりました。対象を確認してもう一度適用してください。");
                return result;
            }

            Texture2D matCap = null;
            HairGlossBackupStore store = null;
            string batchGuid = null;
            try
            {
                int index = 0;
                foreach (Material original in groups.Keys)
                {
                    EditorUtility.DisplayProgressBar("Hair Gloss Studio", $"ツヤを作っています: {original.name}", (float)index++ / groups.Count);
                    try
                    {
                        string problem = GetProblem(original, settings, settings.textureResolution);
                        if (problem != null)
                        {
                            result.warnings.Add($"{original.name}: {problem}");
                            continue;
                        }
                        // 適用ごとに新規フォルダ。別のアバターや Undo が指す以前の版は変更しない。
                        if (store == null)
                        {
                            HairTextureGenerator.EnsureFolderExists(result.folder);
                            batchGuid = AssetDatabase.CreateFolder(result.folder, "Gloss");
                            if (string.IsNullOrEmpty(batchGuid)) throw new IOException("出力フォルダを作成できませんでした。");
                            result.folder = AssetDatabase.GUIDToAssetPath(batchGuid);
                            if (string.IsNullOrEmpty(result.folder)) throw new IOException("出力フォルダを確認できませんでした。");
                            store = HairGlossBackupStore.LoadOrCreate($"{result.folder}/HairGlossBackupStore.asset");
                            matCap = SaveMatCap($"{result.folder}/HairGlossMatCap.png");
                        }
                        generated[original] = SaveMaterial(store, original, settings, matCap, result);
                    }
                    finally
                    {
                        analyses.Remove((original, settings.textureResolution));
                        strands.Remove((original, settings.textureResolution, settings.relief));
                    }
                }
                if (store != null)
                {
                    // 新しい材質と対応表だけを保存する。他の作業中のアセットには触れない。
                    foreach (Material material in generated.Values)
                    {
                        AssetDatabase.SaveAssetIfDirty(material);
                        if (EditorUtility.IsDirty(material)) throw new IOException("材質を保存できませんでした。");
                    }
                    AssetDatabase.SaveAssetIfDirty(store);
                    if (EditorUtility.IsDirty(store) || store.Records.Any(r =>
                        r.baseline == null || !AssetDatabase.Contains(r.baseline) || EditorUtility.IsDirty(r.baseline)))
                        throw new IOException("対応表を保存できませんでした。");
                }
                if (!TargetsAreCurrent()) throw new IOException("生成中に対象の材質が変わりました。");
            }
            catch (Exception error)
            {
                // 参照を切り替える前なので、今回新設したフォルダだけを取り消せる。
                result.keptEdits = 0;
                result.warnings.Add("適用を中止しました。 " + error.Message);
                if (!string.IsNullOrEmpty(batchGuid))
                {
                    var path = AssetDatabase.GUIDToAssetPath(batchGuid);
                    if (!string.IsNullOrEmpty(path) && !AssetDatabase.DeleteAsset(path))
                        result.warnings.Add("未使用の生成物が残りました: " + path);
                }
                Debug.LogException(error);
                return result;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            result.materials = generated.Count;
            try
            {
                SwapSlots(t =>
                {
                    if (!t.IsSupported) return null;
                    if (t.isSelected)
                    {
                        if (generated.TryGetValue(t.originalMaterial, out Material m)) { result.appliedSlots++; return m; }
                        return null; // 作れなかった材質は、今の見た目のまま残す
                    }
                    // 一覧で選択を外した行は、元の材質に戻す
                    if (!t.isApplied || t.originalMaterial == null) return null;
                    result.revertedSlots++;
                    return t.originalMaterial;
                }, targets, "Hair Gloss Studio を適用");
            }
            catch (Exception error)
            {
                result.appliedSlots = result.revertedSlots = result.keptEdits = 0;
                result.warnings.Add("材質の差し替えに失敗しました。生成物は残しています: " + result.folder);
                Debug.LogException(error);
            }
            return result;
        }

        private Material SaveMaterial(HairGlossBackupStore store, Material original, HairGlossSettings settings, Texture2D matCap, ApplyResult result)
        {
            string basePath = UniqueBasePath(result.folder, original);
            HairGlossTextures masks = CreateMasks(original, settings, settings.textureResolution);
            var paths = new List<string> { basePath + "_Ring.png" };
            Material fresh = null;
            Material asset = null;
            try
            {
                var saved = new HairGlossTextures
                {
                    matCap = matCap,
                    ringMask = HairTextureGenerator.SaveTexture(masks.ringMask, paths[0], false)
                };
                if (masks.shadeMask != null)
                {
                    string shadePath = basePath + "_Shade.png";
                    saved.shadeMask = HairTextureGenerator.SaveTexture(masks.shadeMask, shadePath, false);
                    paths.Add(shadePath);
                }
                Color hair = GetAnalysis(original, settings.textureResolution).averageColor;
                fresh = new Material(original);
                var plan = LilToonMaterialConfigurator.Build(fresh, original, settings, saved, hair);
                asset = new Material(fresh);
                result.keptEdits += KeepEdits(asset, original, plan);
                string path = basePath + "_HairGloss.mat";
                AssetDatabase.CreateAsset(asset, path);
                if (AssetDatabase.LoadAssetAtPath<Material>(path) != asset)
                    throw new IOException("材質を保存できませんでした: " + path);
                store.Register(null, root, original, asset, fresh, paths.ToArray());
                return asset;
            }
            finally
            {
                masks.DestroyMasks();
                if (fresh != null) UnityEngine.Object.DestroyImmediate(fresh);
                if (asset != null && !AssetDatabase.Contains(asset)) UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        private static Texture2D SaveMatCap(string path)
        {
            Texture2D temp = HairTextureGenerator.CreateMatCap();
            try { return HairTextureGenerator.SaveTexture(temp, path, true); }
            finally { UnityEngine.Object.DestroyImmediate(temp); }
        }

        /// <summary>ほかのアバターや、同じ名前の別の材質のファイルと重ならない保存名を決める。</summary>
        private static string UniqueBasePath(string folder, Material original)
        {
            string name = $"{folder}/{HairTextureGenerator.SanitizeFileName(original.name)}";
            string path = name;
            for (int i = 2; File.Exists(path + "_HairGloss.mat") || File.Exists(path + "_Ring.png") ||
                File.Exists(path + "_Shade.png") || AssetDatabase.LoadAssetAtPath<Material>(path + "_HairGloss.mat") != null; i++)
                path = $"{name}_{i}";
            return path;
        }

        public static string NormalizeFolder(string folder)
        {
            string path = (folder ?? "").Replace('\\', '/').Trim().TrimEnd('/');
            return path == "Assets" || path.StartsWith("Assets/") ? path : HairGlossSettings.DefaultOutputFolder;
        }

        // ---------------------------------------------------------------- 差し替え

        /// <summary>対象の中で、このツールが作った材質を元の材質に戻す。戻した数を返す。</summary>
        public static int Revert(GameObject root)
        {
            int count = 0;
            SwapSlots(t =>
            {
                if (!t.isApplied || t.originalMaterial == null) return null;
                count++;
                return t.originalMaterial;
            }, HairTargetDetector.DetectTargets(root, true), "Hair Gloss Studio を元に戻す");
            return count;
        }

        private static void SwapSlots(Func<HairMaterialTarget, Material> choose, List<HairMaterialTarget> targets, string undoName)
        {
            Undo.IncrementCurrentGroup();
            int groupId = Undo.GetCurrentGroup();
            try
            {
                foreach (IGrouping<Renderer, HairMaterialTarget> group in targets.Where(t => t.renderer != null).GroupBy(t => t.renderer))
                {
                    Material[] mats = group.Key.sharedMaterials;
                    bool changed = false;
                    foreach (HairMaterialTarget t in group)
                    {
                        if (t.submeshIndex >= mats.Length) continue;
                        Material next = choose(t);
                        if (next == null || mats[t.submeshIndex] == next) continue;
                        mats[t.submeshIndex] = next;
                        changed = true;
                    }
                    if (!changed) continue;
                    Undo.RegisterCompleteObjectUndo(group.Key, undoName);
                    group.Key.sharedMaterials = mats;
                    EditorUtility.SetDirty(group.Key);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(group.Key);
                }
                Undo.CollapseUndoOperations(groupId);
            }
            catch
            {
                Undo.RevertAllDownToGroup(groupId);
                throw;
            }
            finally
            {
                Undo.IncrementCurrentGroup();
            }
        }
    }
}
