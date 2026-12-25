using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.ndmf;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Narazaka.VRChat.Jnto;
using Narazaka.VRChat.Jnto.Editor.Analysis;
using Narazaka.VRChat.Jnto.Editor.Sizing;
using Object = UnityEngine.Object;

[Category("GPU")]
public class TextureSizerTests
{
    const float Limit = 2.15f;

    readonly List<Object> _trash = new List<Object>();
    GameObject _root;
    string _directory;

    [SetUp]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        _root = Keep(new GameObject("avatar"));
        _root.AddComponent<TextureOptimizer>();
    }

    [TearDown]
    public void Cleanup()
    {
        foreach (var o in _trash) if (o) Object.DestroyImmediate(o);
        _trash.Clear();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    T Keep<T>(T o) where T : Object { _trash.Add(o); return o; }

    Texture2D Tex(int size, Func<int, int, Color> pixel, bool mips = true)
    {
        var t = Keep(new Texture2D(size, size, TextureFormat.RGBA32, mips) { wrapMode = TextureWrapMode.Clamp });
        var px = new Color[size * size];
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) px[y * size + x] = pixel(x, y);
        t.SetPixels(px);
        t.Apply();
        return t;
    }

    Texture2D Stripes(int size = 1024, int period = 2, float low = 0f, float high = 1f)
        => Tex(size, (x, _) => x % period < period / 2 ? new Color(low, low, low) : new Color(high, high, high));

    Texture2D Gradient(int size = 1024) => Tex(size, (x, y) => new Color(.4f + .1f * x / size, .4f + .1f * y / size, .5f));

    Material Unlit(Texture t, string shader = "Unlit/Texture")
    {
        var m = Keep(new Material(Shader.Find(shader)));
        m.mainTexture = t;
        return m;
    }

    MeshRenderer Plate(Material m, float size = 1.6f, Transform parent = null)
    {
        var o = GameObject.CreatePrimitive(PrimitiveType.Quad);
        o.transform.SetParent(parent != null ? parent : _root.transform, false);
        o.transform.localScale = new Vector3(size, size / 4f, size);
        var r = o.GetComponent<MeshRenderer>();
        r.sharedMaterial = m;
        return r;
    }

    (Dictionary<Texture2D, TextureDecision> decisions, int rendered) Run(ScoreCache cache = null, params ClipEdits[] clips)
    {
        using (var sizer = new TextureSizer(_root, clips, cache ?? ScoreCache.Load(_directory)))
        {
            for (var run = sizer.Run(); run.MoveNext();) { }
            Assert.AreEqual(sizer.Total, sizer.Processed);
            return (sizer.Decisions.ToDictionary(d => d.Texture), sizer.Rendered);
        }
    }

    [Test]
    public void Fine_pattern_is_kept()
    {
        var t = Stripes();
        Plate(Unlit(t));
        var d = Run().decisions[t];
        Assert.AreEqual((0, 1024, DecisionReason.VisibleDifference), (d.Drop, d.Width, d.Reason));
    }

    [Test]
    public void Visible_change_is_not_traded_for_a_small_saving()
    {
        var t = Stripes(256, 2, .49f, .51f);
        Plate(Unlit(t));
        var d = Run().decisions[t];
        Assert.AreEqual((0, DecisionReason.LittleSaving), (d.Drop, d.Reason));
    }

    [Test]
    public void Smooth_gradient_is_shrunk_to_limit()
    {
        var t = Gradient();
        Plate(Unlit(t));
        var d = Run().decisions[t];
        Assert.AreEqual((3, 128, DecisionReason.SmallestTried), (d.Drop, d.Width, d.Reason));
    }

    [Test]
    public void Uniform_goes_to_32()
    {
        var t = Tex(1024, (_, __) => Color.gray);
        Plate(Unlit(t));
        var d = Run().decisions[t];
        Assert.AreEqual((5, 32, 32, DecisionReason.Uniform), (d.Drop, d.Width, d.Height, d.Reason));
    }

    [Test]
    public void Undecided_stops_at_256()
    {
        var t = Gradient();
        var o = new GameObject("particle");
        o.transform.SetParent(_root.transform);
        o.AddComponent<ParticleSystem>();
        o.GetComponent<ParticleSystemRenderer>().sharedMaterial = Unlit(t);
        var d = Run().decisions[t];
        Assert.AreEqual((2, 256, DecisionReason.Undecided), (d.Drop, d.Width, d.Reason));
    }

    [Test]
    public void Inactive_part_is_measured()
    {
        var t = Stripes();
        Plate(Unlit(t)).gameObject.SetActive(false);
        Assert.AreEqual(0, Run().decisions[t].Drop);
    }

    [Test]
    public void Pattern_only_in_swapped_material_counts()
    {
        Texture2D a = Gradient(), b = Stripes();
        var r = Plate(Unlit(a));
        var clip = new ClipEdits();
        clip.Swaps.Add((r, 0, Unlit(b)));
        var d = Run(null, clip).decisions;
        Assert.AreEqual((3, 0), (d[a].Drop, d[b].Drop));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Joint_check_steps_back(bool swapped)
    {
        var shader = Keep(ShaderUtil.CreateShaderAsset(@"Shader ""Hidden/JntoTestAverage"" { Properties { _T1 ("""", 2D) = """" {} _T2 ("""", 2D) = """" {} } SubShader { Pass { CGPROGRAM
#pragma vertex vert_img
#pragma fragment frag
#include ""UnityCG.cginc""
sampler2D _T1, _T2; float4 frag(v2f_img i) : SV_Target { return (tex2D(_T1, i.uv) + tex2D(_T2, i.uv)) * 0.5; }
ENDCG } } }"));
        for (float contrast = .02f; contrast < .4f; contrast += .02f)
        {
            Texture2D a = Stripes(2048, 2, .5f - contrast, .5f + contrast), b = Stripes(2048, 2, .5f - contrast, .5f + contrast - .001f);
            var m = Keep(new Material(shader));
            m.SetTexture("_T1", a);
            m.SetTexture("_T2", Texture2D.grayTexture);
            var r = Plate(m);
            var single = Run().decisions[a];
            Object.DestroyImmediate(r.gameObject);
            if (single.Difference < Limit * .6f) continue;
            Assert.Greater(single.Drop, 0, "1 枚だけなら縮められる強さが見つからない");

            m.SetTexture("_T2", b);
            var clips = new List<ClipEdits>();
            if (swapped)
            {
                clips.Add(new ClipEdits());
                clips[0].Swaps.Add((Plate(Unlit(Gradient())), 0, m));
            }
            else Plate(m);
            var d = Run(null, clips.ToArray()).decisions;
            Assert.AreEqual(1, new[] { a, b }.Count(t => d[t].Reason == DecisionReason.SteppedBack));
            Assert.AreEqual(1, new[] { a, b }.Count(t => d[t].Drop > 0));
            return;
        }
        Assert.Fail("しきい値に近い強さが見つからない");
    }

    [Test]
    public void Visible_mask_is_not_much_coarser_than_its_color()
    {
        var shader = Keep(ShaderUtil.CreateShaderAsset(@"Shader ""Hidden/JntoTestMask"" { Properties { _MainTex ("""", 2D) = """" {} _TestMask ("""", 2D) = """" {} _Strength ("""", Float) = 0 } SubShader { Pass { CGPROGRAM
#pragma vertex vert_img
#pragma fragment frag
#include ""UnityCG.cginc""
sampler2D _MainTex, _TestMask; float _Strength; float4 frag(v2f_img i) : SV_Target { return tex2D(_MainTex, i.uv) + tex2D(_TestMask, i.uv).r * _Strength; }
ENDCG } } }"));
        Texture2D Color(int width)
        {
            var t = Keep(new Texture2D(width, 64, TextureFormat.RGBA32, true));
            t.SetPixels(Enumerable.Range(0, width * 64).Select(i => i % 2 == 0 ? new Color(.35f, .35f, .35f) : new Color(.45f, .45f, .45f)).ToArray());
            t.Apply();
            return t;
        }
        Texture2D coarse = Color(1024), fine = Color(4096), mask = Stripes(2048);
        var m = Keep(new Material(shader));
        m.SetTexture("_TestMask", mask);
        Plate(m);
        for (float strength = .005f; strength < .2f; strength *= 1.3f)
        {
            m.SetFloat("_Strength", strength);
            m.SetTexture("_MainTex", fine);
            var d = Run().decisions;
            if (d[mask].Reason != DecisionReason.FinerColor) continue;
            Assert.AreEqual((4096, 2048), (d[fine].Width, d[mask].Width));
            m.SetTexture("_MainTex", coarse);
            Assert.AreEqual(512, Run().decisions[mask].Width);
            return;
        }
        Assert.Fail("粗すぎるマスクになる強さが見つからない");
    }

    static bool Block(int x, int y) => (x / 64 + y / 64) % 2 == 0;

    [Test]
    public void Opaque_texture_becomes_dxt1()
    {
        var t = Tex(1024, (x, y) => (x + y) % 2 == 0 ? Color.white : Color.gray);
        Plate(Unlit(t));
        var d = Run().decisions[t];
        Assert.AreEqual((0, (TextureFormat?)TextureFormat.DXT1), (d.Drop, d.Format));
    }

    [Test]
    public void Visible_alpha_keeps_its_format()
    {
        var t = Tex(1024, (x, y) => new Color((x + y) % 2, (x + y) % 2, (x + y) % 2, Block(x, y) ? 1f : 0f));
        Plate(Unlit(t, "Unlit/Transparent"));
        Assert.IsNull(Run().decisions[t].Format);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Alpha_hidden_by_the_shader_is_kept_only_when_animated(bool animated)
    {
        var t = Tex(1024, (x, y) => new Color((x + y) % 2, (x + y) % 2, (x + y) % 2, Block(x, y) ? 1f : 0f));
        var r = Plate(Unlit(t));
        var clip = new ClipEdits();
        if (animated) clip.Values.Add((r, "_Fade", 0f));
        Assert.AreEqual(animated ? null : (TextureFormat?)TextureFormat.DXT1, Run(null, clip).decisions[t].Format);
    }

    [Test]
    public void Texture_ruined_by_dxt_is_shrunk_as_bc7()
    {
        var random = new System.Random(1);
        for (float strength = .05f; strength < .5f; strength += .05f)
        {
            var colors = Enumerable.Range(0, 1024 * 1024).Select(_ => new Color(.5f + ((float)random.NextDouble() - .5f) * strength, .5f, .5f + ((float)random.NextDouble() - .5f) * strength)).ToArray();
            var t = Tex(2048, (x, y) => colors[y / 2 * 1024 + x / 2]);
            EditorUtility.CompressTexture(t, TextureFormat.DXT1, TextureCompressionQuality.Normal);
            var r = Plate(Unlit(t));
            var d = Run().decisions[t];
            Object.DestroyImmediate(r.gameObject);
            if (d.Format == null) continue;
            Assert.AreEqual(((TextureFormat?)TextureFormat.BC7, DecisionReason.VisibleDifference), (d.Format, d.Reason));
            Assert.Greater(d.Drop, 0);
            return;
        }
        Assert.Fail("DXT1 では縮められず BC7 なら縮められる強さが見つからない");
    }

    [Test]
    public void Editing_a_material_while_running_does_not_poison_the_cache()
    {
        var t = Gradient();
        var m = Unlit(t);
        Plate(m);
        var expected = Run(ScoreCache.Load(Path.Combine(_directory, "clean"))).decisions[t].Difference;
        var cache = ScoreCache.Load(_directory);
        using (var sizer = new TextureSizer(_root, new ClipEdits[0], cache))
        {
            m.mainTextureScale = new Vector2(7f, 7f);
            for (var run = sizer.Run(); run.MoveNext();) { }
        }
        m.mainTextureScale = Vector2.one;
        var after = Run(cache);
        Assert.AreEqual((0, expected), (after.rendered, after.decisions[t].Difference));
    }

    [Test]
    public void Exclusion_follows_textures_replaced_during_the_build()
    {
        Texture2D original = Gradient(), replaced = Gradient();
        Plate(Unlit(replaced));
        _root.GetComponent<TextureOptimizer>().ExcludeList.Add(original);
        using (new ObjectRegistryScope(new ObjectRegistry(_root.transform)))
        {
            ObjectRegistry.RegisterReplacedObject(original, replaced);
            Assert.AreEqual(DecisionReason.Excluded, Run().decisions[replaced].Reason);
        }
    }

    [Test]
    public void Strictest_preset_wins()
    {
        for (float contrast = .01f; contrast < .2f; contrast += .005f)
        {
            var t = Stripes(2048, 2, .5f - contrast, .5f + contrast);
            var m = Unlit(t);
            var plain = Plate(m);
            var medium = Run().decisions[t];
            if (medium.Difference < 1.3f) { Object.DestroyImmediate(plain.gameObject); continue; }
            var strict = new GameObject("strict");
            strict.transform.SetParent(_root.transform, false);
            var optimizer = strict.AddComponent<TextureOptimizer>();
            optimizer.Mode = TextureOptimizerMode.Override;
            optimizer.Preset = new QualityPresetOverride { HasValue = true, Value = QualityPreset.High };
            plain.transform.SetParent(strict.transform, true);
            Assert.Less(Run().decisions[t].Drop, medium.Drop);
            return;
        }
        Assert.Fail("しきい値の間の強さが見つからない");
    }

    [Test]
    public void Excluded_and_face_are_untouched()
    {
        Texture2D direct = Gradient(), under = Gradient(), face = Gradient();
        Plate(Unlit(direct));
        var group = new GameObject("group");
        group.transform.SetParent(_root.transform, false);
        Plate(Unlit(under), 1.6f, group.transform);
        var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
        smr.transform.SetParent(_root.transform, false);
        smr.sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        smr.sharedMaterial = Unlit(face);
        _root.AddComponent<VRCAvatarDescriptor>().VisemeSkinnedMesh = smr;
        _root.GetComponent<TextureOptimizer>().ExcludeList.AddRange(new Object[] { direct, group });
        var d = Run().decisions;
        Assert.AreEqual((0, DecisionReason.Excluded), (d[direct].Drop, d[direct].Reason));
        Assert.AreEqual((0, DecisionReason.Excluded), (d[under].Drop, d[under].Reason));
        Assert.AreEqual((0, DecisionReason.Face), (d[face].Drop, d[face].Reason));
    }

    [Test]
    public void Outside_optimizer_is_ignored()
    {
        Object.DestroyImmediate(_root.GetComponent<TextureOptimizer>());
        var inside = new GameObject("inside");
        inside.transform.SetParent(_root.transform, false);
        inside.AddComponent<TextureOptimizer>();
        Texture2D a = Gradient(), b = Gradient();
        Plate(Unlit(a), 1.6f, inside.transform);
        Plate(Unlit(b));
        CollectionAssert.AreEquivalent(new[] { a }, Run().decisions.Keys);
    }

    [Test]
    public void Second_run_renders_nothing_until_something_changes()
    {
        var t = Gradient();
        var mesh = Keep(Object.Instantiate(Resources.GetBuiltinResource<Mesh>("Quad.fbx")));
        var m = Unlit(t);
        Plate(m).GetComponent<MeshFilter>().sharedMesh = mesh;
        var cache = ScoreCache.Load(_directory);
        var first = Run(cache);
        cache.Save();
        Assert.Greater(first.rendered, 0);
        var second = Run(ScoreCache.Load(_directory));
        Assert.AreEqual((0, first.decisions[t].Drop, first.decisions[t].Difference), (second.rendered, second.decisions[t].Drop, second.decisions[t].Difference));

        m.mainTextureScale = new Vector2(1.5f, 1f);
        Assert.Greater(Run(ScoreCache.Load(_directory)).rendered, 0);
        m.mainTextureScale = Vector2.one;
        mesh.vertices = mesh.vertices.Select(v => v * .9f).ToArray();
        Assert.Greater(Run(ScoreCache.Load(_directory)).rendered, 0);
        mesh.vertices = mesh.vertices.Select(v => v / .9f).ToArray();
        t.SetPixel(5, 5, Color.black);
        t.Apply();
        Assert.Greater(Run(ScoreCache.Load(_directory)).rendered, 0);
    }

    [Test]
    public void Generated_textures_do_not_share_cache()
    {
        Texture2D a = Stripes(), b = Gradient();
        a.Apply(false, true);
        b.Apply(false, true);
        var ma = Unlit(a);
        var mb = Unlit(b);
        Plate(ma);
        var cache = ScoreCache.Load(_directory);
        Assert.AreEqual(0, Run(cache).decisions[a].Drop);
        _root.GetComponentInChildren<MeshRenderer>().sharedMaterial = mb;
        Assert.AreEqual(3, Run(cache).decisions[b].Drop);
    }

#if JNTO_LILTOON
    [Test]
    public void Invisible_until_animated_is_measured_in_the_animated_state()
    {
        var t = Stripes();
        var m = Unlit(t, "Hidden/lilToonTransparent");
        m.SetColor("_Color", new Color(1, 1, 1, 0));
        var r = Plate(m);
        Assert.AreEqual(DecisionReason.Undecided, Run().decisions[t].Reason);
        var clip = new ClipEdits();
        clip.Values.Add((r, "_Color.a", 1f));
        var d = Run(null, clip).decisions[t];
        Assert.AreEqual((0, DecisionReason.VisibleDifference), (d.Drop, d.Reason));
    }

    [Test]
    public void Unused_goes_to_32()
    {
        var t = Stripes();
        var m = Unlit(Gradient(), "lilToon");
        m.SetTexture("_ShadowBorderMask", t);
        m.SetFloat("_UseShadow", 0f);
        Plate(m);
        var d = Run().decisions[t];
        Assert.AreEqual((32, DecisionReason.Unused, "Mask"), (d.Width, d.Reason, d.Kinds));
    }
#endif
}
