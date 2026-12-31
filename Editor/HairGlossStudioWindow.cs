using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace HairGlossStudio.Editor
{
    /// <summary>髪の材質を選び、プレビューで確かめてからツヤを適用・復元するウィンドウ。</summary>
    public class HairGlossStudioWindow : EditorWindow
    {
        private static readonly string[] ResolutionLabels = { "512", "1024", "2048" };
        private static readonly int[] ResolutionValues = { 512, 1024, 2048 };

        private GameObject targetRoot;
        private bool includeAllRenderers;
        private bool targetsFoldout = true;
        private bool advancedFoldout;
        private Vector2 scrollPos;
        private HairGlossSettings settings = new HairGlossSettings();
        private readonly List<HairMaterialTarget> targets = new List<HairMaterialTarget>();

        private HairGlossPreviewRenderer previewRenderer;
        private HairGlossProcessor processor;
        private string statusMessage;
        private MessageType statusMessageType = MessageType.Info;

        [MenuItem("Tools/Hair Gloss Studio (髪のツヤ設定)", false, 100)]
        [MenuItem("Tools/Chill-Bell Style/Hair Gloss Studio (髪のツヤ設定)", false, 100)]
        public static void ShowWindow()
        {
            HairGlossStudioWindow window = GetWindow<HairGlossStudioWindow>("Hair Gloss Studio");
            window.minSize = new Vector2(420f, 560f);
            window.Show();
        }

        private void OnEnable()
        {
            if (settings == null) settings = new HairGlossSettings();
            previewRenderer = new HairGlossPreviewRenderer();
            Undo.undoRedoPerformed += OnUndoRedo;
            if (targetRoot == null) targetRoot = Selection.activeGameObject;
            if (targetRoot != null) LoadTargets();
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            previewRenderer?.Dispose();
            previewRenderer = null;
            processor = null;
        }

        private void OnUndoRedo()
        {
            // Undo でスロット構成が変わる場合がある。プレビューを解除して読み直す。
            ReloadKeepingSelection();
            Repaint();
        }

        private void OnGUI()
        {
            scrollPos = EditorGUILayout.BeginScrollView(scrollPos);
            EditorGUILayout.Space(6);
            DrawTargetSection();
            EditorGUILayout.Space(8);

            EditorGUI.BeginChangeCheck();
            DrawSettingsSection();
            if (EditorGUI.EndChangeCheck() && previewRenderer.IsActive) UpdatePreview();

            EditorGUILayout.Space(8);
            DrawActionSection();
            if (!string.IsNullOrEmpty(statusMessage)) EditorGUILayout.HelpBox(statusMessage, statusMessageType);
            EditorGUILayout.Space(10);
            EditorGUILayout.EndScrollView();
        }

        // ---------------------------------------------------------------- 1. 対象

        private void DrawTargetSection()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("1. 対象", EditorStyles.boldLabel);
                var newRoot = (GameObject)EditorGUILayout.ObjectField("アバター または 髪", targetRoot, typeof(GameObject), true);
                if (newRoot != targetRoot)
                {
                    targetRoot = newRoot;
                    LoadTargets();
                }
                if (targetRoot == null)
                {
                    EditorGUILayout.HelpBox("シーン上のアバターまたは髪のオブジェクトを入れてください。", MessageType.Info);
                    return;
                }

                bool nextAll = EditorGUILayout.ToggleLeft("髪以外の材質も表示する", includeAllRenderers);
                if (nextAll != includeAllRenderers)
                {
                    includeAllRenderers = nextAll;
                    ReloadKeepingSelection();
                }

                if (targets.Count == 0)
                {
                    EditorGUILayout.HelpBox("髪の材質が見つかりませんでした。", MessageType.Warning);
                }
                else
                {
                    targetsFoldout = EditorGUILayout.Foldout(targetsFoldout, $"髪の材質 ({SelectedCount}/{targets.Count} 選択)", true);
                    if (targetsFoldout) DrawTargetList();
                }
                if (GUILayout.Button("読み込み直す", EditorStyles.miniButton)) LoadTargets();
            }
        }

        private void DrawTargetList()
        {
            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("髪をすべて選択", EditorStyles.miniButtonLeft))
                {
                    foreach (HairMaterialTarget t in targets) t.isSelected = t.IsSupported && t.isHairCandidate;
                }
                if (GUILayout.Button("選択解除", EditorStyles.miniButtonRight))
                {
                    foreach (HairMaterialTarget t in targets) t.isSelected = false;
                }
            }
            foreach (HairMaterialTarget t in targets)
            {
                using (new EditorGUI.DisabledScope(!t.IsSupported))
                {
                    string label = t.DisplayName + (t.isApplied ? "  ・適用済" : "");
                    t.isSelected = EditorGUILayout.ToggleLeft(new GUIContent(label, label), t.isSelected);
                    if (!t.IsSupported)
                    {
                        using (new EditorGUI.IndentLevelScope(2)) EditorGUILayout.LabelField(t.unsupportedReason, EditorStyles.wordWrappedMiniLabel);
                    }
                }
            }
            if (EditorGUI.EndChangeCheck()) OnTargetSelectionChanged();
        }

        // ---------------------------------------------------------------- 2. ツヤ

        private void DrawSettingsSection()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("2. ツヤ", EditorStyles.boldLabel);

                int preset = Segments("強さ", (int)settings.intensityPreset, "弱", "中", "強");
                if (preset != (int)settings.intensityPreset) settings.ApplyIntensityPreset((GlossIntensityPreset)preset);
                float intensity = EditorGUILayout.Slider(" ", settings.intensity, 0f, 2f);
                if (!Mathf.Approximately(intensity, settings.intensity))
                {
                    settings.intensity = intensity;
                    settings.intensityPreset = GlossIntensityPreset.Custom;
                }

                settings.finish = (GlossFinish)Segments("質感", (int)settings.finish, "グロス", "マット");

                int width = Segments("太さ", (int)settings.widthPreset, "細い", "普通", "太い");
                if (width != (int)settings.widthPreset) settings.ApplyWidthPreset((GlossWidthPreset)width);
                float ringWidth = EditorGUILayout.Slider(" ", settings.ringWidth, 4f, 16f);
                if (!Mathf.Approximately(ringWidth, settings.ringWidth))
                {
                    settings.ringWidth = ringWidth;
                    settings.widthPreset = GlossWidthPreset.Custom;
                }

                settings.relief = (StrandRelief)Segments("縁の崩れ方", (int)settings.relief, "なめらか", "毛束", "細かい");
                EditorGUILayout.Space(4);

                settings.enableAngelRing = EditorGUILayout.Toggle("天使の輪", settings.enableAngelRing);
                settings.softGlow = EditorGUILayout.Toggle("淡い光", settings.softGlow);
                settings.ringHeight = EditorGUILayout.Slider(new GUIContent("位置(上 → 下)", "頭の真上からの角度"),
                    settings.ringHeight, HairGlossSettings.MinRingHeight, HairGlossSettings.MaxRingHeight);
                EditorGUILayout.Space(4);

                settings.autoColor = EditorGUILayout.Toggle("髪色から自動で配色", settings.autoColor);
                if (!settings.autoColor) settings.glossColor = EditorGUILayout.ColorField("ツヤの色", settings.glossColor);
                settings.deepenBrightHair = EditorGUILayout.Toggle(
                    new GUIContent("明るい髪を引き立てる", "白や淡い髪では、輪の周りを同じ色合いで少し濃くして輪を見やすくします"), settings.deepenBrightHair);

                advancedFoldout = EditorGUILayout.Foldout(advancedFoldout, "詳細", true);
                if (!advancedFoldout) return;
                using (new EditorGUI.IndentLevelScope())
                {
                    settings.shadowMaskStrength = EditorGUILayout.Slider("影の中で弱める量", settings.shadowMaskStrength, 0f, 1f);
                    settings.textureResolution = EditorGUILayout.IntPopup("画像の大きさ", settings.textureResolution, ResolutionLabels, ResolutionValues);
                    settings.outputFolder = EditorGUILayout.DelayedTextField("出力先フォルダ", settings.outputFolder);
                }
                if (GUILayout.Button("ツヤの設定を初期値に戻す", EditorStyles.miniButton))
                {
                    settings = new HairGlossSettings();
                    GUI.changed = true;
                }
            }
        }

        private static int Segments(string label, int active, params string[] options)
        {
            Rect rect = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(false, 22f), new GUIContent(label));
            // Custom のときは、どれも選ばれていない表示にする
            int next = GUI.Toolbar(rect, active < options.Length ? active : -1, options);
            return next < 0 ? active : next;
        }

        // ---------------------------------------------------------------- 3. 確認と適用

        private int SelectedCount => targets.Count(t => t.isSelected && t.IsSupported);

        private void DrawActionSection()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("3. 確認と適用", EditorStyles.boldLabel);
                bool ready = targetRoot != null && SelectedCount > 0;
                bool preview = previewRenderer.IsActive;
                using (new EditorGUI.DisabledScope(!ready && !preview))
                {
                    bool next = GUILayout.Toggle(preview, preview ? "プレビューを終了" : "Scene ビューでプレビュー", "Button", GUILayout.Height(26));
                    if (next && !preview) UpdatePreview();
                    else if (!next && preview) previewRenderer.Stop();
                }
                using (new EditorGUI.DisabledScope(!ready))
                {
                    if (GUILayout.Button("材質を複製してツヤを適用", GUILayout.Height(34))) ApplyGlossToSelectedTargets();
                }
                using (new EditorGUI.DisabledScope(!targets.Any(t => t.isApplied)))
                {
                    if (GUILayout.Button("元の材質に戻す", GUILayout.Height(24))) RevertTargetsToOriginal();
                }
            }
        }

        private void LoadTargets()
        {
            previewRenderer.Stop();
            processor = null;
            targets.Clear();
            statusMessage = null;
            if (targetRoot != null) targets.AddRange(HairTargetDetector.DetectTargets(targetRoot, includeAllRenderers));
        }

        private void ReloadKeepingSelection()
        {
            Dictionary<(Renderer, int), bool> selection = targets.Where(t => t.renderer != null)
                .ToDictionary(t => (t.renderer, t.submeshIndex), t => t.isSelected);
            LoadTargets();
            foreach (HairMaterialTarget t in targets)
            {
                if (selection.TryGetValue((t.renderer, t.submeshIndex), out bool selected)) t.isSelected = selected && t.IsSupported;
            }
        }

        private void OnTargetSelectionChanged()
        {
            processor = null;
            if (!previewRenderer.IsActive) return;
            if (SelectedCount > 0) UpdatePreview();
            else previewRenderer.Stop();
        }

        private HairGlossProcessor GetProcessor() => processor ?? (processor = new HairGlossProcessor(targetRoot, targets));

        private void UpdatePreview()
        {
            HairGlossProcessor p = GetProcessor();
            try
            {
                previewRenderer.Show(p, targets, settings);
            }
            catch (System.Exception error) when (!(error is ExitGUIException))
            {
                processor = null;
                statusMessage = "プレビューを中止しました。 " + error.Message;
                statusMessageType = MessageType.Error;
                Debug.LogException(error);
                return;
            }
            if (!previewRenderer.IsActive)
            {
                LoadTargets();
                statusMessage = "材質が変わったため、一覧を更新しました。対象を確認してください。";
                statusMessageType = MessageType.Warning;
                return;
            }
            List<string> problems = p.Originals
                .Select(m => (m, problem: p.GetProblem(m, settings, HairGlossPreviewRenderer.PreviewResolution)))
                .Where(x => x.problem != null).Select(x => $"{x.m.name}: {x.problem}").ToList();
            statusMessage = problems.Count > 0 ? "ツヤを入れられない材質があります。\n" + string.Join("\n", problems) : null;
            statusMessageType = MessageType.Warning;
        }

        private void ApplyGlossToSelectedTargets()
        {
            if (targetRoot == null || SelectedCount == 0) return;
            previewRenderer.Stop();
            // 前回の解析のあとにポーズやメッシュが変わっていることがあるので、必ず作り直す
            processor = null;
            HairGlossProcessor.ApplyResult r = GetProcessor().Apply(settings);
            ReloadKeepingSelection();

            var lines = new List<string>();
            if (r.appliedSlots > 0) lines.Add($"{r.appliedSlots} か所に適用しました(材質 {r.materials} 個)。\n出力先: {r.folder}");
            if (r.keptEdits > 0) lines.Add($"手で変えた項目 {r.keptEdits} 個を引き継ぎました。");
            if (r.revertedSlots > 0) lines.Add($"選択を外した {r.revertedSlots} か所を元の材質に戻しました。");
            lines.AddRange(r.warnings);
            statusMessage = string.Join("\n", lines);
            statusMessageType = r.warnings.Count > 0 ? MessageType.Warning : MessageType.Info;
        }

        private void RevertTargetsToOriginal()
        {
            previewRenderer.Stop();
            int restored = HairGlossProcessor.Revert(targetRoot);
            int missing = HairTargetDetector.DetectTargets(targetRoot, true).Count(t => t.isApplied);
            LoadTargets();
            statusMessage = $"{restored} か所を元の材質に戻しました。" + (missing > 0 ? $"\n元の材質を特定できないため、{missing} か所はそのままです。" : "");
            statusMessageType = missing > 0 ? MessageType.Warning : MessageType.Info;
        }
    }
}