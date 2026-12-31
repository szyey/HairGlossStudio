using System.Collections.Generic;
using UnityEngine;

namespace HairGlossStudio.Editor
{
    /// <summary>髪の材質を使っているレンダラーのスロット。</summary>
    public struct HairSlot
    {
        public Renderer renderer;
        public int submeshIndex;
    }

    /// <summary>1つの材質について、立体の位置と毛流れを UV(テクスチャ上の位置)に写したもの。</summary>
    public sealed class HairAnalysis
    {
        /// <summary>頭から離れた部分を表す <see cref="polar"/> の値。</summary>
        public const float OffHead = 999f;
        /// <summary>これより下(頭の真上からの角度、度)は、肩や背中に垂れた毛束とみなす。</summary>
        public const float LowPolar = 100f;

        public int size;
        /// <summary>UV 上の「根元→毛先」の向き。</summary>
        public Vector2[] flow;
        /// <summary>頭の中心から見た、真上からの角度(度)。輪の高さを決める。</summary>
        public float[] polar;
        /// <summary>頭を真上から見た向き(x=右, y=前)。</summary>
        public Vector2[] azimuth;
        /// <summary>同じ画素を、頭の下に垂れた毛束がどれだけの面積で使っているか(0〜1)。</summary>
        public float[] lowShare;
        /// <summary>メッシュが実際に乗っている画素。</summary>
        public bool[] core;
        /// <summary>にじみ出しの後に値が入っている画素。</summary>
        public bool[] filled;
        public Color averageColor = Color.gray;
        /// <summary>メッシュを写せたか。false なら、この材質にはツヤを作れない。</summary>
        public bool hasCoverage;
    }

    /// <summary>
    /// 髪の立体の形から、輪の位置に使う「頭のどこか」と、輪の縁を崩すための毛流れを求める。
    /// 位置はすべてワールド座標で扱うので、メッシュ内部の上方向が Y でも Z でも結果は変わらない。
    /// </summary>
    public static class HairFlowAnalyzer
    {
        private sealed class MeshData
        {
            public Renderer renderer;
            public Mesh mesh;
            public Vector3[] pos;
            public Vector3[] nrm;
            public Vector2[] uv;
            public Vector3[] prior;
        }

        /// <summary>頭の位置と大きさ。選ばれた髪全体から1回だけ求める。</summary>
        public sealed class Context
        {
            public Transform head;
            public Vector3 up = Vector3.up;
            public Vector3 headCenter;
            public float headRadius = 0.1f;

            internal Vector3 crown;
            internal float hairSize = 0.3f;
            internal readonly List<Renderer> renderers = new List<Renderer>();
            private readonly Dictionary<Renderer, MeshData> meshes = new Dictionary<Renderer, MeshData>();
            private readonly Dictionary<Transform, Vector3?> boneDirs = new Dictionary<Transform, Vector3?>();

            private MeshData Raw(Renderer r)
            {
                if (!meshes.TryGetValue(r, out MeshData data))
                {
                    meshes[r] = data = BuildMeshData(r);
                }
                return data;
            }

            internal Vector3[] Positions(Renderer r) => Raw(r)?.pos;

            internal object GetMesh(Renderer r)
            {
                MeshData data = Raw(r);
                if (data != null && data.prior == null) ComputePriors(data, this);
                return data;
            }

            internal Vector3? BoneDir(Transform bone)
            {
                if (bone == null) return null;
                if (!boneDirs.TryGetValue(bone, out Vector3? dir))
                {
                    boneDirs[bone] = dir = ComputeBoneDir(bone, head);
                }
                return dir;
            }

            internal float Polar(Vector3 p)
            {
                Vector3 v = p - headCenter;
                float r = v.magnitude;
                if (r < 1e-6f) return 0f;
                if (r > headRadius * 1.8f) return HairAnalysis.OffHead;
                return Mathf.Acos(Mathf.Clamp(Vector3.Dot(v / r, up), -1f, 1f)) * Mathf.Rad2Deg;
            }

