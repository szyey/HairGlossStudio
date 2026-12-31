using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HairGlossStudio.Editor
{
    /// <summary>
    /// Scene ビューのプレビュー。画像も材質もメモリ上だけに作り、適用と同じ処理で見た目を作る。
    /// シーンの保存・再生・終了の前には必ず元の材質へ戻す。
    /// </summary>
    public sealed class HairGlossPreviewRenderer : IDisposable
    {
        private sealed class Entry
        {
            public HairMaterialTarget target;
            public Material previous;
            public Material shown;
        }

        public const int PreviewResolution = 512;

        private readonly List<Entry> swapped = new List<Entry>();
        // 同じ元材質でも、未適用のスロットと適用済みのスロットの戻り先は違う。
        // 変更前の材質ごとにプレビューを分け、複製・移動先からも一意に戻せるようにする。
        private readonly Dictionary<Material, Material> materials = new Dictionary<Material, Material>();
        private readonly Dictionary<Material, HairGlossTextures> textures = new Dictionary<Material, HairGlossTextures>();
        private Texture2D matCap;
        private string textureKey;
        private readonly HashSet<Material> ready = new HashSet<Material>();
        private HairGlossProcessor processor;
        private List<HairMaterialTarget> targets;

        public bool IsActive { get; private set; }

        public HairGlossPreviewRenderer()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorSceneManager.sceneSaving += OnSceneSaving;
            EditorSceneManager.sceneClosing += OnSceneClosing;
            PrefabStage.prefabSaving += OnPrefabSaving;
        }

        public void Dispose()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= Stop;
            EditorApplication.quitting -= Stop;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorSceneManager.sceneSaving -= OnSceneSaving;
            EditorSceneManager.sceneClosing -= OnSceneClosing;
            PrefabStage.prefabSaving -= OnPrefabSaving;
            Stop();
        }

        /// <summary>プレビューを始める、または今の設定で作り直す。</summary>
        public void Show(HairGlossProcessor newProcessor, List<HairMaterialTarget> newTargets, HairGlossSettings settings)
        {
            try
            {
                ShowInternal(newProcessor, newTargets, settings);
            }
            catch
            {
                Stop();
                throw;
            }
        }

        private void ShowInternal(HairGlossProcessor newProcessor, List<HairMaterialTarget> newTargets, HairGlossSettings settings)
        {
            if (processor != newProcessor || targets != newTargets)
            {
                Stop();
                processor = newProcessor;
                targets = newTargets;
            }
            if (matCap == null) matCap = HairTextureGenerator.CreateMatCap();

            bool rebuild = textureKey != settings.TextureKey;
            if (rebuild) Restore();
            if (swapped.Count == 0 && !processor.TargetsAreCurrent())
            {
                Stop();
                return;
            }
            ready.Clear();
            textureKey = settings.TextureKey;
            var versions = targets.Where(t => t.isSelected && t.IsSupported && t.currentMaterial != null)
                .ToLookup(t => t.originalMaterial, t => t.currentMaterial);
            foreach (Material original in processor.Originals)
            {
                if (processor.GetProblem(original, settings, PreviewResolution) != null) continue;
                if (rebuild || !textures.ContainsKey(original))
                {
                    if (textures.TryGetValue(original, out HairGlossTextures old)) old.DestroyMasks();
                    HairGlossTextures created = processor.CreateMasks(original, settings, PreviewResolution);
                    created.matCap = matCap;
                    textures[original] = created;
                }
                if (textures[original].ringMask == null) continue;
                foreach (Material current in versions[original].Distinct())
                {
                    if (!materials.TryGetValue(current, out Material material))
                    {
                        materials[current] = material = new Material(original) { hideFlags = HideFlags.HideAndDontSave };
                    }
                    var plan = LilToonMaterialConfigurator.Build(material, original, settings, textures[original],
                        processor.GetAnalysis(original, PreviewResolution).averageColor);
                    processor.KeepEdits(material, original, plan);
                    material.name = original.name + " (Hair Gloss Preview)";
                    ready.Add(current);
                }
            }
            IsActive = true;
            Swap();
        }

        public void Stop()
        {
            EditorApplication.delayCall -= ResumeAfterSave;
            IsActive = false;
            Restore();
            RestoreMovedPreviews();
            processor = null;
            targets = null;
            textureKey = null;
            foreach (HairGlossTextures t in textures.Values) t.DestroyMasks();
            textures.Clear();
            foreach (Material m in materials.Values) UnityEngine.Object.DestroyImmediate(m);
            materials.Clear();
            ready.Clear();
            if (matCap != null) UnityEngine.Object.DestroyImmediate(matCap);
            matCap = null;
        }

        private void Swap()
        {
            if (swapped.Count == 0)
            {
                foreach (HairMaterialTarget t in targets)
                {
                    if (t.renderer == null || !t.IsSupported) continue;
                    Material[] mats = t.renderer.sharedMaterials;
                    if (t.submeshIndex >= mats.Length) continue;
                    Material next;
                    if (mats[t.submeshIndex] != t.currentMaterial) continue;
                    if (t.isSelected)
                    {
                        if (t.currentMaterial == null || !ready.Contains(t.currentMaterial)) continue;
                        next = materials[t.currentMaterial];
                    }
                    else if (t.isApplied) next = t.originalMaterial;
                    else continue;
                    swapped.Add(new Entry { target = t, previous = mats[t.submeshIndex], shown = next });
                    mats[t.submeshIndex] = next;
                    t.renderer.sharedMaterials = mats;
                }
            }
            SceneView.RepaintAll();
        }

        private void Restore()
        {
            foreach (Entry e in swapped)
            {
                Renderer r = e.target.renderer;
                if (r == null) continue;
                Material[] mats = r.sharedMaterials;
                if (e.target.submeshIndex >= mats.Length) continue;
                // プレビュー中にほかの操作で差し替えられたスロットは触らない
                if (mats[e.target.submeshIndex] != e.shown) continue;
                mats[e.target.submeshIndex] = e.previous;
                r.sharedMaterials = mats;
            }
            swapped.Clear();
            SceneView.RepaintAll();
        }

        // スロットの並び替えやプレビュー中の複製で、元の対象外に一時材質が残る。
        // 保存・終了のときだけ一時材質の参照を確認する。手動で選んだ材質は変更しない。
        private void RestoreMovedPreviews()
        {
            if (materials.Count == 0) return;
            var originals = materials.Where(p => p.Value != null).ToDictionary(p => p.Value, p => p.Key);
            var slots = new List<Material>();
            foreach (var renderer in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (renderer == null || EditorUtility.IsPersistent(renderer)) continue;
                renderer.GetSharedMaterials(slots);
                bool changed = false;
                for (int i = 0; i < slots.Count; i++)
                {
                    if (slots[i] == null || !originals.TryGetValue(slots[i], out Material previous)) continue;
                    slots[i] = previous;
                    changed = true;
                }
                if (changed) renderer.SetSharedMaterials(slots);
            }
        }

        private void OnSceneClosing(Scene scene, bool removingScene)
        {
            if (IsActive && targets.Any(t => t.renderer != null && t.renderer.gameObject.scene == scene))
                Stop();
        }

        private void OnSceneSaving(Scene scene, string path) => BeforeSave();
        private void OnPrefabSaving(GameObject root) => BeforeSave();

        private void BeforeSave()
        {
            if (!IsActive) return;
            Restore();
            RestoreMovedPreviews();
            EditorApplication.delayCall -= ResumeAfterSave;
            EditorApplication.delayCall += ResumeAfterSave;
        }

        private void ResumeAfterSave()
        {
            if (!IsActive) return;
            if (!processor.TargetsAreCurrent()) Stop();
            else Swap();
        }

        private void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode) Stop();
        }
    }
}
