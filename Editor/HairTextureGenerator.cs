using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace HairGlossStudio.Editor
{
    /// <summary>ツヤ用の画像一式。プレビューではメモリ上、適用時は保存したアセット。</summary>
    public sealed class HairGlossTextures
    {
        /// <summary>輪の位置と形。髪に固定される。</summary>
        public Texture2D ringMask;
        /// <summary>明るい髪で、輪の周りを濃くする範囲。</summary>
        public Texture2D shadeMask;
        /// <summary>見る角度による強弱(MatCap)。すべての髪で同じ画像を使う。</summary>
        public Texture2D matCap;

        public void DestroyMasks()
        {
            if (ringMask != null) Object.DestroyImmediate(ringMask);
            if (shadeMask != null) Object.DestroyImmediate(shadeMask);
            ringMask = shadeMask = null;
        }
    }

    /// <summary>
    /// 輪のマスクと MatCap を作る。輪の高さ・太さ・毛束の明暗はマスクが決め、MatCap は視点によるゆるやかな強弱だけを受け持つ。
    /// </summary>
    public static class HairTextureGenerator
    {
        private const int MatCapSize = 512;

        // ---------------------------------------------------------------- 毛筋の模様

        /// <summary>
        /// 毛流れに沿ってノイズを伸ばした模様(0〜1、平均 0.5)。輪の縁を毛束に沿って崩すのに使う。
        /// </summary>
        public static float[] StrandPattern(HairAnalysis f, StrandRelief relief)
        {
            int size = f.size, n = size * size;
            float scale = size / 1024f;
            var rng = new System.Random(12345);
            var noise = new float[n];
            switch (relief)
            {
                case StrandRelief.Smooth:
                    AddNoise(noise, size, Mathf.Max(4f, 28f * scale), 1f, rng);
                    break;
                case StrandRelief.Fine:
                    AddNoise(noise, size, Mathf.Max(1f, 2.4f * scale), 0.9f, rng);
                    AddNoise(noise, size, Mathf.Max(2f, 7f * scale), 0.55f, rng);
                    break;
                default:
                    AddNoise(noise, size, Mathf.Max(2f, 8f * scale), 1f, rng);
                    AddNoise(noise, size, Mathf.Max(4f, 22f * scale), 0.55f, rng);
                    break;
            }

            int steps = Mathf.Max(8, Mathf.RoundToInt(30f * scale));
            var h = new float[n];
            double mean = 0, square = 0;
            int filled = 0;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int i = y * size + x;
                    if (!f.filled[i]) continue;
                    float sum = noise[i];
                    int count = 1;
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        float px = x + 0.5f, py = y + 0.5f;
                        Vector2 prev = f.flow[i] * sign;
                        int j = i;
                        for (int s = 0; s < steps; s++)
                        {
                            Vector2 d = f.flow[j];
                            if (Vector2.Dot(d, prev) < 0f) d = -d;
                            prev = d;
                            px += d.x;
                            py += d.y;
                            int cx = (int)px, cy = (int)py;
                            if (cx < 0 || cy < 0 || cx >= size || cy >= size) break;
                            j = cy * size + cx;
                            if (!f.filled[j]) break;
                            sum += noise[j];
                            count++;
                        }
                    }
                    h[i] = sum / count;
                    mean += h[i];
                    square += h[i] * h[i];
                    filled++;
                }
            }
            if (filled == 0) return h;

            mean /= filled;
            float std = (float)System.Math.Sqrt(System.Math.Max(1e-12, square / filled - mean * mean));
            for (int i = 0; i < n; i++)
            {
                h[i] = f.filled[i] ? Mathf.Clamp01(0.5f + (h[i] - (float)mean) / std * 0.22f) : 0.5f;
            }
            return h;
        }

        private static void AddNoise(float[] dst, int size, float cell, float gain, System.Random rng)
        {
            int gw = Mathf.CeilToInt(size / cell) + 2;
            var grid = new float[gw * gw];
            for (int i = 0; i < grid.Length; i++) grid[i] = (float)rng.NextDouble() - 0.5f;
            for (int y = 0; y < size; y++)
            {
                float fy = y / cell;
                int iy = (int)fy;
                float ty = fy - iy;
                ty = ty * ty * (3f - 2f * ty);
                for (int x = 0; x < size; x++)
                {
                    float fx = x / cell;
                    int ix = (int)fx;
                    float tx = fx - ix;
                    tx = tx * tx * (3f - 2f * tx);
                    float low = Mathf.Lerp(grid[iy * gw + ix], grid[iy * gw + ix + 1], tx);
                    float high = Mathf.Lerp(grid[(iy + 1) * gw + ix], grid[(iy + 1) * gw + ix + 1], tx);
                    dst[y * size + x] += Mathf.Lerp(low, high, ty) * gain;
                }
            }
        }

        // ---------------------------------------------------------------- 輪と、その周り

        /// <param name="frontLift">正面の輪を後ろの何倍の光にするか。材質の色を同じ倍率で明るくし、正面以外を割り戻す。</param>
        public static Color32[] RingMask(HairAnalysis f, float[] strand, HairGlossSettings s, float frontLift)
        {
            float[] values = MaskValues(f, strand, s, false);
            if (frontLift > 1.001f)
            {
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] *= Mathf.Lerp(1f / frontLift, 1f, Frontness(f.azimuth[i]));
                }
            }
            return ToGray(values);
        }

        public static Color32[] ShadeMask(HairAnalysis f, float[] strand, HairGlossSettings s) =>
            ToGray(MaskValues(f, strand, s, true));

        private static float[] MaskValues(HairAnalysis f, float[] strand, HairGlossSettings s, bool surround)
        {
            float jag = s.relief == StrandRelief.Smooth ? 0.5f : s.relief == StrandRelief.Fine ? 1.5f : 2.2f;
            float floor = s.relief == StrandRelief.Smooth ? 0.70f : s.relief == StrandRelief.Fine ? 0.45f : 0.30f;
            float fineShare = s.relief == StrandRelief.Fine ? 0.70f : 0.35f;
            float center = Mathf.Clamp(s.ringHeight, HairGlossSettings.MinRingHeight, HairGlossSettings.MaxRingHeight);
            float sigma = Mathf.Max(1f, s.ringWidth);

            var result = new float[f.polar.Length];
            float[] coarse = RandomTable(34, 4021), fine = RandomTable(96, 977);
            float[] shadeEdge = Spread(RandomTable(96, 6113)), shadeAmount = Spread(RandomTable(110, 5231)), shadeFine = Spread(RandomTable(250, 733));

            for (int i = 0; i < result.Length; i++)
            {
                float polar = f.polar[i];
                if (!f.filled[i] || polar >= HairAnalysis.OffHead) continue;

                // アホ毛やつむじの先は光らせない
                float crownFade = Ramp(6f, 18f, polar);
                // 肩に垂れた毛束と同じ画素を使っている所には描かない
                float keep = 1f - Ramp(0.15f, 0.40f, f.lowShare[i]);
                // 明暗は主に頭の向きで決める。UV の毛筋だけだと、毛束の境目で光が切れる
                float uvStrand = Mathf.Clamp((strand[i] - 0.5f) / 0.22f, -2.5f, 2.5f);
                float z = TuftVariation(f.azimuth[i], coarse, fine, fineShare) + uvStrand * 0.15f;
                float d = polar - center;

                float ring = 0f;
                if (s.enableAngelRing)
                {
                    float q = (d - Mathf.Clamp(z, -1.5f, 1.5f) * jag * 0.7f) / sigma;
                    ring = Mathf.Exp(-0.5f * q * q);
                }

                if (!surround)
                {
                    if (s.softGlow)
                    {
                        float q = d / (sigma * 2.3f);
                        ring += (s.enableAngelRing ? 0.10f : 0.45f) * Mathf.Exp(-0.5f * q * q) * (1f - ring);
                    }
                    result[i] = Mathf.Clamp01(ring * Mathf.Lerp(floor, 1f, Ramp(-1.3f, 1.0f, z)) * crownFade * keep);
                    continue;
                }

                // 輪の外側だけを濃くする。横一直線の影に見えないよう、毛束ごとに高さ・長さ・濃さを変え、毛先へ向けて消す
                float edge = Mathf.Clamp(TuftVariation(f.azimuth[i], shadeEdge, shadeFine, 0.40f) + uvStrand * 0.30f, -1.5f, 1.5f);
                float bundle = TuftVariation(f.azimuth[i], shadeAmount, shadeFine, 0.45f) + uvStrand * 0.50f;
                float start = sigma * (0.95f + 0.50f * edge);
                float depth = Mathf.Clamp01((d - start) / (sigma * 2.8f));
                float tuft = Ramp(-1.5f + 1.7f * depth, 0.7f + 1.1f * depth, bundle);
                float tail = Mathf.Max(0f, d - start) / (sigma * 1.6f);
                float below = Ramp(start - sigma, start + sigma * 0.6f, d) * Mathf.Exp(-0.5f * tail * tail) * (1f - Ramp(90f, 120f, polar));
                float up = (-d - sigma * 1.5f) / (sigma * 1.3f);
                float above = d < 0f ? 0.35f * Mathf.Exp(-0.5f * up * up) : 0f;
                // 前髪は短く、濃くするとツヤより暗さが目立つため弱める
                float amount = Mathf.Lerp(0.28f, 1f, tuft) * Mathf.Lerp(1f, 0.45f, Frontness(f.azimuth[i]));
                result[i] = Mathf.Clamp01((below + above) * amount * (1f - ring * 0.85f) * crownFade * keep);
            }
            return result;
        }

        private static float Ramp(float from, float to, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, to, x));

        /// <summary>正面の前髪で 1、横より後ろで 0。</summary>
        private static float Frontness(Vector2 azimuth) => Ramp(0.05f, 0.75f, azimuth.y);

        /// <summary>頭を真上から見た向きで決まる、毛束ごとの明暗(おおむね -1.5〜1.5)。</summary>
        private static float TuftVariation(Vector2 azimuth, float[] coarse, float[] fine, float fineShare)
        {
            if (azimuth.sqrMagnitude < 1e-8f) return 0f;
            float t = Mathf.Atan2(azimuth.x, azimuth.y) / (2f * Mathf.PI) + 0.5f;
            return (Cyclic(t, coarse) * (1f - fineShare) + Cyclic(t, fine) * fineShare) * 3f;
        }

        private static float Cyclic(float t, float[] table)
        {
            float x = t * table.Length;
            int i = Mathf.FloorToInt(x), n = table.Length;
            float k = x - i;
            k = k * k * (3f - 2f * k);
            return Mathf.Lerp(table[((i % n) + n) % n], table[(((i + 1) % n) + n) % n], k);
        }

        private static float[] RandomTable(int n, int seed)
        {
            var rng = new System.Random(seed);
            var t = new float[n];
            for (int i = 0; i < n; i++) t[i] = (float)rng.NextDouble() - 0.5f;
            return t;
        }

        /// <summary>濃い毛束が何本も固まって染みに見えるのを防ぐため、隣との偏りをならす。</summary>
        private static float[] Spread(float[] t)
        {
            int n = t.Length;
            var r = new float[n];
            for (int i = 0; i < n; i++) r[i] = (t[i] - 0.5f * (t[(i + n - 1) % n] + t[(i + 1) % n])) * 0.82f;
            return r;
        }

        private static Color32[] ToGray(float[] values)
        {
            var px = new Color32[values.Length];
            for (int i = 0; i < px.Length; i++)
            {
                byte v = (byte)Mathf.RoundToInt(Mathf.Clamp01(values[i]) * 255f);
                px[i] = new Color32(v, v, v, 255);
            }
            return px;
        }

        // ---------------------------------------------------------------- 画像の作成と保存

        public static Texture2D CreateMask(string name, int size, Color32[] pixels) =>
            CreateTexture(name, size, pixels, true, TextureWrapMode.Repeat);

        /// <summary>水平〜見下ろしではほぼ一定、見上げたときと輪郭付近では自然に消える光。</summary>
        public static Texture2D CreateMatCap()
        {
            const float low = 0.12f, high = 0.50f;
            var px = new Color32[MatCapSize * MatCapSize];
            for (int y = 0; y < MatCapSize; y++)
            {
                for (int x = 0; x < MatCapSize; x++)
                {
                    float u = (x + 0.5f) / MatCapSize * 2f - 1f, v = (y + 0.5f) / MatCapSize * 2f - 1f;
                    float q = v > high ? (v - high) / 0.24f : v < low ? (low - v) / 0.22f : 0f;
                    float edge = 1f - Ramp(0.78f, 0.98f, Mathf.Sqrt(u * u + v * v));
                    byte b = (byte)Mathf.RoundToInt(Mathf.Clamp01(Mathf.Exp(-0.5f * q * q) * edge) * 255f);
                    px[y * MatCapSize + x] = new Color32(b, b, b, 255);
                }
            }
            return CreateTexture("HairGlossMatCap", MatCapSize, px, false, TextureWrapMode.Clamp);
        }

        private static Texture2D CreateTexture(string name, int size, Color32[] pixels, bool linear, TextureWrapMode wrap)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, true, linear);
            try
            {
                t.name = name;
                t.wrapMode = wrap;
                t.anisoLevel = 2;
                t.hideFlags = HideFlags.HideAndDontSave;
                t.SetPixels32(pixels);
                t.Apply(true, false);
                return t;
            }
            catch
            {
                Object.DestroyImmediate(t);
                throw;
            }
        }

        /// <summary>PNG として保存(同名は上書き)し、読み込み設定を整える。</summary>
        public static Texture2D SaveTexture(Texture2D source, string assetPath, bool sRGB)
        {
            EnsureFolderExists(Path.GetDirectoryName(assetPath).Replace('\\', '/'));
            byte[] bytes = source.EncodeToPNG();
            if (!File.Exists(assetPath) || !File.ReadAllBytes(assetPath).SequenceEqual(bytes))
            {
                File.WriteAllBytes(assetPath, bytes);
            }
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            if (!(AssetImporter.GetAtPath(assetPath) is TextureImporter importer))
            {
                throw new IOException("テクスチャを読み込めませんでした: " + assetPath);
            }
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = sRGB;
            importer.alphaSource = TextureImporterAlphaSource.None;
            importer.wrapMode = source.wrapMode;
            importer.maxTextureSize = Mathf.Max(32, source.width);
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.mipmapEnabled = true;
            importer.streamingMipmaps = true; // VRChat のアバターでは、ミップマップのある画像に必要
            if (EditorUtility.IsDirty(importer)) importer.SaveAndReimport();
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            if (texture == null) throw new IOException("テクスチャを読み込めませんでした: " + assetPath);
            return texture;
        }

        public static void EnsureFolderExists(string assetFolderPath)
        {
            string path = assetFolderPath.Replace('\\', '/').TrimEnd('/');
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolderExists(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        public static string SanitizeFileName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Hair";
            foreach (char c in Path.GetInvalidFileNameChars()) raw = raw.Replace(c, '_');
            return raw.Trim().Replace(' ', '_');
        }
    }
}
