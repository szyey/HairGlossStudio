using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace HairGlossStudio.Editor
{
    /// <summary>一覧に出す1行。レンダラーの材質スロット1つにあたる。</summary>
    public class HairMaterialTarget
    {
        public Renderer renderer;
        public int submeshIndex;
        internal Mesh mesh;
        /// <summary>今スロットに入っている材質。</summary>
        public Material currentMaterial;
        /// <summary>ツヤを入れる前の材質。未適用なら currentMaterial と同じ。</summary>
        public Material originalMaterial;
        /// <summary>このツールが作った材質が入っている。</summary>
        public bool isApplied;
        internal RendererMaterialRecord record;
        public bool isSelected;
        public bool isHairCandidate;
        /// <summary>対象にできない理由。対象にできるなら null。</summary>
        public string unsupportedReason;

        public bool IsSupported => unsupportedReason == null;

        public string DisplayName =>
            $"{(renderer != null ? renderer.name : "Missing Renderer")}  [{submeshIndex}: {(originalMaterial != null ? originalMaterial.name : "Missing Material")}]";
    }

    /// <summary>アバターまたは髪のオブジェクトから、髪の材質を探す。</summary>
    public static class HairTargetDetector
    {
        // 髪とはっきり分かる名前
        private static readonly Regex StrongHair = new Regex(@"hair(?!pin|band|clip|tie|ring|comb|acc|ornament|_acc|_pin)|髪(?!飾り|留め)|kami|ヘア(?!ピン|バンド|アクセ)|bangs?|maegami|ushirogami|ahoge|アホ毛|エクステ|もみあげ|momiage|twintail|ponytail|ツインテ|ポニーテ|braid|plait|三つ編み", RegexOptions.IgnoreCase);
        // 髪の部位かもしれない名前。これだけでは髪と判断しない
        private static readonly Regex WeakHair = new Regex(@"front|back|side|tail|bun|bob|bang|前|後|横|おさげ", RegexOptions.IgnoreCase);
        private static readonly Regex NotHair = new Regex(@"face|body|skin|eye|mouth|teeth|tooth|tongue|brow(?!n)|lash|顔|肌|体|目|まつ毛|眉|口|歯|舌|cloth|wear|shoe|boots|衣装|服|shirt|dress|skirt|pants|jacket|outfit|シャツ|ドレス|スカート|パンツ", RegexOptions.IgnoreCase);
        private static readonly Regex NotHairMaterial = new Regex(@"metal|silver|gold|gem|jewel|pearl|ribbon|lace|pierc|acce|ornament|choker|bow|button|glass|chain|bandage|eyemask|金属|宝石|リボン|レース", RegexOptions.IgnoreCase);
        private static readonly Regex Skin = new Regex(@"face|body|skin|head_mesh|顔|肌|体", RegexOptions.IgnoreCase);
        private static readonly Regex Ornament = new Regex(@"ribbon|リボン|bow|lace|レース|choker|accessor|_acc_|acce|ornament|飾り|pin|clip|ピン|クリップ|flower|花|hat|帽|crown|tiara|halo|kanzashi|かんざし|earring|pierce|piercing|ピアス|イヤリング|耳飾り|eyemask|bandage|tangle", RegexOptions.IgnoreCase);
        // 角。大文字小文字を区別し、Thorn(とげ)や商品名の Horned は拾わない
        private static readonly Regex Horn = new Regex(@"Horn(?!ed)|(?<![A-Z])HORN(?!ED)|(?<![A-Za-z])horn(?!ed)|(?<![A-Za-z])([Tt]suno|[Aa]ntler)|ツノ|(?<![ぁ-ん])つの(?![ぁ-ん])|(?<![三四多直])角(?!度)");

        private static readonly string[] UnsupportedVariants = { "Lite", "Multi", "Fur", "Gem", "Refraction", "FakeShadow", "Overlay" };

        public static List<HairMaterialTarget> DetectTargets(GameObject root, bool includeAllRenderers = false)
        {
            var results = new List<HairMaterialTarget>();
            if (root == null) return results;

            var lookup = new HairGlossBackupStore.Lookup();
            Transform head = FindHead(root);
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                Mesh mesh = GetMesh(renderer);
                if (mesh == null) continue;
                Material[] materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length && i < mesh.subMeshCount; i++)
                {
                    if (materials[i] == null) continue;
                    var record = lookup.Resolve(materials[i], renderer, i, out bool applied);
                    Material original = applied ? record?.originalMaterial : materials[i];
                    results.Add(new HairMaterialTarget
                    {
                        renderer = renderer,
                        submeshIndex = i,
                        mesh = mesh,
                        currentMaterial = materials[i],
                        originalMaterial = original,
                        isApplied = applied,
                        record = record,
                        isHairCandidate = applied,
                        unsupportedReason = applied && record == null
                            ? "元の材質の候補が複数あるため、変更しません"
                            : GetUnsupportedReason(original)
                    });
                }
            }

            bool anyHair = results.Any(t => t.isApplied);
            foreach (IGrouping<Material, HairMaterialTarget> group in results.Where(t => t.originalMaterial != null).GroupBy(t => t.originalMaterial))
            {
                List<HairMaterialTarget> slots = group.ToList();
                bool hair = HairScore(group.Key, slots, head) >= 3 && !SharedWithSkin(slots);
                foreach (HairMaterialTarget t in slots)
                {
                    t.isHairCandidate = t.isApplied || (hair && !IsOrnament(t.renderer.name));
                    anyHair |= t.isHairCandidate;
                }
            }
            if (!anyHair)
            {
                // 髪のオブジェクトを直接指定したが、名前では分からない場合
                foreach (HairMaterialTarget t in results)
                {
                    var names = t.renderer.name + " " + GetMesh(t.renderer).name + " " + t.originalMaterial.name;
                    t.isHairCandidate = !IsOrnament(names) && !NotHair.IsMatch(names) &&
                        !NotHairMaterial.IsMatch(names) && !Skin.IsMatch(names);
                }
            }

            // 一度でも適用したことがあれば、その選択に合わせる
            bool anyApplied = results.Any(t => t.isApplied);
            foreach (HairMaterialTarget t in results)
            {
                t.isSelected = t.IsSupported && (anyApplied ? t.isApplied : t.isHairCandidate);
            }
            return includeAllRenderers ? results : results.Where(t => t.isHairCandidate).ToList();
        }

        /// <summary>髪の材質を使っていても、名前から飾りと分かるオブジェクトか。</summary>
        private static bool IsOrnament(string name) =>
            Ornament.IsMatch(name) || (Horn.IsMatch(name) && !StrongHair.IsMatch(name));

        private static string GetUnsupportedReason(Material m)
        {
            if (m == null) return "元の材質が見つかりません";
            if (m.shader == null || m.shader.name.IndexOf("lilToon", System.StringComparison.OrdinalIgnoreCase) < 0) return "lilToon ではありません";
            foreach (string variant in UnsupportedVariants)
            {
                if (m.shader.name.IndexOf(variant, System.StringComparison.OrdinalIgnoreCase) >= 0) return $"lilToon {variant} は対象外です";
            }
            if (!m.HasProperty("_MatCapBlendMask")) return "この lilToon は MatCap のマスクに対応していません";
            if (m.HasProperty("_MainTex_ScrollRotate") && m.GetVector("_MainTex_ScrollRotate").sqrMagnitude > 1e-10f) return "メインテクスチャが動く設定です";
            if (UnityEditor.AssetDatabase.GetAssetPath(m).Contains("/HairSheen_Generated/")) return "HairSheen のツヤが入っています。先に元へ戻してください";
            return null;
        }

        private static int HairScore(Material material, List<HairMaterialTarget> slots, Transform head)
        {
            var names = new List<string> { material.name };
            if (material.HasProperty("_MainTex") && material.GetTexture("_MainTex") != null) names.Add(material.GetTexture("_MainTex").name);
            int score = 0;
            if (names.Any(n => StrongHair.IsMatch(n))) score += 3;
            if (names.Any(n => (NotHair.IsMatch(n) || NotHairMaterial.IsMatch(n)) && !StrongHair.IsMatch(n))) score -= 5;

            int hair = 0, weak = 0, not = 0, onHead = 0;
            foreach (HairMaterialTarget t in slots)
            {
                string n = t.renderer.name + " " + GetMesh(t.renderer).name;
                bool ornament = IsOrnament(t.renderer.name);
                if (!ornament && StrongHair.IsMatch(n)) hair++;
                else if (!ornament && WeakHair.IsMatch(n)) weak++;
                if ((NotHair.IsMatch(n) || ornament) && !StrongHair.IsMatch(n)) not++;
                if (!ornament && MostlyHeadBones(t.renderer, head)) onHead++;
            }
            int total = slots.Count;
            if (hair * 2 >= total || (hair > 0 && (hair + weak) * 2 >= total)) score += 3;
            else if (hair > 0) score += 2;
            if (weak * 2 >= total) score += 1;
            if (onHead * 2 >= total) score += 2;
            if (not * 2 >= total) score -= 4;
            return score;
        }

        private static bool SharedWithSkin(List<HairMaterialTarget> slots) => slots.Any(t =>
        {
            Mesh mesh = GetMesh(t.renderer);
            string n = t.renderer.name + " " + mesh.name;
            return !StrongHair.IsMatch(n) && (Skin.IsMatch(n) || mesh.blendShapeCount > 25);
        });

        /// <summary>頂点の大半が、頭より先のボーンに付いているか。</summary>
        private static bool MostlyHeadBones(Renderer renderer, Transform head)
        {
            if (head == null) return false;
            if (!(renderer is SkinnedMeshRenderer smr)) return renderer.transform.IsChildOf(head);
            Transform[] bones = smr.bones;
            BoneWeight[] weights = smr.sharedMesh.boneWeights;
            int step = Mathf.Max(1, weights.Length / 400), hit = 0, all = 0;
            for (int i = 0; i < weights.Length; i += step)
            {
                int b = weights[i].boneIndex0;
                if (b < 0 || b >= bones.Length || bones[b] == null) continue;
                all++;
                if (bones[b].IsChildOf(head)) hit++;
            }
            return all > 0 && hit * 10 >= all * 8;
        }

        public static Transform FindHead(GameObject root)
        {
            Animator animator = root.GetComponentInParent<Animator>();
            if (animator == null) animator = root.GetComponentInChildren<Animator>();
            if (animator != null && animator.isHuman)
            {
                Transform bone = animator.GetBoneTransform(HumanBodyBones.Head);
                if (bone != null) return bone;
            }
            Transform best = null;
            int bestDepth = int.MaxValue;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                string n = t.name.ToLowerInvariant();
                if (n != "head" && !n.EndsWith("_head") && !n.EndsWith(".head")) continue;
                int depth = 0;
                for (Transform p = t.parent; p != null; p = p.parent) depth++;
                if (depth < bestDepth) { best = t; bestDepth = depth; }
            }
            return best;
        }

        public static Mesh GetMesh(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer smr) return smr.sharedMesh;
            if (!(renderer is MeshRenderer)) return null;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            return filter != null ? filter.sharedMesh : null;
        }
    }
}