            internal Vector2 Azimuth(Vector3 p)
            {
                Vector3 fwd = Vector3.ProjectOnPlane(head != null ? head.forward : Vector3.forward, up);
                if (fwd.sqrMagnitude < 1e-6f) return Vector2.zero;
                fwd.Normalize();
                Vector3 v = p - headCenter;
                var a = new Vector2(Vector3.Dot(v, Vector3.Cross(up, fwd)), Vector3.Dot(v, fwd));
                return a.sqrMagnitude > 1e-12f ? a.normalized : Vector2.zero;
            }
        }

        // ---------------------------------------------------------------- 頭の位置

        public static Context CreateContext(Transform head, IEnumerable<Renderer> hairRenderers)
        {
            var ctx = new Context { head = head };
            // 首を少し傾けたポーズでも、輪が頭に合うようにする
            if (head != null && Vector3.Dot(head.up, Vector3.up) > 0.7f)
            {
                ctx.up = head.up.normalized;
            }

            var bounds = new Bounds();
            bool any = false;
            foreach (Renderer r in hairRenderers)
            {
                if (r == null) continue;
                Vector3[] positions = ctx.Positions(r);
                if (positions == null) continue;
                ctx.renderers.Add(r);
                foreach (Vector3 p in positions)
                {
                    if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                    else bounds.Encapsulate(p);
                }
            }
            if (!any) bounds = new Bounds(head != null ? head.position : Vector3.zero, Vector3.one * 0.3f);

            ctx.hairSize = Mathf.Max(0.05f, bounds.size.magnitude);
            EstimateHead(ctx, bounds);
            ctx.crown = ctx.headCenter + ctx.up * (ctx.headRadius * 0.92f);
            return ctx;
        }

        /// <summary>
        /// 頭を球とみなして中心と半径を決める。アホ毛に引っぱられないよう、高さの上位 2% を頭頂とみなす。
        /// </summary>
        private static void EstimateHead(Context ctx, Bounds bounds)
        {
            Vector3 up = ctx.up;
            Transform head = ctx.head;

            // 髪型の切替用に隠してあるメッシュより、表示中のメッシュを優先する
            var samples = new List<Vector3>();
            foreach (Renderer r in ctx.renderers)
            {
                if (r.gameObject.activeInHierarchy && r.enabled) samples.AddRange(ctx.Positions(r));
            }
            if (samples.Count == 0)
            {
                foreach (Renderer r in ctx.renderers) samples.AddRange(ctx.Positions(r));
            }
            if (samples.Count == 0)
            {
                ctx.headCenter = bounds.center;
                ctx.headRadius = Mathf.Max(0.02f, bounds.extents.magnitude * 0.5f);
                return;
            }

            var heights = new List<float>(samples.Count);
            foreach (Vector3 p in samples) heights.Add(Vector3.Dot(p, up));
            heights.Sort();
            float top = heights[Mathf.Clamp(Mathf.RoundToInt(heights.Count * 0.98f), 0, heights.Count - 1)];
            float headHeight = Vector3.Dot(head != null ? head.position : bounds.center, up);

            // 髪だけのプレハブでは Head が足元などに置かれていることがある。髪の形とかけ離れた値なら使わない
            float shape = RadiusFromShape(samples, ctx.hairSize, up, top);
            float byHead = (top - headHeight) * 0.5f;
            bool useHead = head != null && (shape <= 0f || (byHead > shape * 0.4f && byHead < shape * 3f));
            float radius = useHead ? byHead
                : shape > 0f ? shape * 1.3f
                : Mathf.Min(bounds.size.x, bounds.size.z) * 0.45f;
            radius = Mathf.Max(0.02f, radius);

            Vector3 lateralSum = Vector3.zero;
            int count = 0;
            foreach (Vector3 p in samples)
            {
                float h = Vector3.Dot(p, up);
                if (h < top - radius * 0.6f || h > top) continue;
                lateralSum += p - up * h;
                count++;
            }
            Vector3 basePos = head != null ? head.position : bounds.center;
            Vector3 lateral = count > 0 ? lateralSum / count : basePos - up * Vector3.Dot(basePos, up);

            // 髪の外側の面に半径を合わせる
            float initial = radius;
            var dist = new List<float>();
            for (int it = 0; it < 4; it++)
            {
                dist.Clear();
                Vector3 center = lateral + up * (top - radius);
                foreach (Vector3 p in samples)
                {
                    Vector3 v = p - center;
                    float h = Vector3.Dot(v, up);
                    if (h < 0f) continue;
                    if ((v - up * h).sqrMagnitude > radius * radius * 2.56f) continue;
                    dist.Add(v.magnitude);
                }
                if (dist.Count < 16) break;
                dist.Sort();
                float next = dist[Mathf.Clamp(Mathf.RoundToInt(dist.Count * 0.75f), 0, dist.Count - 1)];
                radius = Mathf.Clamp(next, initial * 0.7f, initial * 1.6f);
            }
            ctx.headCenter = lateral + up * (top - radius);
            ctx.headRadius = radius;
        }

