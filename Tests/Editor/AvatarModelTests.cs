using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Narazaka.VRChat.Jnto.Editor.Analysis;
using Narazaka.VRChat.Jnto.Editor.Shared;

public class AvatarModelTests
{
    readonly List<Object> _trash = new List<Object>();
    GameObject _root;

    [SetUp]
    public void Setup() => _root = Keep(new GameObject("avatar"));

    [TearDown]
    public void Cleanup()
    {
        foreach (var o in _trash) if (o) Object.DestroyImmediate(o);
        _trash.Clear();
    }

    T Keep<T>(T o) where T : Object { _trash.Add(o); return o; }

    Texture2D Tex() => Keep(new Texture2D(8, 8));

    Material Unlit(Texture2D t)
    {
        var m = Keep(new Material(Shader.Find("Unlit/Texture")));
        m.mainTexture = t;
        return m;
    }

    MeshRenderer Part(string name, params Material[] materials)
    {
        var o = GameObject.CreatePrimitive(PrimitiveType.Quad);
        o.name = name;
        o.transform.SetParent(_root.transform);
        var r = o.GetComponent<MeshRenderer>();
        r.sharedMaterials = materials;
        return r;
    }

    static ClipEdits Clip(System.Action<ClipEdits> fill) { var c = new ClipEdits(); fill(c); return c; }

    TextureUse Use(Texture2D t, System.Action<TextureUse, AvatarModel> check, params ClipEdits[] clips)
    {
        using (var model = new AvatarModel(_root, clips))
        {
            var use = model.Textures.SingleOrDefault(u => u.Texture == t);
            check(use, model);
            return use;
        }
    }

    [Test]
    public void Collects_inactive_parts()
    {
        var t = Tex();
        Part("a", Unlit(t)).gameObject.SetActive(false);
        Use(t, (u, _) => Assert.AreEqual((1, 1, "Color"), (u.Scenes.Count, u.Scenes[0].Parts.Count, string.Join(",", u.Kinds))));
    }

    [Test]
    public void Shared_texture_draws_all_its_parts_together()
    {
        var t = Tex();
        var m = Unlit(t);
        Part("a", m);
        Part("b", m);
        Part("c", Unlit(Tex()));
        Use(t, (u, _) => Assert.AreEqual(2, u.Scenes.Single().Parts.Count));
    }

    [Test]
    public void Editor_only_parts_are_skipped()
    {
        var t = Tex();
        Part("a", Unlit(t)).gameObject.tag = "EditorOnly";
        Use(t, (u, _) => Assert.IsNull(u));
    }

    [Test]
    public void Swapped_material_adds_a_scene()
    {
        Texture2D a = Tex(), b = Tex();
        var swapped = Unlit(b);
        var r = Part("a", Unlit(a));
        Use(b, (u, _) => Assert.AreSame(b, u.Scenes.Single().Parts.Single().materials[0].mainTexture), Clip(c => c.Swaps.Add((r, 0, swapped))));
    }

    [Test]
    public void Broken_slots_do_not_throw()
    {
        var t = Tex();
        Part("null", new Material[] { null });
        Part("many", Unlit(Tex()), null, Unlit(Tex()));
        Part("nomesh", Unlit(Tex())).GetComponent<MeshFilter>().sharedMesh = null;
        var broken = Part("noskin", Unlit(Tex()));
        Object.DestroyImmediate(broken.GetComponent<MeshFilter>());
        var r = Part("ok", Unlit(t));
        Use(t, (u, _) => Assert.AreEqual(1, u.Scenes.Count), Clip(c => c.Swaps.Add((r, 5, Unlit(Tex())))));
    }

    [Test]
    public void Particle_only_texture_is_marked()
    {
        var t = Tex();
        var o = new GameObject("particle");
        o.transform.SetParent(_root.transform);
        o.AddComponent<ParticleSystem>();
        o.GetComponent<ParticleSystemRenderer>().sharedMaterial = Unlit(t);
        Use(t, (u, _) => Assert.AreEqual((true, 0, true), (u.OutsideMesh, u.Scenes.Count, u.Undecided)));
    }

    [Test]
    public void FromAvatar_reads_descriptor_layers()
    {
        var r = Part("a", Unlit(Tex()));
        var swapped = Unlit(Tex());
        var clip = Keep(new AnimationClip());
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("a", typeof(MeshRenderer), "material._Color.g"), AnimationCurve.Linear(0, 0, 1, .25f));
        AnimationUtility.SetObjectReferenceCurve(clip, EditorCurveBinding.PPtrCurve("a", typeof(MeshRenderer), "m_Materials.Array.data[0]"), new[] { new ObjectReferenceKeyframe { value = swapped } });
        var controller = Keep(new AnimatorController());
        controller.AddLayer("layer");
        controller.layers[0].stateMachine.AddState("state").motion = clip;
        var descriptor = _root.AddComponent<VRCAvatarDescriptor>();
        descriptor.baseAnimationLayers = new[] { new VRCAvatarDescriptor.CustomAnimLayer { animatorController = controller } };

        var edits = ClipEdits.FromAvatar(_root).Single();
        Assert.AreEqual(((Renderer)r, 0, swapped), edits.Swaps.Single());
        Assert.AreEqual(((Renderer)r, "_Color.g", .25f), edits.Values.Single());
    }

#if JNTO_LILTOON
    Material LilMain2nd(Texture2D t)
    {
        var m = Keep(new Material(Shader.Find("lilToon")));
        m.SetTexture("_Main2ndTex", t);
        m.SetFloat("_UseMain2ndTex", 0f);
        m.SetColor("_Color2nd", new Color(1, 1, 1, 0));
        return m;
    }

    [Test]
    public void Unused_texture_has_no_read()
    {
        var t = Tex();
        Part("a", LilMain2nd(t));
        Use(t, (u, _) => Assert.AreEqual((ChannelMask.None, 0, false), (u.Read, u.Scenes.Count, u.Undecided)));
    }

    [Test]
    public void Combined_values_reveal_texture()
    {
        var t = Tex();
        var r = Part("a", LilMain2nd(t));
        Use(t, (u, _) =>
        {
            var m = u.Scenes.Single().Parts.Single().materials[0];
            Assert.AreEqual((1f, 1f), (m.GetFloat("_UseMain2ndTex"), m.GetColor("_Color2nd").a));
        }, Clip(c => c.Values.AddRange(new[] { ((Renderer)r, "_UseMain2ndTex", 1f), (r, "_Color2nd.a", 1f) })));
    }

    [Test]
    public void Split_values_are_undecided()
    {
        var t = Tex();
        var r = Part("a", LilMain2nd(t));
        Use(t, (u, _) => Assert.IsTrue(u.Undecided), Clip(c => c.Values.Add((r, "_UseMain2ndTex", 1f))), Clip(c => c.Values.Add((r, "_Color2nd.a", 1f))));
    }
#endif
}
