using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Narazaka.VRChat.Jnto;
using Narazaka.VRChat.Jnto.Editor.Reporting;

[Category("GPU")]
public class TextureShrinkPassTests
{
    const string Folder = "Assets/__jnto_pass_test";

    GameObject _avatar;

    [SetUp]
    public void Setup()
    {
        AssetDatabase.CreateFolder("Assets", "__jnto_pass_test");
        _avatar = new GameObject("JntoPassTestAvatar");
        _avatar.AddComponent<Animator>();
        var descriptor = _avatar.AddComponent<VRCAvatarDescriptor>();
        descriptor.baseAnimationLayers = new VRCAvatarDescriptor.CustomAnimLayer[0];
        descriptor.specialAnimationLayers = new VRCAvatarDescriptor.CustomAnimLayer[0];
    }

    [TearDown]
    public void Cleanup()
    {
        Object.DestroyImmediate(_avatar);
        AssetDatabase.DeleteAsset(Folder);
        AvatarProcessor.CleanTemporaryAssets();
    }

    T Save<T>(T o, string name) where T : Object
    {
        AssetDatabase.CreateAsset(o, $"{Folder}/{name}");
        return o;
    }

    Texture2D Gradient(string name)
    {
        var t = new Texture2D(1024, 1024, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp };
        t.SetPixels(Enumerable.Range(0, 1024 * 1024).Select(i => new Color(.4f + i % 1024 / 10240f, name.Length / 10f, .4f + i / 1024 / 10240f)).ToArray());
        t.Apply();
        return Save(t, name + ".asset");
    }

    Material Unlit(Texture2D t, string name) => Save(new Material(Shader.Find("Unlit/Texture")) { mainTexture = t }, name + ".mat");

    MeshRenderer Plate(string name, Material m)
    {
        var o = GameObject.CreatePrimitive(PrimitiveType.Quad);
        o.name = name;
        o.transform.SetParent(_avatar.transform, false);
        var r = o.GetComponent<MeshRenderer>();
        r.sharedMaterial = m;
        return r;
    }

    static int Width(Material m) => m.mainTexture.width;

    [Test]
    public void Build_replaces_textures_on_renderers_clips_and_particles()
    {
        _avatar.AddComponent<TextureOptimizer>();
        Texture2D a = Gradient("a"), bb = Gradient("bb");
        Material ma = Unlit(a, "ma"), mb = Unlit(bb, "mb"), mp = Unlit(a, "mp");
        Plate("plate", ma);
        var particle = new GameObject("particle");
        particle.transform.SetParent(_avatar.transform, false);
        particle.AddComponent<ParticleSystem>();
        particle.GetComponent<ParticleSystemRenderer>().sharedMaterial = mp;

        var clip = new AnimationClip();
        AnimationUtility.SetObjectReferenceCurve(clip, EditorCurveBinding.PPtrCurve("plate", typeof(MeshRenderer), "m_Materials.Array.data[0]"), new[] { new ObjectReferenceKeyframe { value = mb } });
        Save(clip, "clip.anim");
        var controller = AnimatorController.CreateAnimatorControllerAtPath($"{Folder}/fx.controller");
        controller.layers[0].stateMachine.AddState("state").motion = clip;
        var descriptor = _avatar.GetComponent<VRCAvatarDescriptor>();
        descriptor.customizeAnimationLayers = true;
        descriptor.baseAnimationLayers = new[] { new VRCAvatarDescriptor.CustomAnimLayer { type = VRCAvatarDescriptor.AnimLayerType.FX, animatorController = controller, isDefault = false } };

        AvatarProcessor.ProcessAvatar(_avatar);

        var built = _avatar.GetComponentsInChildren<MeshRenderer>(true).Single().sharedMaterial;
        Assert.AreNotSame(ma, built);
        Assert.AreEqual((256, TextureFormat.BC7), (Width(built), ((Texture2D)built.mainTexture).format), "パーティクルと共有する画像は 256 で止まる");
        Assert.AreSame(built.mainTexture, _avatar.GetComponentInChildren<ParticleSystemRenderer>(true).sharedMaterial.mainTexture);
        var fx = _avatar.GetComponent<VRCAvatarDescriptor>().baseAnimationLayers.Single(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
        var swapped = fx.animationClips.SelectMany(c => AnimationUtility.GetObjectReferenceCurveBindings(c).SelectMany(b => AnimationUtility.GetObjectReferenceCurve(c, b))).Select(k => k.value).OfType<Material>().Single();
        Assert.AreEqual(128, Width(swapped));

        Assert.AreEqual((1024, 1024), (Width(ma), Width(mb)));
        Assert.AreEqual($"{Folder}/a.asset", AssetDatabase.GetAssetPath(ma.mainTexture));
        Assert.AreEqual(2, JntoNdmfReport.Last.Count);
        Assert.Greater(JntoNdmfReport.Last.Sum(r => r.SavedBytes), 0);
    }

    [Test]
    public void Build_without_optimizer_does_nothing()
    {
        var m = Unlit(Gradient("a"), "ma");
        Plate("plate", m);
        AvatarProcessor.ProcessAvatar(_avatar);
        Assert.AreEqual(1024, Width(_avatar.GetComponentsInChildren<MeshRenderer>(true).Single().sharedMaterial));
    }
}
