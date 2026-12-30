using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace HairGlossStudio.Editor
{
    /// <summary>1つの材質で、lilToon のどの枠を使うか。元の材質が使っている枠は上書きしない。</summary>
    public struct GlossPlan
    {
        /// <summary>輪を入れる枠。"_MatCap2nd" / "_MatCap" / "_Main2nd" / "_Main3rd"。空きがなければ null。</summary>
        public string ringSlot;
        /// <summary>輪の周りを濃くする枠。"_Main2nd" / "_Main3rd"。使わなければ null。</summary>
        public string shadeSlot;
        public float shadeAmount;
        internal HashSet<string> written;
    }

    /// <summary>ツヤの設定を lilToon の材質に書き込む。プレビューと適用で同じ処理を使う。</summary>
    public static class LilToonMaterialConfigurator
    {
        // ---------------------------------------------------------------- 計画

        public static GlossPlan ComputePlan(Material original, HairGlossSettings s, Color hair)
        {
            var plan = new GlossPlan();
            if (!s.enableAngelRing && !s.softGlow) return plan;

            var mainSlots = new List<string>();
            if (IsFree(original, "_UseMain2ndTex")) mainSlots.Add("_Main2nd");
            if (IsFree(original, "_UseMain3rdTex")) mainSlots.Add("_Main3rd");

            if (IsFree(original, "_UseMatCap2nd")) plan.ringSlot = "_MatCap2nd";
            else if (IsFree(original, "_UseMatCap")) plan.ringSlot = "_MatCap";
            else if (mainSlots.Count > 0)
            {
                plan.ringSlot = mainSlots[0];
                mainSlots.RemoveAt(0);
            }

            if (plan.ringSlot == null || !s.enableAngelRing || !s.deepenBrightHair || mainSlots.Count == 0) return plan;
            float amount = 0.60f * Ramp(0.55f, 0.80f, HairFlowAnalyzer.Luminance(hair)) * (s.finish == GlossFinish.Gloss ? 1f : 0.65f);
            if (amount >= 0.02f)
            {
                plan.shadeAmount = amount;
                plan.shadeSlot = mainSlots[0];
            }
            return plan;
        }

        /// <summary>
        /// 明るい髪で、正面の輪を後ろの何倍の光にするか。前髪は影に入りやすく、濃くする処理も弱めているため。
        /// </summary>
        public static float FrontLift(GlossPlan plan, Color hair)
        {
            if (plan.shadeSlot == null) return 1f;
            float lum = HairFlowAnalyzer.Luminance(hair);
            return Mathf.Lerp(1f, 1.8f, Ramp(0.60f, 0.84f, lum)) * Mathf.Lerp(1f, 3f, Ramp(0.84f, 0.95f, lum));
        }

        // ---------------------------------------------------------------- 書き込み

        /// <summary>target を original の写しにしてから、ツヤの設定を書き込む。</summary>
        public static GlossPlan Build(Material target, Material original, HairGlossSettings s, HairGlossTextures tex, Color hair)
        {
            CopyAll(target, original);
            GlossPlan plan = ComputePlan(original, s, hair);
            if (plan.ringSlot == null) return plan;

            float lum = HairFlowAnalyzer.Luminance(hair);
            bool shaded = plan.shadeSlot != null;

            // 真っ黒に近い髪は灰色の膜に、白に近い髪は白飛びになりやすいので、足す光を減らす
            float balance = Mathf.Lerp(1f, 0.60f, Ramp(0.30f, 0.85f, lum)) * Mathf.Lerp(0.66f, 1f, Ramp(0.11f, 0.17f, lum));
            if (shaded) balance *= Mathf.Lerp(1f, 0.25f, Ramp(0.84f, 0.95f, lum));

            Color gloss = ResolveGlossColor(s, hair);
            if (shaded) gloss = DeepenTint(gloss);
            float amount = (s.finish == GlossFinish.Gloss ? 0.714f : 0.462f) * s.intensity * balance;

            float lift = FrontLift(plan, hair);
            // 明るい髪ではスクリーン(白に近いほど増えにくい足し方)を使い、弱くなる分を補う
            if (shaded) lift /= 1f - 0.85f * Mathf.GammaToLinearSpace(Mathf.Clamp01(lum));
            int blend = shaded ? 2 : 1; // 1=加算 2=スクリーン

            plan.written = new HashSet<string>();
            var writer = new Writer(target, plan.written);
            if (plan.ringSlot.StartsWith("_MatCap"))
            {
                SetMatCap(writer, plan.ringSlot, ScaleLight(gloss * amount, lift), tex, blend, s.shadowMaskStrength);
            }
            else
            {
                SetMainLayer(writer, plan.ringSlot, ScaleLight(gloss * (amount * 0.9f), lift), tex.matCap, 4, tex.ringMask, blend, 2);
            }

            if (shaded)
            {
                Color tint = ShadeTint(hair, original);
                tint.a = Mathf.Clamp01(plan.shadeAmount * Mathf.Sqrt(s.intensity));
                SetMainLayer(writer, plan.shadeSlot, tint, null, 0, tex.shadeMask, 3, 0);
            }
            return plan;
        }

        public static void CopyAll(Material target, Material source)
        {
            if (target.shader != source.shader) target.shader = source.shader;
            target.CopyPropertiesFromMaterial(source);
            target.shaderKeywords = source.shaderKeywords;
            target.enableInstancing = source.enableInstancing;
            target.doubleSidedGI = source.doubleSidedGI;
            target.globalIlluminationFlags = source.globalIlluminationFlags;
            target.renderQueue = source.renderQueue;
        }

        private static void SetMatCap(Writer m, string p, Color color, HairGlossTextures tex, int blend, float shadowMask)
        {
            color.a = 1f;
            SetFloat(m, "_Use" + p.Substring(1), 1f);
            SetColor(m, p + "Color", color);
            SetTexture(m, p + "Tex", tex.matCap);
            SetTexture(m, p + "BlendMask", tex.ringMask);
            SetFloat(m, p + "MainStrength", 0.45f);
            SetVector(m, p + "BlendUV1", Vector4.zero); // 髪には2枚目の UV がないことが多く、混ぜると輪がずれる
            SetFloat(m, p + "ZRotCancel", 1f);
            SetFloat(m, p + "Perspective", 1f);
            SetFloat(m, p + "VRParallaxStrength", 0.25f);
            SetFloat(m, p + "Blend", 1f);
            SetFloat(m, p + "EnableLighting", 1f);
            SetFloat(m, p + "ShadowMask", shadowMask);
            SetFloat(m, p + "BackfaceMask", 1f);
            SetFloat(m, p + "Lod", 0f);
            SetFloat(m, p + "BlendMode", blend);
            SetFloat(m, p + "ApplyTransparency", 1f);
            SetFloat(m, p + "NormalStrength", 1f);
            SetFloat(m, p + "CustomNormal", 0f);
            SetFloat(m, p == "_MatCap" ? "_Anisotropy2MatCap" : "_Anisotropy2MatCap2nd", 0f);
        }

        /// <param name="uvMode">0 = 通常の UV、4 = MatCap。</param>
        /// <param name="blend">1 = 加算、2 = スクリーン、3 = 乗算。</param>
        /// <param name="cull">0 = 両面、2 = 裏面なし。</param>
        private static void SetMainLayer(Writer m, string p, Color color, Texture tex, int uvMode, Texture mask, int blend, int cull)
        {
            string layer = p.Substring("_Main".Length);
            if (uvMode == 4) color.a = 1f;
            SetFloat(m, "_UseMain" + layer + "Tex", 1f);
            SetColor(m, "_Color" + layer, color);
            SetTexture(m, p + "Tex", tex);
            SetFloat(m, p + "TexAngle", 0f);
            SetVector(m, p + "Tex_ScrollRotate", Vector4.zero);
            SetFloat(m, p + "Tex_UVMode", uvMode);
            SetFloat(m, p + "Tex_Cull", cull);
            foreach (string flag in new[] { "IsDecal", "IsLeftOnly", "IsRightOnly", "ShouldCopy", "ShouldFlipMirror", "ShouldFlipCopy", "IsMSDF" })
            {
                SetFloat(m, p + "Tex" + flag, 0f);
            }
            SetTexture(m, p + "BlendMask", mask);
            SetFloat(m, p + "TexBlendMode", blend);
            SetFloat(m, p + "TexAlphaMode", 0f);
            SetFloat(m, p + "EnableLighting", 1f);
            SetTexture(m, p + "DissolveMask", null);
            SetVector(m, p + "DissolveParams", Vector4.zero);
            SetVector(m, p + "DistanceFade", new Vector4(0.1f, 0.01f, 0f, 0f));
            SetFloat(m, "_AudioLink2Main" + layer, 0f);
        }

        // ---------------------------------------------------------------- 色

        private static Color ResolveGlossColor(HairGlossSettings s, Color hair)
        {
            if (!s.autoColor) return new Color(s.glossColor.r, s.glossColor.g, s.glossColor.b, 1f);
            Color.RGBToHSV(hair, out float h, out float sat, out float v);
            return Color.Lerp(Color.HSVToRGB(h, Mathf.Clamp01(sat * 0.45f), Mathf.Lerp(0.88f, 1f, v)), Color.white, 0.25f);
        }

        /// <summary>スクリーンで足すと帯が灰色に濁るので、明るさを保ったまま色味を濃くして打ち消す。</summary>
        private static Color DeepenTint(Color c)
        {
            float max = c.maxColorComponent;
            if (max < 1e-4f) return c;
            var d = new Color(Mathf.Pow(c.r / max, 2.5f) * max, Mathf.Pow(c.g / max, 2.5f) * max, Mathf.Pow(c.b / max, 2.5f) * max, c.a);
            float k = HairFlowAnalyzer.Luminance(c) / Mathf.Max(1e-4f, HairFlowAnalyzer.Luminance(d));
            return new Color(d.r * k, d.g * k, d.b * k, c.a);
        }

        /// <summary>輪の周りに掛ける色。髪と同じ色合いにする。色のない髪では、元の影の色合いを借りる。</summary>
        private static Color ShadeTint(Color hair, Material original)
        {
            Color.RGBToHSV(hair, out float h, out float sat, out _);
            if (sat < 0.04f && original.HasProperty("_ShadowColor"))
            {
                Color.RGBToHSV(original.GetColor("_ShadowColor"), out float sh, out float ss, out _);
                if (ss <= 0.02f) return new Color(0.88f, 0.88f, 0.88f, 1f);
                h = sh;
            }
            return Color.HSVToRGB(h, Mathf.Clamp(sat * 0.7f + 0.06f, 0.08f, 0.30f), 0.93f);
        }

        /// <summary>光の量を k 倍にする色。材質の色はガンマ、計算はリニアで行われる。</summary>
        private static Color ScaleLight(Color c, float k)
        {
            if (k <= 1.001f) return c;
            if (QualitySettings.activeColorSpace != ColorSpace.Linear) return new Color(c.r * k, c.g * k, c.b * k, c.a);
            return new Color(Scale(c.r, k), Scale(c.g, k), Scale(c.b, k), c.a);
        }

        private static float Scale(float v, float k) => Mathf.LinearToGammaSpace(Mathf.GammaToLinearSpace(v) * k);

        private static float Ramp(float from, float to, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, to, x));

        // ---------------------------------------------------------------- 手直しの引き継ぎ

        /// <summary>
        /// 前回の適用後にユーザーが手で変えた項目を fresh に引き継ぐ。ツールが書き込む項目は新しい設定を優先する。
        /// 戻り値は引き継いだ項目の数。
        /// </summary>
        public static int KeepManualEdits(Material fresh, Material original, Material current, Material baseline, ISet<string> written = null)
        {
            int kept = 0;
            if (current.shader != baseline.shader && fresh.shader != current.shader)
            {
                fresh.shader = current.shader;
                kept++;
            }

            Shader shader = fresh.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string p = shader.GetPropertyName(i);
                ShaderPropertyType type = shader.GetPropertyType(i);
                // 元の値と偶然一致しても、今回ツールが設定した項目を手直しで戻さない。
                if (written != null && written.Contains(p)) continue;
                if (!current.HasProperty(p) || !baseline.HasProperty(p) || !original.HasProperty(p)) continue;
                if (Same(current, baseline, p, type) || !Same(fresh, original, p, type) || Same(fresh, current, p, type)) continue;
                switch (type)
                {
                    case ShaderPropertyType.Color: fresh.SetColor(p, current.GetColor(p)); break;
                    case ShaderPropertyType.Vector: fresh.SetVector(p, current.GetVector(p)); break;
                    case ShaderPropertyType.Texture:
                        fresh.SetTexture(p, current.GetTexture(p));
                        fresh.SetTextureScale(p, current.GetTextureScale(p));
                        fresh.SetTextureOffset(p, current.GetTextureOffset(p));
                        break;
                    case ShaderPropertyType.Int: fresh.SetInteger(p, current.GetInteger(p)); break;
                    default: fresh.SetFloat(p, current.GetFloat(p)); break;
                }
                kept++;
            }

            if (current.renderQueue != baseline.renderQueue && current.renderQueue != fresh.renderQueue)
            {
                fresh.renderQueue = current.renderQueue;
                kept++;
            }
            if (!new HashSet<string>(current.shaderKeywords).SetEquals(baseline.shaderKeywords))
            {
                fresh.shaderKeywords = current.shaderKeywords;
            }
            return kept;
        }

        private static bool Same(Material a, Material b, string p, ShaderPropertyType type)
        {
            switch (type)
            {
                case ShaderPropertyType.Color: return a.GetColor(p) == b.GetColor(p);
                case ShaderPropertyType.Vector: return a.GetVector(p) == b.GetVector(p);
                case ShaderPropertyType.Texture:
                    return a.GetTexture(p) == b.GetTexture(p) && a.GetTextureScale(p) == b.GetTextureScale(p) && a.GetTextureOffset(p) == b.GetTextureOffset(p);
                case ShaderPropertyType.Int: return a.GetInteger(p) == b.GetInteger(p);
                default: return Mathf.Abs(a.GetFloat(p) - b.GetFloat(p)) < 1e-5f;
            }
        }

        // ---------------------------------------------------------------- 部品

        private static bool IsFree(Material m, string toggle) => m.HasProperty(toggle) && m.GetFloat(toggle) < 0.5f;

        private sealed class Writer
        {
            public readonly Material material;
            private readonly HashSet<string> written;

            public Writer(Material material, HashSet<string> written)
            {
                this.material = material;
                this.written = written;
            }

            public bool CanWrite(string property)
            {
                if (!material.HasProperty(property)) return false;
                written.Add(property);
                return true;
            }
        }

        private static void SetFloat(Writer m, string p, float v)
        {
            if (m.CanWrite(p)) m.material.SetFloat(p, v);
        }

        private static void SetColor(Writer m, string p, Color v)
        {
            if (m.CanWrite(p)) m.material.SetColor(p, v);
        }

        private static void SetVector(Writer m, string p, Vector4 v)
        {
            if (m.CanWrite(p)) m.material.SetVector(p, v);
        }

        private static void SetTexture(Writer m, string p, Texture v)
        {
            if (!m.CanWrite(p)) return;
            m.material.SetTexture(p, v);
            m.material.SetTextureScale(p, Vector2.one);
            m.material.SetTextureOffset(p, Vector2.zero);
        }
    }
}