        /// <summary>頭頂付近の髪の広がりだけから、頭の半径の目安を求める。求められなければ 0。</summary>
        private static float RadiusFromShape(List<Vector3> points, float hairSize, Vector3 up, float top)
        {
            float radius = hairSize * 0.03f;
            bool found = false;
            var lateral = new List<Vector3>();
            var dist = new List<float>();
            for (int it = 0; it < 16; it++)
            {
                lateral.Clear();
                dist.Clear();
                Vector3 sum = Vector3.zero;
                foreach (Vector3 p in points)
                {
                    float h = Vector3.Dot(p, up);
                    if (h > top || h < top - radius) continue;
                    Vector3 l = p - up * h;
                    lateral.Add(l);
                    sum += l;
                }
                if (lateral.Count < 16) { radius *= 1.3f; continue; }
                Vector3 center = sum / lateral.Count;
                foreach (Vector3 l in lateral) dist.Add((l - center).magnitude);
                dist.Sort();
                radius = dist[Mathf.RoundToInt((dist.Count - 1) * 0.75f)];
                found = true;
            }
            return found ? radius : 0f;
        }

        // ---------------------------------------------------------------- メッシュと毛流れ

        private static MeshData BuildMeshData(Renderer r)
        {
            Mesh source;
            Vector3[] pos, nrm;
            if (r is SkinnedMeshRenderer smr)
            {
                source = smr.sharedMesh;
                if (source == null) return null;
                var baked = new Mesh();
                try
                {
                    // BakeMesh(false) の頂点には拡大率がすでに入っているので、位置と回転だけをかける
                    smr.BakeMesh(baked, false);
                    pos = baked.vertices;
                    nrm = baked.normals;
                }
                finally
                {
                    Object.DestroyImmediate(baked);
                }
                Matrix4x4 m = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                for (int i = 0; i < pos.Length; i++) pos[i] = m.MultiplyPoint3x4(pos[i]);
                for (int i = 0; i < nrm.Length; i++) nrm[i] = m.MultiplyVector(nrm[i]).normalized;
            }
            else
            {
                MeshFilter filter = r.GetComponent<MeshFilter>();
                source = filter != null ? filter.sharedMesh : null;
                if (source == null) return null;
                Matrix4x4 m = r.transform.localToWorldMatrix;
                Matrix4x4 normalMatrix = m.inverse.transpose;
                pos = source.vertices;
                nrm = source.normals;
                for (int i = 0; i < pos.Length; i++) pos[i] = m.MultiplyPoint3x4(pos[i]);
                for (int i = 0; i < nrm.Length; i++) nrm[i] = normalMatrix.MultiplyVector(nrm[i]).normalized;
            }
            if (nrm.Length != pos.Length) nrm = new Vector3[pos.Length];
            return new MeshData { renderer = r, mesh = source, pos = pos, nrm = nrm, uv = source.uv };
        }

        private static bool IsHairBone(Transform bone, Transform head)
        {
            if (head != null) return bone != head && bone.IsChildOf(head);
            for (Transform t = bone; t != null; t = t.parent)
            {
                string n = t.name.ToLowerInvariant();
                if (n.Contains("hair") || n.Contains("kami") || n.Contains("髪")) return true;
            }
            return false;
        }

