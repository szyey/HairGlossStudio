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
            textures.ringMask = HairTextureGenerator.CreateMask("HairGlossRing", size, HairTextureGenerator.RingMask(a, strand, settings, lift));
            if (plan.shadeSlot != null)
            {
                textures.shadeMask = HairTextureGenerator.CreateMask("HairGlossShade", size, HairTextureGenerator.ShadeMask(a, strand, settings));
            }
            return textures;
        }

        /// <summary>この材質にツヤを入れられない理由。入れられるなら null。</summary>
        public string GetProblem(Material original, HairGlossSettings settings, int size)
        {
            if (!settings.enableAngelRing && !settings.softGlow) return "「天使の輪」と「淡い光」が両方オフです";
            HairAnalysis a = GetAnalysis(original, size);
            if (!a.hasCoverage) return "メッシュの UV を読み取れませんでした";
            return LilToonMaterialConfigurator.ComputePlan(original, settings, a.averageColor).ringSlot == null
                ? "MatCap とメインカラーの枠がすべて使用中です"
                : null;
        }

        // ---------------------------------------------------------------- 適用

        public ApplyResult Apply(HairGlossSettings settings)
        {
            string rootFolder = NormalizeFolder(settings.outputFolder);
            var result = new ApplyResult { folder = $"{rootFolder}/{HairTextureGenerator.SanitizeFileName(root.name)}" };
            var generated = new Dictionary<Material, Material>();
            var failed = new HashSet<Material>();
            Texture2D matCap = null;
            HairGlossBackupStore store = null;

            try
            {
                int index = 0;
                foreach (Material original in groups.Keys)
                {
                    EditorUtility.DisplayProgressBar("Hair Gloss Studio", $"ツヤを作っています: {original.name}", (float)index++ / groups.Count);
                    string problem = GetProblem(original, settings, settings.textureResolution);
                    if (problem != null)
                    {
                        result.warnings.Add($"{original.name}: {problem}");
                        failed.Add(original);
                        continue;
                    }
                    if (store == null) store = HairGlossBackupStore.LoadOrCreate($"{rootFolder}/HairGlossBackupStore.asset");
                    if (matCap == null) matCap = SaveMatCap($"{rootFolder}/HairGlossMatCap.png");
                    generated[original] = SaveMaterial(store, original, settings, matCap, result);
                }
                AssetDatabase.SaveAssets();
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            result.materials = generated.Count;
            SwapSlots(t =>
            {
                if (t.isSelected && t.IsSupported)
                {
                    if (generated.TryGetValue(t.originalMaterial, out Material m)) { result.appliedSlots++; return m; }
                    return null; // 作れなかった材質は、今の見た目のまま残す
                }
                // 一覧で選択を外した行は、元の材質に戻す
                if (!t.isApplied || t.originalMaterial == null) return null;
                result.revertedSlots++;
                return t.originalMaterial;
            }, targets, "Hair Gloss Studio を適用");
            return result;
        }

        private Material SaveMaterial(HairGlossBackupStore store, Material original, HairGlossSettings settings, Texture2D matCap, ApplyResult result)
        {
            RendererMaterialRecord record = store.FindReusable(root, original);
            string basePath = record != null && record.generatedTexturePaths != null && record.generatedTexturePaths.Length > 0
                ? record.generatedTexturePaths[0].Replace("_Ring.png", "")
                : UniqueBasePath(result.folder, original);

            HairGlossTextures masks = CreateMasks(original, settings, settings.textureResolution);
            var paths = new List<string> { basePath + "_Ring.png" };
            HairGlossTextures saved;
            try
            {
                saved = new HairGlossTextures { matCap = matCap, ringMask = HairTextureGenerator.SaveTexture(masks.ringMask, paths[0], false) };
                string shadePath = basePath + "_Shade.png";
                if (masks.shadeMask != null)
                {
                    saved.shadeMask = HairTextureGenerator.SaveTexture(masks.shadeMask, shadePath, false);
                    paths.Add(shadePath);
                }
                else if (record != null && record.generatedTexturePaths.Contains(shadePath))
                {
                    AssetDatabase.DeleteAsset(shadePath);
                }
            }
            finally
            {
                masks.DestroyMasks();
            }

            Color hair = GetAnalysis(original, settings.textureResolution).averageColor;
            var fresh = new Material(original);
            LilToonMaterialConfigurator.Build(fresh, original, settings, saved, hair);

            Material asset;
            if (record != null)
            {
                asset = record.generatedMaterial;
                var merged = new Material(fresh);
                if (record.baseline != null)
                {
                    result.keptEdits += LilToonMaterialConfigurator.KeepManualEdits(merged, original, asset, record.baseline);
                }
                LilToonMaterialConfigurator.CopyAll(asset, merged);
                EditorUtility.SetDirty(asset);
                UnityEngine.Object.DestroyImmediate(merged);
            }
            else
            {
                asset = new Material(fresh);
                AssetDatabase.CreateAsset(asset, basePath + "_HairGloss.mat");
            }
            store.Register(record, root, original, asset, fresh, paths.ToArray());
            UnityEngine.Object.DestroyImmediate(fresh);
            return asset;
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
            for (int i = 2; File.Exists(path + "_HairGloss.mat") || File.Exists(path + "_Ring.png"); i++) path = $"{name}_{i}";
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
                Undo.RecordObject(group.Key, undoName);
                group.Key.sharedMaterials = mats;
                EditorUtility.SetDirty(group.Key);
                PrefabUtility.RecordPrefabInstancePropertyModifications(group.Key);
            }
        }
    }
}
