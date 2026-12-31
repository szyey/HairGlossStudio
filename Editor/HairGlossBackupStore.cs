using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace HairGlossStudio.Editor
{
    [Serializable]
    public class RendererMaterialRecord
    {
        // 1.0 の記録。同じ生成材質に複数の元材質が記録されているときの区別にだけ使う
        public string rendererHierarchyPath;
        public string rendererGlobalObjectId;
        public int submeshIndex;

        public Material originalMaterial;
        public Material generatedMaterial;
        public string[] generatedTexturePaths;

        /// <summary>この生成材質を作ったアバター(または髪)。以前の版との対応を保つ。</summary>
        public string ownerId;
        /// <summary>ツールが作ったままの材質の写し(手直しは含めない)。手で直した項目を見分けるのに使う。</summary>
        public Material baseline;
    }

    /// <summary>
    /// 生成した材質と元の材質の対応表。
    /// 「スロットに今入っている材質」から元の材質を引くので、オブジェクトの名前・階層・シーンには左右されない。
    /// </summary>
    public class HairGlossBackupStore : ScriptableObject
    {
        [SerializeField]
        private List<RendererMaterialRecord> records = new List<RendererMaterialRecord>();

        public IReadOnlyList<RendererMaterialRecord> Records => records;

        public static HairGlossBackupStore LoadOrCreate(string assetPath)
        {
            var store = AssetDatabase.LoadAssetAtPath<HairGlossBackupStore>(assetPath);
            if (store != null) return store;
            HairTextureGenerator.EnsureFolderExists(System.IO.Path.GetDirectoryName(assetPath));
            if (System.IO.File.Exists(assetPath))
                throw new System.IO.IOException("対応表と同名のファイルがあります: " + assetPath);
            store = CreateInstance<HairGlossBackupStore>();
            try
            {
                AssetDatabase.CreateAsset(store, assetPath);
                if (AssetDatabase.LoadAssetAtPath<HairGlossBackupStore>(assetPath) != store)
                    throw new System.IO.IOException("対応表を保存できませんでした: " + assetPath);
                return store;
            }
            catch
            {
                if (!AssetDatabase.Contains(store)) DestroyImmediate(store);
                throw;
            }
        }

        /// <summary>
        /// このツールが作った材質なら true を返し、original に元の材質を入れる(元の材質が消えていれば null)。
        /// それ以外の材質なら false を返し、original にはその材質自身を入れる。
        /// </summary>
        public static bool TryResolveOriginal(Material material, Renderer renderer, int submeshIndex, out Material original)
        {
            var record = new Lookup().Resolve(material, renderer, submeshIndex, out bool applied);
            original = applied ? record?.originalMaterial : material;
            return applied;
        }

        /// <summary>検出1回分の索引。ストアを追加・移動したら次の検出で読み直す。</summary>
        internal sealed class Lookup
        {
            private readonly Dictionary<Material, List<RendererMaterialRecord>> byMaterial =
                new Dictionary<Material, List<RendererMaterialRecord>>();

            public Lookup()
            {
                foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(HairGlossBackupStore)))
                {
                    var store = AssetDatabase.LoadAssetAtPath<HairGlossBackupStore>(AssetDatabase.GUIDToAssetPath(guid));
                    if (store == null) continue;
                    foreach (var record in store.records)
                    {
                        if (record == null || record.generatedMaterial == null) continue;
                        if (!byMaterial.TryGetValue(record.generatedMaterial, out var list))
                            byMaterial[record.generatedMaterial] = list = new List<RendererMaterialRecord>();
                        list.Add(record);
                    }
                }
            }

            // 生成済みでも元材質が一意に決まらないときは、復元も新規適用もしない。
            public RendererMaterialRecord Resolve(Material material, Renderer renderer, int slot, out bool applied)
            {
                applied = false;
                if (material == null || !byMaterial.TryGetValue(material, out var candidates)) return null;
                applied = true;
                if (candidates.Count == 1) return candidates[0];

                var id = GlobalObjectId.GetGlobalObjectIdSlow(renderer);
                if (id.targetObjectId != 0 && !id.assetGUID.Empty())
                {
                    string key = id.ToString();
                    var exact = candidates.FindAll(r => r.rendererGlobalObjectId == key && r.submeshIndex == slot);
                    if (exact.Count > 0) candidates = exact;
                }
                var first = candidates[0];
                return candidates.TrueForAll(r => r.originalMaterial == first.originalMaterial) ? first : null;
            }
        }

        /// <summary>同じアバターの同じ元材質に、前に適用したときの記録。なければ null。</summary>
        public RendererMaterialRecord FindReusable(GameObject owner, Material original)
        {
            string saved = SavedId(owner), session = SessionId(owner);
            return records.Find(r => r.generatedMaterial != null && r.originalMaterial == original &&
                                     !string.IsNullOrEmpty(r.ownerId) && (r.ownerId == saved || r.ownerId == session));
        }

        public void Register(RendererMaterialRecord record, GameObject owner, Material original, Material generated, Material pristine, string[] texturePaths)
        {
            if (record == null)
            {
                record = new RendererMaterialRecord();
                records.Add(record);
            }
            record.ownerId = SavedId(owner) ?? SessionId(owner);
            record.originalMaterial = original;
            record.generatedMaterial = generated;
            record.generatedTexturePaths = texturePaths;
            if (record.baseline == null)
            {
                var baseline = new Material(pristine) { hideFlags = HideFlags.HideInHierarchy };
                try
                {
                    AssetDatabase.AddObjectToAsset(baseline, this);
                    if (!AssetDatabase.Contains(baseline) ||
                        AssetDatabase.GetAssetPath(baseline) != AssetDatabase.GetAssetPath(this))
                        throw new System.IO.IOException("手直し用の比較材質を保存できませんでした。");
                    record.baseline = baseline;
                }
                catch
                {
                    if (!AssetDatabase.Contains(baseline)) DestroyImmediate(baseline);
                    throw;
                }
            }
            LilToonMaterialConfigurator.CopyAll(record.baseline, pristine);
            record.baseline.name = generated.name + " (baseline)";
            EditorUtility.SetDirty(record.baseline);
            EditorUtility.SetDirty(this);
        }

        /// <summary>シーンに保存済みのオブジェクトの ID。未保存なら null。</summary>
        private static string SavedId(GameObject owner)
        {
            GlobalObjectId id = GlobalObjectId.GetGlobalObjectIdSlow(owner);
            return id.targetObjectId == 0 || id.assetGUID.Empty() ? null : id.ToString();
        }

        /// <summary>まだ保存していないオブジェクト用の、今回の Unity 起動中だけ有効な ID。</summary>
        private static string SessionId(GameObject owner)
        {
            const string key = "HairGlossStudio.Session";
            string session = SessionState.GetString(key, "");
            if (session == "")
            {
                session = Guid.NewGuid().ToString("N");
                SessionState.SetString(key, session);
            }
            return $"session:{session}:{owner.GetInstanceID()}";
        }
    }
}
