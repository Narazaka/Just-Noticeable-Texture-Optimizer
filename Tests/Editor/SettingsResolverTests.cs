using NUnit.Framework;
using UnityEngine;
using Narazaka.VRChat.Jnto;
using Narazaka.VRChat.Jnto.Editor.Resolution;

public class SettingsResolverTests
{
    GameObject _root;

    [SetUp] public void Setup() => _root = new GameObject("root");
    [TearDown] public void Cleanup() => Object.DestroyImmediate(_root);

    static Transform Child(Transform parent)
    {
        var o = new GameObject("child");
        o.transform.SetParent(parent);
        return o.transform;
    }

    static void Add(Transform t, QualityPreset? preset)
        => t.gameObject.AddComponent<TextureOptimizer>().Preset = new QualityPresetOverride { HasValue = preset != null, Value = preset ?? QualityPreset.Ultra };

    [Test]
    public void Root_applies_to_descendants()
    {
        Add(_root.transform, QualityPreset.High);
        Assert.AreEqual(QualityPreset.High, SettingsResolver.Resolve(Child(Child(_root.transform))));
    }

    [Test]
    public void Nearest_value_wins_and_empty_override_is_skipped()
    {
        Add(_root.transform, QualityPreset.Low);
        var middle = Child(_root.transform);
        Add(middle, QualityPreset.Ultra);
        var empty = Child(middle);
        Add(empty, null);
        Assert.AreEqual(QualityPreset.Ultra, SettingsResolver.Resolve(Child(empty)));
        Assert.AreEqual(QualityPreset.Low, SettingsResolver.Resolve(_root.transform));
    }

    [Test]
    public void Outside_is_null() => Assert.IsNull(SettingsResolver.Resolve(Child(_root.transform)));

    [Test]
    public void Without_any_value_is_medium()
    {
        Add(_root.transform, null);
        Assert.AreEqual(QualityPreset.Medium, SettingsResolver.Resolve(_root.transform));
    }
}