        /// <summary>髪ボーンの「根元→先」の向き。枝分かれなどで決まらなければ null。</summary>
        private static Vector3? ComputeBoneDir(Transform bone, Transform head)
        {
            if (!IsHairBone(bone, head) || bone.childCount > 2) return null;
            if (bone.childCount == 0)
            {
                if (bone.parent == null) return null;
                Vector3 e = bone.position - bone.parent.position;
                return e.sqrMagnitude < 1e-8f ? (Vector3?)null : e.normalized;
            }
            Vector3 sum = Vector3.zero;
            int n = 0;
            for (int i = 0; i < bone.childCount; i++)
            {
                Vector3 d = bone.GetChild(i).position - bone.position;
                if (d.sqrMagnitude < 1e-8f) continue;
                sum += d.normalized;
                n++;
            }
            if (n == 0) return null;
            sum /= n;
            return sum.magnitude < 0.5f ? (Vector3?)null : sum.normalized;
        }

        private static Vector3 OnPlane(Vector3 v, Vector3 n) => v - n * Vector3.Dot(v, n);

        /// <summary>頂点ごとの仮の毛流れ。髪ボーンの並びと、頭頂から外へ流れる向きを混ぜる。</summary>
        private static void ComputePriors(MeshData data, Context ctx)
        {
            int n = data.pos.Length;
            data.prior = new Vector3[n];
            BoneWeight[] weights = null;
            Transform[] bones = null;
            if (data.renderer is SkinnedMeshRenderer smr)
            {
                bones = smr.bones;
                weights = data.mesh.boneWeights;
                if (weights.Length != n) weights = null;
            }

            for (int i = 0; i < n; i++)
            {
                Vector3 normal = data.nrm[i];
                Vector3 down = OnPlane(-ctx.up, normal);
                Vector3 outward = OnPlane(data.pos[i] - ctx.crown, normal);
                Vector3 fromCrown;
                if (outward.sqrMagnitude < 1e-10f)
                {
                    fromCrown = down.sqrMagnitude > 1e-10f ? down.normalized : Vector3.zero;
                }
                else
                {
                    Vector3 d0 = outward.normalized + down * 0.35f;
                    fromCrown = d0.sqrMagnitude > 1e-10f ? d0.normalized : outward.normalized;
                }

                Vector3 sum = Vector3.zero;
                float hairWeight = 0f;
                if (weights != null)
                {
                    BoneWeight w = weights[i];
                    AddBone(bones, w.boneIndex0, w.weight0, ctx, ref sum, ref hairWeight);
                    AddBone(bones, w.boneIndex1, w.weight1, ctx, ref sum, ref hairWeight);
                    AddBone(bones, w.boneIndex2, w.weight2, ctx, ref sum, ref hairWeight);
                    AddBone(bones, w.boneIndex3, w.weight3, ctx, ref sum, ref hairWeight);
                }
                Vector3 d = OnPlane(sum + fromCrown * Mathf.Clamp01(1f - hairWeight), normal);
                data.prior[i] = d.sqrMagnitude > 1e-10f ? d.normalized : fromCrown;
            }
        }

        private static void AddBone(Transform[] bones, int index, float weight, Context ctx, ref Vector3 sum, ref float hairWeight)
        {
            if (weight <= 0f || bones == null || index < 0 || index >= bones.Length) return;
            Vector3? d = ctx.BoneDir(bones[index]);
            if (d == null) return;
            sum += d.Value * weight;
            hairWeight += weight;
        }

        private static int Find(int[] parent, int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }

        /// <summary>面でつながった頂点ごとに、毛束の番号(1 から)を振る。</summary>
        private static int[] Pieces(int[] tris, int vertexCount, ref int count)
        {
            var parent = new int[vertexCount];
            for (int i = 0; i < vertexCount; i++) parent[i] = i;
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                parent[Find(parent, tris[t])] = Find(parent, tris[t + 1]);
                parent[Find(parent, tris[t + 1])] = Find(parent, tris[t + 2]);
            }
            var id = new int[vertexCount];
            foreach (int v in tris)
            {
                int r = Find(parent, v);
                if (id[r] == 0) id[r] = ++count;
                id[v] = id[r];
            }
            return id;
        }

