using System;
using UnityEngine;

namespace HairGlossStudio.Editor
{
    public enum GlossIntensityPreset { Weak, Medium, Strong, Custom }
    public enum GlossFinish { Gloss, Matte }
    public enum GlossWidthPreset { Thin, Normal, Wide, Custom }

    /// <summary>輪の縁の崩れ方。</summary>
    public enum StrandRelief { Smooth, Clumpy, Fine }

    /// <summary>ツヤの設定。初期値は、髪に自然になじむ強さにしてある。</summary>
    [Serializable]
    public class HairGlossSettings
    {
        public const float DefaultRingHeight = 57f;
        public const float MinRingHeight = 25f;
        public const float MaxRingHeight = 75f;
        public const string DefaultOutputFolder = "Assets/HairGlossStudio_Generated";

        public GlossIntensityPreset intensityPreset = GlossIntensityPreset.Medium;
        [Range(0f, 2f)] public float intensity = 1f;

        public GlossFinish finish = GlossFinish.Gloss;

        public GlossWidthPreset widthPreset = GlossWidthPreset.Normal;
        /// <summary>輪の太さ(頭の中心から見た角度、度)。</summary>
        [Range(4f, 16f)] public float ringWidth = 8.5f;

        public StrandRelief relief = StrandRelief.Clumpy;

        public bool enableAngelRing = true;
        /// <summary>輪の周りに、ごく弱い光を足す。</summary>
        public bool softGlow = true;
        /// <summary>輪の中心の位置(頭の真上からの角度、度)。大きいほど下。</summary>
        [Range(MinRingHeight, MaxRingHeight)] public float ringHeight = DefaultRingHeight;

        /// <summary>髪の色から自動でツヤの色を決める。</summary>
        public bool autoColor = true;
        public Color glossColor = Color.white;

        /// <summary>明るい髪では、光を足す代わりに輪の周りを同じ色合いで少し濃くする。</summary>
        public bool deepenBrightHair = true;

        /// <summary>影の部分でツヤを弱める量。</summary>
        [Range(0f, 1f)] public float shadowMaskStrength = 0.55f;

        public int textureResolution = 1024;
        public string outputFolder = DefaultOutputFolder;

        public void ApplyIntensityPreset(GlossIntensityPreset preset)
        {
            intensityPreset = preset;
            switch (preset)
            {
                case GlossIntensityPreset.Weak: intensity = 0.55f; break;
                case GlossIntensityPreset.Medium: intensity = 1f; break;
                case GlossIntensityPreset.Strong: intensity = 1.5f; break;
            }
        }

        public void ApplyWidthPreset(GlossWidthPreset preset)
        {
            widthPreset = preset;
            switch (preset)
            {
                case GlossWidthPreset.Thin: ringWidth = 6f; break;
                case GlossWidthPreset.Normal: ringWidth = 8.5f; break;
                case GlossWidthPreset.Wide: ringWidth = 12f; break;
            }
        }

        /// <summary>マスク画像の内容に影響する設定だけをまとめた文字列。変わったときだけ画像を作り直す。</summary>
        public string TextureKey => $"{ringWidth:F3}|{relief}|{enableAngelRing}|{softGlow}|{ringHeight:F3}|{deepenBrightHair}|{finish}";
    }
}
