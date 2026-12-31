// Mono 用。材質の差し替え、検索、手直しだけを検査。描画や実際の AssetDatabase は対象外。
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEngine.Rendering;

namespace UnityEngine.Rendering { public enum ShaderPropertyType { Color, Vector, Texture, Float, Int } }
namespace UnityEngine.SceneManagement { public class Scene { } }
namespace UnityEditor.SceneManagement
{
    public static class EditorSceneManager
    {
        public static Action<UnityEngine.SceneManagement.Scene, string> sceneSaving;
        public static Action<UnityEngine.SceneManagement.Scene, bool> sceneClosing;
    }
    public static class PrefabStage
    {
        public static Action<GameObject> prefabSaving;
    }
}
namespace UnityEngine
{
    public class Object
    {
        public string name;
        public HideFlags hideFlags;
        public int GetInstanceID() => GetHashCode();
        public bool destroyed;
        public static void DestroyImmediate(Object o) { if (o != null) o.destroyed = true; }
    }
    public enum HideFlags { HideInHierarchy, HideAndDontSave }
    public static class Debug { public static void LogException(Exception e) { } }
    public class ScriptableObject : Object { public static T CreateInstance<T>() where T : new() => new T(); }
    public class SerializeField : Attribute { }
    public class RangeAttribute : Attribute { public RangeAttribute(float x, float y) { } }
    public class Shader : Object
    {
        readonly string[] props = { "_MatCap2ndBlend", "_User", "_UseMatCap2nd" };
        public int GetPropertyCount() => props.Length;
        public string GetPropertyName(int i) => props[i];
        public ShaderPropertyType GetPropertyType(int i) => ShaderPropertyType.Float;
    }
    public class Texture : Object { }
    public class Texture2D : Texture { }
    public class Material : Object
    {
        Dictionary<string, float> floats = new Dictionary<string, float>();
        public Shader shader = new Shader { name = "lilToon" };
        public string[] shaderKeywords = new string[0];
        public bool doubleSidedGI, enableInstancing;
        public int globalIlluminationFlags, renderQueue;
        public Material(Material m)
        {
            if (m == null) return;
            name = m.name;
            shader = m.shader;
            CopyPropertiesFromMaterial(m);
        }
        public void CopyPropertiesFromMaterial(Material m) { floats = new Dictionary<string, float>(m.floats); }
        public bool HasProperty(string p) => p != "_MainTex_ScrollRotate";
        public float GetFloat(string p) => floats.TryGetValue(p, out var x) ? x : 0;
        public void SetFloat(string p, float f) { floats[p] = f; }
        public void SetTexture(string p, Texture v) { }
        public Texture GetTexture(string p) => null;
        public void SetTextureScale(string p, Vector2 v) { }
        public Vector2 GetTextureScale(string p) => null;
        public void SetTextureOffset(string p, Vector2 v) { }
        public Vector2 GetTextureOffset(string p) => null;
        public void SetColor(string p, Color v) { }
        public Color GetColor(string p) => Color.white;
        public void SetVector(string p, Vector4 v) { }
        public Vector4 GetVector(string p) => Vector4.zero;
        public void SetInteger(string p, int i) { }
        public int GetInteger(string p) => 0;
    }
    public class Vector2 { public static Vector2 one, zero; }
    public class Vector4
    {
        public float sqrMagnitude;
        public static Vector4 zero = new Vector4(0, 0, 0, 0);
        public Vector4(float a, float b, float c, float d) { }
    }
    public class Color
    {
        public float r, g, b, a, maxColorComponent;
        public static Color white = new Color(1, 1, 1, 1);
        public Color(float r, float g, float b, float a = 1) { }
        public static void RGBToHSV(Color c, out float h, out float s, out float v) { h = s = v = 0; }
        public static Color HSVToRGB(float h, float s, float v) => white;
        public static Color Lerp(Color c, Color d, float a) => c;
        public static Color operator *(Color c, float a) => c;
    }
    public enum ColorSpace { Gamma, Linear }
    public static class QualitySettings { public static ColorSpace activeColorSpace; }
    public static class Mathf
    {
        public static int Max(int a, int b) => Math.Max(a, b);
        public static float Max(float a, float b) => Math.Max(a, b);
        public static float Lerp(float a, float b, float t) => a;
        public static float SmoothStep(float a, float b, float t) => a;
        public static float InverseLerp(float a, float b, float t) => a;
        public static float Clamp01(float a) => a;
        public static float Clamp(float a, float lo, float hi) => a;
        public static float Abs(float a) => Math.Abs(a);
        public static float LinearToGammaSpace(float a) => a;
        public static float GammaToLinearSpace(float a) => a;
        public static float Sqrt(float a) => a;
        public static float Pow(float a, float b) => a;
    }
    public class Transform : Object { public Transform parent; public bool IsChildOf(Transform t) => false; }
    public class GameObject : Object
    {
        public UnityEngine.SceneManagement.Scene scene = new UnityEngine.SceneManagement.Scene();
        public Renderer[] renderers;
        public T GetComponentInParent<T>() where T : class => null;
        public T GetComponentInChildren<T>() where T : class => null;
        public T[] GetComponentsInChildren<T>(bool b) => renderers.OfType<T>().ToArray();
    }
    public class Animator : Object { public bool isHuman; public Transform GetBoneTransform(HumanBodyBones h) => null; }
    public enum HumanBodyBones { Head }
    public static class Resources
    {
        internal static readonly List<Renderer> loaded = new List<Renderer>();
        public static T[] FindObjectsOfTypeAll<T>() => loaded.OfType<T>().ToArray();
    }
    public class Renderer : Object
    {
        public Transform transform;
        public GameObject gameObject = new GameObject();
        public Renderer() { Resources.loaded.Add(this); }
        Material[] slots = new Material[0];
        public void GetSharedMaterials(List<Material> list) { list.Clear(); list.AddRange(slots); }
        public void SetSharedMaterials(List<Material> list) { slots = list.ToArray(); }
        public Material[] sharedMaterials { get => slots.ToArray(); set => slots = value.ToArray(); }
        public T GetComponent<T>() where T : class => null;
    }
    public class SkinnedMeshRenderer : Renderer { public Mesh sharedMesh; public Transform[] bones; }
    public class MeshRenderer : Renderer { }
    public class MeshFilter : Object { public Mesh sharedMesh; }
    public class Mesh : Object { public int subMeshCount = 1, blendShapeCount; public BoneWeight[] boneWeights; }
    public struct BoneWeight { public int boneIndex0; }
}
namespace UnityEditor
{
    public struct GlobalObjectId
    {
        public int targetObjectId;
        public struct G { public bool Empty() => false; }
        public G assetGUID;
        public static GlobalObjectId GetGlobalObjectIdSlow(UnityEngine.Object o) =>
            new GlobalObjectId { targetObjectId = o.GetInstanceID() };
        public override string ToString() => "Renderer" + targetObjectId;
    }
    public static class SessionState
    {
        public static string GetString(string k, string v) => "session";
        public static void SetString(string k, string v) { }
    }
    public static class AssetDatabase
    {
        public static readonly Dictionary<string, object> assets = new Dictionary<string, object>();
        public static int searches, batches;
        public static Action onSave;
        public static string CreateFolder(string parent, string name) => parent + "/" + name + ++batches;
        public static string GUIDToAssetPath(string id) => id;
        public static void CreateAsset(object asset, string path) { assets.Add(path, asset); }
        static readonly Dictionary<object, object> children = new Dictionary<object, object>();
        public static bool failBaseline, failSave;
        public static int globalSaves;
        public static bool Contains(object item) => assets.ContainsValue(item) || children.ContainsKey(item);
        public static void AddObjectToAsset(object a, object b) { if (!failBaseline) children.Add(a, b); }
        public static void SaveAssets() { globalSaves++; onSave?.Invoke(); }
        public static void SaveAssetIfDirty(object item)
        {
            if (item is HairGlossStudio.Editor.HairGlossBackupStore) onSave?.Invoke();
            if (failSave) return;
            EditorUtility.dirty.Remove(item);
            foreach (var x in children.Where(x => x.Value == item)) EditorUtility.dirty.Remove(x.Key);
        }
        public static string[] FindAssets(string s)
        {
            searches++;
            return assets.Keys.Where(p => p.EndsWith(".asset")).ToArray();
        }
        public static T LoadAssetAtPath<T>(string path) where T : class =>
            assets.TryGetValue(path, out var asset) ? asset as T : null;
        public static string GetAssetPath(object o) => children.TryGetValue(o, out var parent)
            ? GetAssetPath(parent) : assets.FirstOrDefault(x => x.Value == o).Key ?? "";
        public static bool DeleteAsset(string path)
        {
            foreach (var p in assets.Keys.Where(p => p.StartsWith(path + "/")).ToArray()) assets.Remove(p);
            return true;
        }
    }
    public static class EditorUtility
    {
        public static bool IsPersistent(object o) => AssetDatabase.Contains(o);
        internal static readonly HashSet<object> dirty = new HashSet<object>();
        public static void SetDirty(object o) { dirty.Add(o); }
        public static bool IsDirty(object o) => dirty.Contains(o);
        public static void DisplayProgressBar(string a, string b, float c) { }
        public static void ClearProgressBar() { }
    }
    public static class Undo
    {
        public static int records;
        static int group;
        static readonly Dictionary<Renderer, Material[]> before = new Dictionary<Renderer, Material[]>();
        public static int GetCurrentGroup() => group;
        public static void IncrementCurrentGroup() { group++; before.Clear(); }
        public static void CollapseUndoOperations(int id) { }
        public static void RegisterCompleteObjectUndo(Renderer r, string s) { records++; before.Add(r, r.sharedMaterials); }
        public static void RevertAllDownToGroup(int id) { foreach (var x in before) x.Key.sharedMaterials = x.Value; }
    }
    public static class PrefabUtility
    {
        public static Renderer fail;
        public static void RecordPrefabInstancePropertyModifications(Renderer r)
        {
            if (r == fail) throw new InvalidOperationException("simulated slot failure");
        }
    }
    public static class SceneView { public static void RepaintAll() { } }
    public static class AssemblyReloadEvents { public static Action beforeAssemblyReload; }
    public enum PlayModeStateChange { ExitingEditMode }
    public static class EditorApplication
    {
        public static Action quitting, delayCall;
        public static Action<PlayModeStateChange> playModeStateChanged;
    }
}
namespace HairGlossStudio.Editor
{
    public struct HairSlot { public Renderer renderer; public int submeshIndex; }
    public class HairAnalysis { public Color averageColor = Color.white; public bool hasCoverage = true; }
    public static class HairFlowAnalyzer
    {
        public class Context { }
        public static Context CreateContext(Transform t, IEnumerable<Renderer> s) => new Context();
        public static HairAnalysis Analyze(Context c, Material m, List<HairSlot> l, int s) => new HairAnalysis();
        public static float Luminance(Color c) => 0;
    }
    public class HairGlossTextures { public Texture2D ringMask, shadeMask, matCap; public void DestroyMasks() { } }
    public static class HairTextureGenerator
    {
        public static int failAt, failMaskAt;
        public static void EnsureFolderExists(string p) { }
        public static string SanitizeFileName(string p) => p;
        public static float[] StrandPattern(params object[] d) => new float[0];
        public static Texture2D CreateMask(params object[] d)
        {
            if (--failMaskAt == 0) throw new InvalidOperationException("simulated mask failure");
            return new Texture2D();
        }
        public static object RingMask(params object[] d) => null;
        public static object ShadeMask(params object[] d) => null;
        public static Texture2D CreateMatCap() => new Texture2D();
        public static Texture2D SaveTexture(Texture2D t, string path, bool s)
        {
            if (--failAt == 0) throw new InvalidOperationException("simulated image failure");
            AssetDatabase.CreateAsset(t, path);
            return t;
        }
    }
}
