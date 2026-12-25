using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Narazaka.VRChat.Jnto;
using Narazaka.VRChat.Jnto.Editor.Preview;

[Category("GPU")]
public class ProposalEngineTests
{
    readonly List<Object> _trash = new List<Object>();
    ProposalEngine _engine;

    [SetUp] public void Setup() => _engine = new ProposalEngine();

    [TearDown]
    public void Cleanup()
    {
        _engine.CancelAll();
        foreach (var o in _trash) if (o) Object.DestroyImmediate(o);
        _trash.Clear();
    }

    T Keep<T>(T o) where T : Object { _trash.Add(o); return o; }

    GameObject Avatar(out Texture2D texture, out Material material, bool optimizer = true)
    {
        texture = Keep(new Texture2D(1024, 1024, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp });
        texture.SetPixels(Enumerable.Range(0, 1024 * 1024).Select(i => new Color(.4f + i % 1024 / 10240f, .5f, .4f + i / 1024 / 10240f)).ToArray());
        texture.Apply();
        material = Keep(new Material(Shader.Find("Unlit/Texture")) { mainTexture = texture });
        var root = Keep(new GameObject("ProposalEngineTestAvatar"));
        if (optimizer) root.AddComponent<TextureOptimizer>();
        var plate = GameObject.CreatePrimitive(PrimitiveType.Quad);
        plate.transform.SetParent(root.transform, false);
        plate.GetComponent<MeshRenderer>().sharedMaterial = material;
        return root;
    }

    void ProcessAll()
    {
        for (int i = 0; i < 1000; i++) if (!_engine.ProcessOneForTest()) return;
        Assert.Fail("engine did not finish");
    }

    [Test]
    public void Request_computes_once_until_something_changes()
    {
        var root = Avatar(out var texture, out var material);
        _engine.Request(root);
        Assert.IsTrue(_engine.IsRunning && _engine.IsComputing(root));
        int generation = _engine.Generation;
        ProcessAll();
        Assert.IsFalse(_engine.IsRunning || _engine.IsComputing(root));
        Assert.Greater(_engine.Generation, generation);
        var result = _engine.ResultsFor(root).Single();
        Assert.AreSame(texture, result.Texture);
        Assert.AreEqual((128, 128, TextureFormat.BC7), (result.NewWidth, result.NewHeight, result.NewFormat));
        Assert.AreEqual((128, HideFlags.HideAndDontSave), (result.Replacement.width, result.Replacement.hideFlags));
        Assert.Greater(result.SavedBytes, 0);

        _engine.Request(root);
        Assert.IsFalse(_engine.IsRunning);
        material.mainTextureOffset = Vector2.one * .1f;
        _engine.Request(root);
        Assert.IsTrue(_engine.IsRunning);
    }

    [Test]
    public void Preset_change_is_detected()
    {
        var root = Avatar(out _, out _);
        _engine.Request(root);
        ProcessAll();
        root.GetComponent<TextureOptimizer>().Preset.Value = QualityPreset.Ultra;
        _engine.Request(root);
        Assert.IsTrue(_engine.IsRunning);
    }

    [Test]
    public void Two_avatars_keep_independent_results()
    {
        GameObject a = Avatar(out var ta, out _), b = Avatar(out var tb, out _);
        _engine.Request(a);
        _engine.Request(b);
        Assert.IsTrue(_engine.IsComputing(a) && _engine.IsComputing(b));
        ProcessAll();
        Assert.AreSame(ta, _engine.ResultsFor(a).Single().Texture);
        Assert.AreSame(tb, _engine.ResultsFor(b).Single().Texture);
        CollectionAssert.AreEquivalent(new[] { a, b }, _engine.ComputedRoots);
    }

    [Test]
    public void CancelAll_destroys_results()
    {
        var root = Avatar(out _, out _);
        _engine.Request(root);
        ProcessAll();
        var replacement = _engine.ResultsFor(root).Single().Replacement;
        _engine.CancelAll();
        Assert.IsTrue(replacement == null);
        Assert.IsEmpty(_engine.ResultsFor(root));
        Assert.IsEmpty(_engine.ComputedRoots);
    }

    [Test]
    public void Cancel_in_the_middle_stops_cleanly()
    {
        var root = Avatar(out _, out _);
        _engine.Request(root);
        _engine.ProcessOneForTest();
        _engine.CancelAll();
        Assert.IsFalse(_engine.IsRunning);
        Assert.IsFalse(_engine.ProcessOneForTest());
    }

    [Test]
    public void Destroyed_avatar_is_skipped()
    {
        var root = Avatar(out _, out _);
        _engine.Request(root);
        Object.DestroyImmediate(root);
        ProcessAll();
        Assert.IsFalse(_engine.IsRunning);
    }

    [Test]
    public void Request_ignores_null_and_avatars_without_optimizer()
    {
        var root = Avatar(out _, out _, optimizer: false);
        _engine.Request(root);
        _engine.Request(null);
        Assert.IsFalse(_engine.IsRunning);
        Assert.IsEmpty(_engine.ResultsFor(root));
        Assert.IsEmpty(_engine.ResultsFor(null));
    }
}
