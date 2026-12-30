using System;
using System.Collections.Generic;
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
        }

        public void Dispose()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= Stop;
            EditorApplication.quitting -= Stop;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorSceneManager.sceneSaving -= OnSceneSaving;
            Stop();
        }

        /// <summary>プレビューを始める、または今の設定で作り直す。</summary>
        public void Show(HairGlossProcessor newProcessor, List<HairMaterialTarget> newTargets, HairGlossSettings settings)
        {
            if (processor != newProcessor)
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
                if (!materials.TryGetValue(original, out Material material))
                {
                    materials[original] = material = new Material(original) { hideFlags = HideFlags.HideAndDontSave };
                }
                if (textures[original].ringMask != null)
                {
                    var plan = LilToonMaterialConfigurator.Build(material, original, settings, textures[original],
                        processor.GetAnalysis(original, PreviewResolution).averageColor);
                    processor.KeepEdits(material, original, plan);
                    ready.Add(original);
                }
                material.name = original.name + " (Hair Gloss Preview)";
            }
            IsActive = true;
            Swap();
        }

        public void Stop()
        {
            Restore();
            IsActive = false;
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
                        if (!ready.Contains(t.originalMaterial)) continue;
                        next = materials[t.originalMaterial];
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

        private void OnSceneSaving(Scene scene, string path)
        {
            if (!IsActive || swapped.Count == 0) return;
            Restore();
            EditorApplication.delayCall += () => { if (IsActive) Swap(); };
        }

        private void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode) Stop();
        }
    }
}