        /// <summary>
        /// 三角形ごとの UV 上の毛流れ。毛束全体の向きがそろっているほど、毛束の主な軸に寄せる。
        /// </summary>
        private static Vector2[] SolveUvFlow(MeshData data, int[] tris, Vector2[] uv, int[] piece)
        {
            int nt = tris.Length / 3;
            var flow = new Vector2[nt];
            var ok = new bool[nt];
            var sums = new Dictionary<int, Vector3>(); // (cos2θ, sin2θ, 面積)
            for (int t = 0; t < nt; t++)
            {
                int i0 = tris[t * 3], i1 = tris[t * 3 + 1], i2 = tris[t * 3 + 2];
                Vector3 e1 = data.pos[i1] - data.pos[i0], e2 = data.pos[i2] - data.pos[i0];
                Vector2 d1 = uv[i1] - uv[i0], d2 = uv[i2] - uv[i0];
                float r = d1.x * d2.y - d2.x * d1.y;
                float area = Vector3.Cross(e1, e2).magnitude * 0.5f;
                if (Mathf.Abs(r) < 1e-12f || area < 1e-14f) continue;
                Vector3 pu = (e1 * d2.y - e2 * d1.y) / r;
                Vector3 pv = (e2 * d1.x - e1 * d2.x) / r;
                Vector3 prior = data.prior[i0] + data.prior[i1] + data.prior[i2];
                if (prior.sqrMagnitude < 1e-12f) continue;
                prior.Normalize();

                // prior ≈ a*pu + b*pv を最小二乗で解く
                float g11 = Vector3.Dot(pu, pu), g12 = Vector3.Dot(pu, pv), g22 = Vector3.Dot(pv, pv);
                float r1 = Vector3.Dot(pu, prior), r2 = Vector3.Dot(pv, prior);
                float det = g11 * g22 - g12 * g12;
                if (Mathf.Abs(det) < 1e-20f) continue;
                var ab = new Vector2((r1 * g22 - r2 * g12) / det, (r2 * g11 - r1 * g12) / det);
                if (ab.sqrMagnitude < 1e-20f) continue;
                ab.Normalize();
                flow[t] = ab;
                ok[t] = true;

                float angle = Mathf.Atan2(ab.y, ab.x) * 2f;
                sums.TryGetValue(piece[i0], out Vector3 s);
                sums[piece[i0]] = s + new Vector3(Mathf.Cos(angle) * area, Mathf.Sin(angle) * area, area);
            }

            for (int t = 0; t < nt; t++)
            {
                if (!ok[t]) { flow[t] = new Vector2(0f, -1f); continue; }
                Vector3 s = sums[piece[tris[t * 3]]];
                if (s.z <= 0f) continue;
                Vector2 m = new Vector2(s.x, s.y) / s.z;
                float k = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 0.85f, m.magnitude));
                if (k <= 0f) continue;
                float th = Mathf.Atan2(m.y, m.x) * 0.5f;
                var axis = new Vector2(Mathf.Cos(th), Mathf.Sin(th));
                if (Vector2.Dot(axis, flow[t]) < 0f) axis = -axis;
                Vector2 mixed = Vector2.Lerp(flow[t], axis, k);
                flow[t] = mixed.sqrMagnitude < 1e-12f ? axis : mixed.normalized;
            }
            return flow;
        }

        // ---------------------------------------------------------------- UV へ写す

        private sealed class Accumulator
        {
            public int size;
            public Vector2[] flow, azimuth;
            public float[] polar, headArea, lowArea;
            public int[] count, headPiece;

            public Accumulator(int size)
            {
                this.size = size;
                int n = size * size;
                flow = new Vector2[n];
                azimuth = new Vector2[n];
                polar = new float[n];
                for (int i = 0; i < n; i++) polar[i] = HairAnalysis.OffHead;
                headArea = new float[n];
                lowArea = new float[n];
                count = new int[n];
                headPiece = new int[n];
            }
        }

        public static HairAnalysis Analyze(Context ctx, Material material, IList<HairSlot> slots, int size)
        {
            var acc = new Accumulator(size);
            int pieceCount = 0;
            Vector2 scale = Vector2.one, offset = Vector2.zero;
            if (material.HasProperty("_MainTex"))
            {
                scale = material.GetTextureScale("_MainTex");
                offset = material.GetTextureOffset("_MainTex");
            }

            foreach (HairSlot slot in slots)
            {
                if (slot.renderer == null) continue;
                var data = (MeshData)ctx.GetMesh(slot.renderer);
                if (data == null || data.uv.Length != data.pos.Length || slot.submeshIndex >= data.mesh.subMeshCount) continue;
                int[] tris = data.mesh.GetTriangles(slot.submeshIndex);
                var uv = new Vector2[data.uv.Length];
                for (int i = 0; i < uv.Length; i++) uv[i] = Vector2.Scale(data.uv[i], scale) + offset;

                int[] piece = Pieces(tris, data.pos.Length, ref pieceCount);
                Vector2[] flow = SolveUvFlow(data, tris, uv, piece);
                var polar = new float[data.pos.Length];
                var azimuth = new Vector2[data.pos.Length];
                foreach (int v in tris)
                {
                    polar[v] = ctx.Polar(data.pos[v]);
                    azimuth[v] = ctx.Azimuth(data.pos[v]);
                }

                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                    float uvArea = Mathf.Abs((uv[i1].x - uv[i0].x) * (uv[i2].y - uv[i0].y) - (uv[i2].x - uv[i0].x) * (uv[i1].y - uv[i0].y));
                    float density = uvArea > 1e-12f
                        ? Vector3.Cross(data.pos[i1] - data.pos[i0], data.pos[i2] - data.pos[i0]).magnitude / uvArea
                        : 0f;
                    Rasterize(acc, uv[i0], uv[i1], uv[i2], flow[t / 3], polar[i0], polar[i1], polar[i2],
                        azimuth[i0], azimuth[i1], azimuth[i2], density, piece[i0]);
                }
            }

            int texels = size * size;
            var result = new HairAnalysis
            {
                size = size,
                flow = acc.flow,
                polar = acc.polar,
                azimuth = acc.azimuth,
                core = new bool[texels],
                filled = new bool[texels]
            };
            for (int i = 0; i < texels; i++)
            {
                if (acc.count[i] == 0) continue;
                Vector2 d = result.flow[i];
                result.flow[i] = d.sqrMagnitude > 1e-12f ? d.normalized : new Vector2(0f, -1f);
                result.core[i] = result.filled[i] = true;
                result.hasCoverage = true;
            }
            if (!result.hasCoverage) return result;

            Dilate(result, Mathf.Max(4, size / 64));
            result.lowShare = LowShare(result, acc, pieceCount, Mathf.Max(2, size / 128));
            result.averageColor = AverageMainColor(material, result);
            return result;
        }

        private static void Rasterize(Accumulator acc, Vector2 a, Vector2 b, Vector2 c, Vector2 flow,
            float pa, float pb, float pc, Vector2 za, Vector2 zb, Vector2 zc, float density, int piece)
        {
            int size = acc.size;
            Vector2 min = Vector2.Min(a, Vector2.Min(b, c));
            var shift = new Vector2(Mathf.Floor(min.x), Mathf.Floor(min.y));
            Vector2 half = Vector2.one * 0.5f;
            a = (a - shift) * size - half;
            b = (b - shift) * size - half;
            c = (c - shift) * size - half;
            float area = (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
            if (Mathf.Abs(area) < 1e-8f) return;
            int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)));
            int x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)));
            int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)));
            int y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)));
            if (x1 - x0 > size * 2 || y1 - y0 > size * 2) return;

            float inv = 1f / area;
            float eps = -0.5f * Mathf.Min(1f, 2f / Mathf.Sqrt(Mathf.Abs(area)));
            bool offHead = pa >= HairAnalysis.OffHead || pb >= HairAnalysis.OffHead || pc >= HairAnalysis.OffHead;
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    float w0 = ((b.x - x) * (c.y - y) - (c.x - x) * (b.y - y)) * inv;
                    float w1 = ((c.x - x) * (a.y - y) - (a.x - x) * (c.y - y)) * inv;
                    float w2 = 1f - w0 - w1;
                    if (w0 < eps || w1 < eps || w2 < eps) continue;
                    int i = (((y % size) + size) % size) * size + ((x % size) + size) % size;

                    acc.flow[i] += acc.count[i] > 0 && Vector2.Dot(acc.flow[i], flow) < 0f ? -flow : flow;
                    acc.count[i]++;

                    float polar = offHead ? HairAnalysis.OffHead : pa * w0 + pb * w1 + pc * w2;
                    if (polar > HairAnalysis.LowPolar) acc.lowArea[i] += density;
                    else acc.headArea[i] += density;

                    // UV が重なる所では、頭頂に近い側の高さを使う。平均すると、どちらの毛束にも合わず輪が欠ける
                    if (polar < acc.polar[i])
                    {
                        acc.polar[i] = polar;
                        acc.azimuth[i] = za * w0 + zb * w1 + zc * w2;
                        acc.headPiece[i] = piece;
                    }
                }
            }
        }

        /// <summary>
        /// 頭の下に垂れた毛束が使っている面積の割合。大きい所に輪を描くと、肩の毛束にも同じ輪が出てしまう。
        /// 大きな面のごく一部だけが共有されている場合は消さない(後頭部に穴が開いて見えるため)。
        /// </summary>
        private static float[] LowShare(HairAnalysis f, Accumulator acc, int pieceCount, int radius)
        {
            var ringArea = new float[pieceCount + 1];
            var sharedArea = new float[pieceCount + 1];
            for (int i = 0; i < acc.headPiece.Length; i++)
            {
                int p = acc.headPiece[i];
                if (p == 0 || f.polar[i] < 35f || f.polar[i] > 80f) continue;
                ringArea[p] += acc.headArea[i];
                if (acc.lowArea[i] > 0f) sharedArea[p] += acc.headArea[i];
            }
            var erase = new float[pieceCount + 1];
            for (int p = 1; p <= pieceCount; p++)
            {
                erase[p] = ringArea[p] > 0f
                    ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.20f, 0.35f, sharedArea[p] / ringArea[p]))
                    : 1f;
            }

            // 輪が途中でぷつりと切れないよう、まわりとならす
            int size = f.size, w = size + 1;
            var sum = new double[w * w];
            var num = new int[w * w];
            for (int y = 0; y < size; y++)
            {
                double rowSum = 0;
                int rowCount = 0;
                for (int x = 0; x < size; x++)
                {
                    int i = y * size + x;
                    float all = acc.headArea[i] + acc.lowArea[i];
                    if (all > 0f)
                    {
                        rowSum += acc.lowArea[i] / all * (acc.headPiece[i] > 0 ? erase[acc.headPiece[i]] : 1f);
                        rowCount++;
                    }
                    sum[(y + 1) * w + x + 1] = sum[y * w + x + 1] + rowSum;
                    num[(y + 1) * w + x + 1] = num[y * w + x + 1] + rowCount;
                }
            }
            var share = new float[size * size];
            for (int y = 0; y < size; y++)
            {
                int ya = Mathf.Max(0, y - radius), yb = Mathf.Min(size, y + radius + 1);
                for (int x = 0; x < size; x++)
                {
                    int i = y * size + x;
                    if (!f.filled[i]) continue;
                    int xa = Mathf.Max(0, x - radius), xb = Mathf.Min(size, x + radius + 1);
                    int n = num[yb * w + xb] - num[ya * w + xb] - num[yb * w + xa] + num[ya * w + xa];
                    if (n == 0) continue;
                    share[i] = (float)((sum[yb * w + xb] - sum[ya * w + xb] - sum[yb * w + xa] + sum[ya * w + xa]) / n);
                }
            }
            return share;
        }

        /// <summary>毛束の外側へ値をにじませ、縮小表示や補間で継ぎ目が出ないようにする。</summary>
        private static void Dilate(HairAnalysis f, int iterations)
        {
            int size = f.size;
            var index = new List<int>();
            var flows = new List<Vector2>();
            var polars = new List<float>();
            var azimuths = new List<Vector2>();
            for (int it = 0; it < iterations; it++)
            {
                index.Clear(); flows.Clear(); polars.Clear(); azimuths.Clear();
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        int i = y * size + x;
                        if (f.filled[i]) continue;
                        Vector2 flow = Vector2.zero, azimuth = Vector2.zero;
                        float polar = 0f;
                        int n = 0, onHead = 0;
                        for (int yy = Mathf.Max(0, y - 1); yy <= Mathf.Min(size - 1, y + 1); yy++)
                        {
                            for (int xx = Mathf.Max(0, x - 1); xx <= Mathf.Min(size - 1, x + 1); xx++)
                            {
                                int j = yy * size + xx;
                                if (!f.filled[j]) continue;
                                flow += n > 0 && Vector2.Dot(f.flow[j], flow) < 0f ? -f.flow[j] : f.flow[j];
                                if (f.polar[j] < HairAnalysis.OffHead)
                                {
                                    polar += f.polar[j];
                                    azimuth += f.azimuth[j];
                                    onHead++;
                                }
                                n++;
                            }
                        }
                        if (n == 0) continue;
                        index.Add(i);
                        flows.Add(flow.sqrMagnitude > 1e-12f ? flow.normalized : new Vector2(0f, -1f));
                        polars.Add(onHead > 0 ? polar / onHead : HairAnalysis.OffHead);
                        azimuths.Add(azimuth.normalized);
                    }
                }
                if (index.Count == 0) break;
                for (int k = 0; k < index.Count; k++)
                {
                    f.flow[index[k]] = flows[k];
                    f.polar[index[k]] = polars[k];
                    f.azimuth[index[k]] = azimuths[k];
                    f.filled[index[k]] = true;
                }
            }
        }

        // ---------------------------------------------------------------- 髪の平均色

        public static float Luminance(Color c) => c.r * 0.299f + c.g * 0.587f + c.b * 0.114f;

        private static Color AverageMainColor(Material material, HairAnalysis f)
        {
            Color tint = material.HasProperty("_Color") ? material.GetColor("_Color") : Color.white;
            Texture tex = material.HasProperty("_MainTex") ? material.GetTexture("_MainTex") : null;
            if (tex == null) return tint;

            const int s = 128;
            Color[] px;
            RenderTexture rt = RenderTexture.GetTemporary(s, s, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture prev = RenderTexture.active;
            Texture2D read = null;
            try
            {
                read = new Texture2D(s, s, TextureFormat.RGBA32, false, false);
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                read.ReadPixels(new Rect(0, 0, s, s), 0, 0);
                read.Apply();
                px = read.GetPixels();
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                if (read != null) Object.DestroyImmediate(read);
            }

            // 黒髪に白い余白や飾りの色が混ざると、平均が実際より明るくなる。かけ離れて明るい画素は数えない
            var used = new List<Color>();
            var lums = new List<float>();
            for (int y = 0; y < s; y++)
            {
                for (int x = 0; x < s; x++)
                {
                    if (!f.core[y * f.size / s * f.size + x * f.size / s]) continue;
                    Color c = px[y * s + x];
                    used.Add(c);
                    if (c.a > 0.5f) lums.Add(Luminance(c));
                }
            }
            lums.Sort();
            float limit = lums.Count > 0 && lums[lums.Count / 2] < 0.20f ? lums[lums.Count / 2] + 0.15f : 2f;

            double r = 0, g = 0, b = 0, w = 0;
            foreach (Color c in used)
            {
                if (Luminance(c) > limit) continue;
                r += c.r * c.a; g += c.g * c.a; b += c.b * c.a; w += c.a;
            }
            if (w < 1e-6) return tint;
            return new Color((float)(r / w) * tint.r, (float)(g / w) * tint.g, (float)(b / w) * tint.b, 1f);
        }
    }
}
