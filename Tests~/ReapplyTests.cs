using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using HairGlossStudio.Editor;

static class ReapplyTests
{
    static int passed;
    static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("Failed: " + what);
        passed++;
        Console.WriteLine("PASS " + what);
    }

    static SkinnedMeshRenderer Hair(params Material[] materials) => new SkinnedMeshRenderer
    {
        name = "Hair",
        sharedMaterials = materials,
        sharedMesh = new Mesh { name = "Hair", subMeshCount = materials.Length }
    };

    static GameObject Avatar(params Renderer[] renderers) => new GameObject { name = "Avatar", renderers = renderers };
    static HairGlossProcessor Processor(GameObject root) => new HairGlossProcessor(root, HairTargetDetector.DetectTargets(root));
    static HairGlossProcessor.ApplyResult Apply(GameObject root) => Processor(root).Apply(new HairGlossSettings());

    static void Detection()
    {
        var shirt = Hair(new Material(null) { name = "Shirt" });
        shirt.name = "Shirt";
        shirt.sharedMesh.name = "Cloth";
        Check(!HairTargetDetector.DetectTargets(Avatar(shirt), true).Single().isSelected, "no automatic shirt selection");
        var hair = new Material(null) { name = "Hair" };
        var blue = new Material(null) { name = "Blue" };
        var r = Hair(hair);
        var root = Avatar(r);
        var processor = Processor(root);
        r.sharedMaterials = new[] { blue };
        var res = processor.Apply(new HairGlossSettings());
        Check(res.appliedSlots == 0 && res.warnings.Count != 0 && AssetDatabase.batches == 0 &&
            r.sharedMaterials[0] == blue, "stale material is preserved without creating assets");
        processor = Processor(root);
        r.sharedMesh = new Mesh { name = "New" };
        Check(!processor.TargetsAreCurrent(), "stale mesh invalidates the selection");
        processor = Processor(root);
        root.renderers = new Renderer[0];
        Check(!processor.TargetsAreCurrent(), "moved renderer is no longer a target");
        AssetDatabase.searches = 0;
        var rows = HairTargetDetector.DetectTargets(Avatar(Hair(Enumerable.Repeat(hair, 100).ToArray())));
        Check(rows.Count == 100 && AssetDatabase.searches == 1, "one store search for 100 slots");
    }

    static void Reapply()
    {
        var original = new Material(null) { name = "Hair" };
        original.SetFloat("_MatCap2ndBlend", 1);
        var r = Hair(original);
        var root = Avatar(r);
        var first = Apply(root);
        var old = r.sharedMaterials[0];
        Check(first.appliedSlots == 1 && old != original, "initial apply");
        var copy = Hair(old);
        var record = HairTargetDetector.DetectTargets(root).Single().record;
        var other = new Texture2D();
        record.generatedTexturePaths = new[] { "Assets/Moved_Ring.png", "Assets/Moved_Shade.png" };
        AssetDatabase.CreateAsset(other, record.generatedTexturePaths[0]);
        old.SetFloat("_User", 7);
        old.SetFloat("_MatCap2ndBlend", 0);
        var targets = HairTargetDetector.DetectTargets(root);
        var processor = new HairGlossProcessor(root, targets);
        using (var preview = new HairGlossPreviewRenderer())
        {
            var settings = new HairGlossSettings();
            preview.Show(processor, targets, settings);
            var shown = r.sharedMaterials[0];
            Check(shown != old && shown.GetFloat("_User") == 7 && shown.GetFloat("_MatCap2ndBlend") == 1,
                "preview preserves personal edits and tool-owned fields");
            settings.softGlow = settings.enableAngelRing = false;
            preview.Show(processor, targets, settings);
            Check(r.sharedMaterials[0] == old, "unavailable preview leaves the previous version");
        }
        int records = Undo.records;
        var second = Apply(root);
        var next = r.sharedMaterials[0];
        Check(second.folder != first.folder && next != old && Undo.records == records + 1,
            "reapply creates a new version and records Undo");
        Check(next.GetFloat("_User") == 7 && next.GetFloat("_MatCap2ndBlend") == 1 &&
            second.keptEdits == 1, "tool-owned field wins even if it matches the original");
        Check(copy.sharedMaterials[0] == old && old.GetFloat("_MatCap2ndBlend") == 0 && AssetDatabase.Contains(old),
            "duplicated avatar retains the previous version");
        Check(AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Moved_Ring.png") == other, "stale texture path is ignored");
        Check(Apply(Avatar(r, copy)).appliedSlots == 0 && r.sharedMaterials[0] == next && copy.sharedMaterials[0] == old,
            "different manual edits cannot silently collapse to one version");
        Check(HairGlossProcessor.Revert(root) == 1 && r.sharedMaterials[0] == original, "revert new version");
        Check(HairGlossProcessor.Revert(Avatar(copy)) == 1 && copy.sharedMaterials[0] == original, "revert old version");
    }

    static void Failure()
    {
        var a = Hair(new Material(null) { name = "Hair" });
        var b = Hair(new Material(null) { name = "Hair" });
        var root = Avatar(a, b);
        Check(Apply(root).appliedSlots == 2, "two materials with the same name applied");
        var before = AssetDatabase.assets.ToArray();
        var ma = a.sharedMaterials[0];
        var mb = b.sharedMaterials[0];
        HairTextureGenerator.failAt = 3; // shared MatCap, first ring, second ring
        var failed = Apply(root);
        Check(failed.appliedSlots == 0 && failed.warnings.Count > 0 && a.sharedMaterials[0] == ma &&
            b.sharedMaterials[0] == mb && before.SequenceEqual(AssetDatabase.assets), "failed second save only removes new batch");
        var external = new Material(null) { name = "external" };
        AssetDatabase.onSave = () => b.sharedMaterials = new[] { external };
        failed = Apply(root);
        AssetDatabase.onSave = null;
        Check(failed.appliedSlots == 0 && b.sharedMaterials[0] == external && a.sharedMaterials[0] == ma &&
            before.SequenceEqual(AssetDatabase.assets), "material changed during save");
        b.sharedMaterials = new[] { mb };
        PrefabUtility.fail = b;
        failed = Apply(root);
        PrefabUtility.fail = null;
        Check(failed.appliedSlots == 0 && a.sharedMaterials[0] == ma && b.sharedMaterials[0] == mb,
            "failed second renderer rolls back both swaps");
    }

    static void Legacy()
    {
        var a = new Material(null) { name = "Hair" };
        var b = new Material(null) { name = "Blue" };
        var r = Hair(a);
        var root = Avatar(r);
        Apply(root);
        var generated = r.sharedMaterials[0];
        var old = HairTargetDetector.DetectTargets(root).Single().record;
        var store = HairGlossBackupStore.LoadOrCreate("Assets/Legacy.asset");
        store.Register(null, root, b, generated, b, new string[0]);
        var row = HairTargetDetector.DetectTargets(root).Single();
        Check(row.isApplied && !row.IsSupported && row.originalMaterial == null, "ambiguous legacy record is disabled");
        Check(HairGlossProcessor.Revert(root) == 0 && r.sharedMaterials[0] == generated, "ambiguous revert does nothing");
        old.rendererGlobalObjectId = GlobalObjectId.GetGlobalObjectIdSlow(r).ToString();
        old.submeshIndex = 1;
        Check(HairGlossProcessor.Revert(root) == 0, "wrong slot is not an exact match");
        old.submeshIndex = 0;
        Check(HairGlossProcessor.Revert(root) == 1 && r.sharedMaterials[0] == a, "exact legacy renderer and slot can revert");
    }

    static void FlushDelay()
    {
        var callback = EditorApplication.delayCall;
        EditorApplication.delayCall = null;
        callback?.Invoke();
    }

    static void MovedPreview()
    {
        foreach (string action in new[] { "save", "prefab", "closing", "play", "reload", "stop" })
        {
            var source = new Material(null) { name = "Hair" };
            var external = new Material(null) { name = "Changed" };
            var r = Hair(source);
            var root = Avatar(r);
            var targets = HairTargetDetector.DetectTargets(root);
            using (var preview = new HairGlossPreviewRenderer())
            {
                preview.Show(new HairGlossProcessor(root, targets), targets, new HairGlossSettings());
                var temp = r.sharedMaterials[0];
                var copy = Hair(temp, external, temp);
                r.sharedMaterials = new[] { external, temp };
                switch (action)
                {
                    case "save": EditorSceneManager.sceneSaving(r.gameObject.scene, "scene"); break;
                    case "prefab": PrefabStage.prefabSaving(root); break;
                    case "closing": EditorSceneManager.sceneClosing(r.gameObject.scene, true); break;
                    case "play": EditorApplication.playModeStateChanged(PlayModeStateChange.ExitingEditMode); break;
                    case "reload": AssemblyReloadEvents.beforeAssemblyReload(); break;
                    default: preview.Stop(); break;
                }
                Check(temp != source && r.sharedMaterials.SequenceEqual(new[] { external, source }) &&
                    copy.sharedMaterials.SequenceEqual(new[] { source, external, source }), action + " restores exact preview refs");
                FlushDelay();
                Check(!preview.IsActive && temp.destroyed && r.sharedMaterials[0] == external, action + " preserves changes");
            }
        }
        Check(EditorSceneManager.sceneSaving == null && EditorSceneManager.sceneClosing == null &&
            PrefabStage.prefabSaving == null && EditorApplication.delayCall == null, "dispose detaches callbacks");
    }

    static void PreviewCopiesAndSave()
    {
        var source = new Material(null) { name = "Hair" };
        var a = Hair(source);
        Apply(Avatar(a));
        var generated = a.sharedMaterials[0];
        var b = Hair(source);
        var root = Avatar(a, b);
        var targets = HairTargetDetector.DetectTargets(root);
        foreach (var row in targets) row.isSelected = true;
        using (var preview = new HairGlossPreviewRenderer())
        {
            var processor = new HairGlossProcessor(root, targets);
            var settings = new HairGlossSettings();
            preview.Show(processor, targets, settings);
            var pa = a.sharedMaterials[0];
            var pb = b.sharedMaterials[0];
            Check(pa != generated && pb != source && pa != pb, "different restore destinations use distinct previews");
            var copy = Hair(pb, pa);
            PrefabStage.prefabSaving(root);
            EditorSceneManager.sceneSaving(a.gameObject.scene, "scene");
            Check(a.sharedMaterials[0] == generated && b.sharedMaterials[0] == source &&
                copy.sharedMaterials.SequenceEqual(new[] { source, generated }), "mixed original and generated slots");
            Check(EditorApplication.delayCall.GetInvocationList().Length == 1, "one pending resume");
            FlushDelay();
            Check(a.sharedMaterials[0] == pa && b.sharedMaterials[0] == pb &&
                copy.sharedMaterials.SequenceEqual(new[] { source, generated }), "only targets resume");
            PrefabStage.prefabSaving(root);
        }
        FlushDelay();
        Check(a.sharedMaterials[0] == generated && b.sharedMaterials[0] == source, "no resume after disposal");
    }

    static void PreviewFailure()
    {
        var source = new Material(null) { name = "Hair" };
        var r = Hair(source);
        var root = Avatar(r);
        var targets = HairTargetDetector.DetectTargets(root);
        var processor = new HairGlossProcessor(root, targets);
        var settings = new HairGlossSettings();
        using (var preview = new HairGlossPreviewRenderer())
        {
            preview.Show(processor, targets, settings);
            var temp = r.sharedMaterials[0];
            var copy = Hair(temp);
            settings.ringWidth++;
            HairTextureGenerator.failMaskAt = 1;
            bool failed = false;
            try { preview.Show(processor, targets, settings); }
            catch (InvalidOperationException) { failed = true; }
            Check(failed && !preview.IsActive && temp.destroyed && r.sharedMaterials[0] == source &&
                copy.sharedMaterials[0] == source, "failed regeneration restores all references");
            preview.Show(processor, targets, settings);
            Check(preview.IsActive && r.sharedMaterials[0] != source, "retry after failure");
        }
    }

    static void SaveScope()
    {
        var source = new Material(null) { name = "Hair" };
        var r = Hair(source);
        var root = Avatar(r);
        var other = new Material(null);
        AssetDatabase.CreateAsset(other, "Assets/Unrelated.mat");
        EditorUtility.SetDirty(other);
        var before = AssetDatabase.assets.ToArray();
        foreach (bool baseline in new[] { true, false })
        {
            AssetDatabase.failBaseline = baseline;
            AssetDatabase.failSave = !baseline;
            var result = Apply(root);
            AssetDatabase.failBaseline = AssetDatabase.failSave = false;
            Check(result.appliedSlots == 0 && result.warnings.Count > 0 && r.sharedMaterials[0] == source &&
                before.SequenceEqual(AssetDatabase.assets), baseline ? "missing baseline" : "unsaved store");
        }
        Check(Apply(root).appliedSlots == 1 && EditorUtility.IsDirty(other) && AssetDatabase.globalSaves == 0,
            "apply leaves unrelated changes unsaved");
    }

    static void Main()
    {
        Detection();
        Reapply();
        Failure();
        Legacy();
        MovedPreview();
        PreviewCopiesAndSave();
        PreviewFailure();
        SaveScope();
        Console.WriteLine(passed + " checks passed");
    }
}
