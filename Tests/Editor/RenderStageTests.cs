using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Narazaka.VRChat.Jnto.Editor.Imaging;

[Category("GPU")]
public class RenderStageTests
{
    readonly List<Object> _trash = new List<Object>();
    GameObject _root;

    [SetUp]
    public void Setup() => _root = Keep(new GameObject("root"));

    [TearDown]
    public void Cleanup()
    {
        foreach (var o in _trash) if (o) Object.DestroyImmediate(o);
        _trash.Clear();
    }

    T Keep<T>(T o) where T : Object { _trash.Add(o); return o; }

    Mesh Quad() { var m = Keep(new Mesh()); m.vertices = new[] { new Vector3(-.5f, -.5f), new Vector3(.5f, -.5f), new Vector3(-.5f, .5f), new Vector3(.5f, .5f) }; m.uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one }; m.normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward }; m.triangles = new[] { 0, 1, 2, 2, 1, 3 }; return m; }

    MeshRenderer Plate(float size)
    {
        var o = new GameObject("plate");
        o.transform.SetParent(_root.transform, false);
        o.transform.localScale = Vector3.one * size;
        o.AddComponent<MeshFilter>().sharedMesh = Quad();
        return o.AddComponent<MeshRenderer>();
    }

    Material Flat(float gray)
    {
        var m = Keep(new Material(Shader.Find("Unlit/Color")));
        m.color = new Color(gray, gray, gray);
        return m;
    }

    Material Striped()
    {
        var t = Keep(new Texture2D(64, 64, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point });
        for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++) t.SetPixel(x, y, x / 8 % 2 == 0 ? Color.white : Color.gray);
        t.Apply();
        var m = Keep(new Material(Shader.Find("Unlit/Texture")));
        m.mainTexture = t;
        return m;
    }

    /// <summary>約 2mm 間隔の弱い縞。flat は同じ平均の無地で、縞の幅だけを無地に置き換える割合を flatRatio で決める。</summary>
    Material Weave(float flatRatio, float low = .45f, float high = .65f)
    {
        float average = Mathf.LinearToGammaSpace((Mathf.GammaToLinearSpace(low) + Mathf.GammaToLinearSpace(high)) / 2f);
        var t = Keep(new Texture2D(200, 200, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point });
        for (int y = 0; y < 200; y++)
            for (int x = 0; x < 200; x++)
            {
                float v = x < 200 * flatRatio && y < 200 * flatRatio ? average : x % 2 == 0 ? low : high;
                t.SetPixel(x, y, new Color(v, v, v));
            }
        t.Apply();
        var m = Keep(new Material(Shader.Find("Unlit/Texture")));
        m.mainTexture = t;
        return m;
    }

    float Measure(Renderer r, Material a, Material b, float hipHeight = 0f)
    {
        using (var stage = new RenderStage(_root.transform) { HipHeight = hipHeight })
        {
            int part = stage.Add(r);
            using (var x = stage.Shoot(new[] { (part, new[] { a }) }))
            using (var y = stage.Shoot(new[] { (part, new[] { b }) }))
                return RenderStage.Difference(x, y);
        }
    }

    static float LStar(float srgb) => 116f * Mathf.Pow(Mathf.GammaToLinearSpace(srgb), 1f / 3f) - 16f;

    [Test]
    public void Same_scene_has_zero_difference()
    {
        var m = Striped();
        Assert.AreEqual(0f, Measure(Plate(.2f), m, m), 1e-4f);
    }

    [Test]
    public void Large_area_difference_equals_color_difference()
        => Assert.AreEqual(LStar(.8f) - LStar(.6f), Measure(Plate(.4f), Flat(.8f), Flat(.6f)), .2f);

    [Test]
    public void Small_area_is_diluted()
    {
        float full = Measure(Plate(.4f), Flat(.5f), Flat(.4f)), small = Measure(Plate(.05f), Flat(.5f), Flat(.4f));
        Assert.Less(small, full * .3f);
        Assert.Greater(small, 0f);
    }

    [Test]
    public void Lost_fine_pattern_is_visible_up_close()
        => Assert.Greater(Measure(Plate(.2f), Weave(0f), Weave(1f)), 2.15f);

    [Test]
    public void Small_broken_spot_is_not_diluted()
        => Assert.Greater(Measure(Plate(.2f), Weave(0f), Weave(.15f)), 2.15f);

    [Test]
    public void Tiny_broken_spot_is_not_diluted()
        => Assert.Greater(Measure(Plate(.2f), Weave(0f, .3f, .8f), Weave(.05f, .3f, .8f)), 2.15f);

    [Test]
    public void Broken_pattern_counts_less_near_the_feet()
    {
        var r = Plate(.1f);
        float body = Measure(r, Weave(0f), Weave(1f)), foot = Measure(r, Weave(0f), Weave(1f), 10f);
        Assert.AreEqual(body * .4f, foot, body * .02f);
    }

    [Test]
    public void Animated_materials_are_stopped_at_a_fixed_time()
    {
        var shader = Keep(ShaderUtil.CreateShaderAsset(@"Shader ""Hidden/JntoTestTime"" { SubShader { Pass { CGPROGRAM
#pragma vertex vert
#pragma fragment frag
#include ""UnityCG.cginc""
float4 vert(float4 v : POSITION) : SV_POSITION { return UnityObjectToClipPos(v); }
float4 frag() : SV_Target { return abs(_Time.y - 0.5) < 0.001 ? 1 : 0; }
ENDCG } } }"));
        Assert.AreEqual(0f, Measure(Plate(.2f), Keep(new Material(shader)), Flat(1f)), 1e-3f);
    }

    [Test]
    public void Small_part_of_a_large_avatar_measures_the_same()
    {
        var small = Plate(.2f);
        var a = Striped();
        var b = Flat(.8f);
        float alone = Measure(small, a, b);
        using (var stage = new RenderStage(_root.transform))
        {
            stage.Add(Plate(1.5f));
            int part = stage.Add(small);
            using (var x = stage.Shoot(new[] { (part, new[] { a }) }))
            using (var y = stage.Shoot(new[] { (part, new[] { b }) }))
                Assert.AreEqual(alone, RenderStage.Difference(x, y), alone * .001f);
        }
        Assert.Greater(alone, 0f);
    }

    [Test]
    public void Moving_the_avatar_does_not_change_the_result()
    {
        var r = Plate(.3f);
        var a = Striped();
        var b = Flat(.8f);
        float before = Measure(r, a, b);
        _root.transform.SetPositionAndRotation(new Vector3(3, 1, -2), Quaternion.Euler(10, 77, 0));
        Assert.AreEqual(before, Measure(r, a, b), before * .01f);
    }

    [Test]
    public void Open_scene_lighting_does_not_matter_and_is_restored()
    {
        var r = Plate(.3f);
        var lit = Keep(new Material(Shader.Find("Standard")));
        var ambient = RenderSettings.ambientLight;
        var mode = RenderSettings.ambientMode;
        try
        {
            float before = Measure(r, lit, Flat(.5f));
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = Color.red;
            Assert.AreEqual(before, Measure(r, lit, Flat(.5f)), .01f);
            Assert.AreEqual(Color.red, RenderSettings.ambientLight);
        }
        finally
        {
            RenderSettings.ambientLight = ambient;
            RenderSettings.ambientMode = mode;
        }
    }

    [Test]
    public void Async_shader_compilation_is_restored()
    {
        bool before = ShaderUtil.allowAsyncCompilation;
        try
        {
            ShaderUtil.allowAsyncCompilation = true;
            Measure(Plate(.2f), Flat(1), Flat(0));
            Assert.IsTrue(ShaderUtil.allowAsyncCompilation);
        }
        finally { ShaderUtil.allowAsyncCompilation = before; }
    }

    [Test]
    public void Inactive_skinned_mesh_is_drawn()
    {
        var o = new GameObject("skinned");
        o.transform.SetParent(_root.transform, false);
        var mesh = Quad();
        mesh.boneWeights = new[] { new BoneWeight { weight0 = 1 }, new BoneWeight { weight0 = 1 }, new BoneWeight { weight0 = 1 }, new BoneWeight { weight0 = 1 } };
        mesh.bindposes = new[] { Matrix4x4.identity };
        var smr = o.AddComponent<SkinnedMeshRenderer>();
        smr.sharedMesh = mesh;
        smr.bones = new[] { o.transform };
        o.SetActive(false);
        Assert.Greater(Measure(smr, Flat(1), Flat(0)), 50f);
    }

    [Test]
    public void Renderers_without_mesh_are_rejected()
    {
        using (var stage = new RenderStage(_root.transform))
        {
            Assert.AreEqual(-1, stage.Add(new GameObject("empty").AddComponent<MeshRenderer>().With(r => { r.transform.SetParent(_root.transform); })));
        }
    }
}

static class TestExtensions
{
    public static T With<T>(this T o, System.Action<T> action) { action(o); return o; }
}
