using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Narazaka.VRChat.Jnto.Editor.Analysis;
using Narazaka.VRChat.Jnto.Editor.Shared;

public class TextureReadAnalyzerTests
{
    Texture2D _tex;
    Material _mat;

    [SetUp]
    public void Setup() => _tex = new Texture2D(4, 4);

    [TearDown]
    public void Cleanup()
    {
        Object.DestroyImmediate(_tex);
        if (_mat) Object.DestroyImmediate(_mat);
    }

    Material Make(string shader, string textureProperty, params (string name, float value)[] values)
    {
        _mat = new Material(Shader.Find(shader));
        _mat.SetTexture(textureProperty, _tex);
        foreach (var (name, value) in values) _mat.SetFloat(name, value);
        return _mat;
    }

    [Test]
    public void Other_shaders_read_everything()
        => Assert.AreEqual(ChannelMask.RGBA, TextureReadAnalyzer.Read(Make("Unlit/Texture", "_MainTex"), "_MainTex", null));

    [TestCase("_MainTex", "Color")]
    [TestCase("_Main2ndTex", "Color")]
    [TestCase("_EmissionMap", "Color")]
    [TestCase("_BumpMap", "Normal")]
    [TestCase("_MatCapBumpMap", "Normal")]
    [TestCase("_Bump2ndScaleMask", "Mask")]
    [TestCase("_ShadowBorderMask", "Mask")]
    [TestCase("_MetallicGlossMap", "Mask")]
    [TestCase("_MatCapBlendMask", "Mask")]
    [TestCase("_MatCapTex", "MatCap")]
    [TestCase("_FurVectorTex", "Other")]
    public void Kind_from_property(string property, string kind) => Assert.AreEqual(kind, TextureReadAnalyzer.Kind(property));

#if JNTO_LILTOON
    [TestCase("lilToon", "_ShadowBorderMask", "_UseShadow", 0f, null, ChannelMask.None)]
    [TestCase("lilToon", "_BumpMap", "_BumpScale", 0f, "_UseBumpMap", ChannelMask.None)]
    [TestCase("lilToon", "_MatCapBumpMap", "_MatCapCustomNormal", 0f, "_UseMatCap", ChannelMask.None)]
    [TestCase("lilToon", "_MatCapTex", "_MatCapBlend", 0f, "_UseMatCap", ChannelMask.None)]
    [TestCase("lilToon", "_MatCapTex", "_MatCap2ndBlend", 0f, "_UseMatCap", ChannelMask.RGBA)]
    [TestCase("lilToon", "_BacklightColorTex", "_UseBacklight", 0f, null, ChannelMask.None)]
    [TestCase("lilToon", "_MainTex", "_Cutoff", 0.5f, null, ChannelMask.RGB)]
    [TestCase("Hidden/lilToonTransparent", "_MainTex", "_AlphaMaskMode", 0f, null, ChannelMask.RGBA)]
    [TestCase("Hidden/lilToonTransparent", "_MainTex", "_AlphaMaskMode", 1f, null, ChannelMask.RGB)]
    [TestCase("Hidden/lilToonTransparent", "_AlphaMask", "_AlphaMaskMode", 0f, null, ChannelMask.None)]
    [TestCase("lilToon", "_AlphaMask", "_AlphaMaskMode", 1f, null, ChannelMask.None)]
    [TestCase("lilToon", "_BaseMap", "_Cutoff", 0.5f, null, ChannelMask.None)]
    public void LilToon_combination(string shader, string property, string gate, float value, string enabled, ChannelMask expected)
    {
        var m = Make(shader, property, (gate, value));
        if (enabled != null) m.SetFloat(enabled, 1f);
        Assert.AreEqual(expected, TextureReadAnalyzer.Read(m, property, null));
    }

    [TestCase("lilToon", "_BumpMap", ChannelMask.R, "_UseBumpMap")]
    [TestCase("lilToon", "_AudioLinkMask", ChannelMask.B, "_UseAudioLink")]
    [TestCase("Hidden/lilToonGem", "_SmoothnessTex", ChannelMask.R, null)]
    [TestCase("Hidden/lilToonRefractionBlur", "_SmoothnessTex", ChannelMask.R, null)]
    public void Channel_is_read(string shader, string property, ChannelMask channel, string enabled)
    {
        var m = Make(shader, property);
        if (enabled != null) m.SetFloat(enabled, 1f);
        if (property == "_AudioLinkMask") m.SetFloat("_AudioLinkUVMode", 4f);
        Assert.AreNotEqual(ChannelMask.None, TextureReadAnalyzer.Read(m, property, null) & channel);
    }

    [Test]
    public void Main2nd_dissolve_glow_is_read()
    {
        var m = Make("lilToon", "_Main2ndDissolveMask", ("_UseMain2ndTex", 1f), ("_Main2ndTexAlphaMode", 0f));
        m.SetColor("_Color2nd", new Color(1, 1, 1, 0));
        m.SetVector("_Main2ndDissolveParams", new Vector4(1, 0, .5f, .1f));
        Assert.AreNotEqual(ChannelMask.None, TextureReadAnalyzer.Read(m, "_Main2ndDissolveMask", null));
    }

    [Test]
    public void Enabled_feature_is_read()
        => Assert.AreNotEqual(ChannelMask.None, TextureReadAnalyzer.Read(Make("lilToon", "_BumpMap", ("_UseBumpMap", 1f), ("_BumpScale", 1f)), "_BumpMap", null));

    [Test]
    public void Animated_gate_counts_as_used()
        => Assert.AreNotEqual(ChannelMask.None, TextureReadAnalyzer.Read(Make("lilToon", "_ShadowBorderMask", ("_UseShadow", 0f)), "_ShadowBorderMask", new HashSet<string> { "_UseShadow" }));

    [Test]
    public void Animated_mask_mode_keeps_alpha()
        => Assert.AreEqual(ChannelMask.RGBA, TextureReadAnalyzer.Read(Make("Hidden/lilToonTransparent", "_MainTex", ("_AlphaMaskMode", 1f)), "_MainTex", new HashSet<string> { "_AlphaMaskMode" }));

    [Test]
    public void Main2nd_with_zero_alpha_is_unused()
    {
        var m = Make("lilToon", "_Main2ndTex", ("_UseMain2ndTex", 1f), ("_Main2ndTexAlphaMode", 0f));
        m.SetColor("_Color2nd", new Color(1, 1, 1, 0));
        Assert.AreEqual(ChannelMask.None, TextureReadAnalyzer.Read(m, "_Main2ndTex", null));
        Assert.AreNotEqual(ChannelMask.None, TextureReadAnalyzer.Read(m, "_Main2ndTex", new HashSet<string> { "_Color2nd" }));
    }

    [Test]
    public void Original_material_is_untouched()
    {
        var m = Make("lilToon", "_ShadowBorderMask", ("_UseShadow", 0f));
        TextureReadAnalyzer.Read(m, "_ShadowBorderMask", null);
        Assert.AreSame(_tex, m.GetTexture("_ShadowBorderMask"));
    }
#endif
}
