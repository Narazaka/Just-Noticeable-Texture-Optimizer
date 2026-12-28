using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Narazaka.VRChat.Jnto.Editor.Imaging;
using Narazaka.VRChat.Jnto.Editor.Shared;
using Narazaka.VRChat.Jnto.Editor.Sizing;

[Category("GPU")]
public class TextureShrinkerTests
{
    readonly System.Collections.Generic.List<Object> _trash = new System.Collections.Generic.List<Object>();

    [TearDown]
    public void Cleanup()
    {
        foreach (var o in _trash) if (o) Object.DestroyImmediate(o, true);
        _trash.Clear();
    }

    T Keep<T>(T o) where T : Object { if (o) _trash.Add(o); return o; }

    Texture2D Noise(int w, int h, TextureFormat format, bool mips = true, bool linear = false)
    {
        var t = Keep(new Texture2D(w, h, TextureFormat.RGBA32, mips, linear));
        var random = new System.Random(1);
        t.SetPixels32(Enumerable.Range(0, w * h).Select(_ => new Color32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256))).ToArray());
        t.Apply(mips);
        if (format != TextureFormat.RGBA32) EditorUtility.CompressTexture(t, format, TextureCompressionQuality.Fast);
        return t;
    }

    [TestCase(TextureFormat.DXT5, 64, TextureFormat.DXT1)]
    [TestCase(TextureFormat.DXT1, 32, TextureFormat.BC7)]
    public void Build_changes_the_format(TextureFormat from, int size, TextureFormat to)
    {
        var t = Noise(64, 64, from);
        var o = Keep(TextureShrinker.Build(t, size, size, null, to));
        Assert.AreEqual((size, size, to), (o.width, o.height, o.format));
        var candidate = Keep((Texture2D)TextureShrinker.Candidate(t, size == 64 ? 0 : 1, to));
        CollectionAssert.AreEqual(TextureShrinker.RawData(candidate), TextureShrinker.RawData(o), "判定に使う版と出力が同じ");
    }

    [Test]
    public void Opacity_ignores_compression_noise()
    {
        var t = Keep(new Texture2D(64, 64, TextureFormat.RGBA32, false));
        t.SetPixels32(Enumerable.Range(0, 64 * 64).Select(i => new Color32((byte)i, 0, 0, (byte)(i % 2 == 0 ? 255 : 254))).ToArray());
        t.Apply();
        Assert.IsTrue(TextureShrinker.IsOpaque(t));
        t.SetPixel(33, 7, new Color(1f, 1f, 1f, .9f));
        t.Apply();
        Assert.IsFalse(TextureShrinker.IsOpaque(t));
    }

    [TestCase(TextureFormat.DXT1)]
    [TestCase(TextureFormat.DXT5)]
    [TestCase(TextureFormat.BC7)]
    public void Build_keeps_compressed_mips(TextureFormat format)
    {
        var t = Noise(64, 64, format);
        var o = Keep(TextureShrinker.Build(t, 32, 32));
        var expected = t.GetRawTextureData().Skip((int)TextureShrinker.Bytes(64, 64, format, 1)).ToArray();
        Assert.AreEqual((32, 32, format, 6), (o.width, o.height, o.format, o.mipmapCount));
        CollectionAssert.AreEqual(expected, TextureShrinker.RawData(o));
    }

    [Test]
    public void Build_copies_settings()
    {
        var t = Noise(64, 64, TextureFormat.DXT1, linear: true);
        t.name = "source";
        t.wrapModeU = TextureWrapMode.Mirror;
        t.wrapModeV = TextureWrapMode.Clamp;
        t.filterMode = FilterMode.Point;
        t.anisoLevel = 7;
        var o = Keep(TextureShrinker.Build(t, 32, 32));
        Assert.AreEqual(("source", TextureWrapMode.Mirror, TextureWrapMode.Clamp, FilterMode.Point, 7, false), (o.name, o.wrapModeU, o.wrapModeV, o.filterMode, o.anisoLevel, o.isDataSRGB));
        Assert.IsFalse(o.isReadable);
    }

    [Test]
    public void Build_result_survives_saving()
    {
        const string path = "Assets/__jnto_test.asset";
        var o = TextureShrinker.Build(Noise(64, 64, TextureFormat.DXT5), 32, 32);
        var before = TextureShrinker.RawData(o);
        try
        {
            AssetDatabase.CreateAsset(o, path);
            AssetDatabase.SaveAssets();
            Resources.UnloadAsset(o);
            CollectionAssert.AreEqual(before, TextureShrinker.RawData(AssetDatabase.LoadAssetAtPath<Texture2D>(path)));
        }
        finally { AssetDatabase.DeleteAsset(path); }
    }

    [Test]
    public void Build_handles_texture_without_cpu_data()
    {
        var t = Noise(64, 64, TextureFormat.DXT1);
        t.Apply(false, true);
        var o = Keep(TextureShrinker.Build(t, 32, 32));
        Assert.AreEqual((32, 32, TextureFormat.DXT1), (o.width, o.height, o.format));
        Assert.Greater(TextureShrinker.RawData(o).Distinct().Count(), 16);
    }

    [TestCase(BuildTarget.StandaloneWindows64, TextureFormat.BC7)]
    [TestCase(BuildTarget.Android, TextureFormat.RGBA32)]
    [TestCase(BuildTarget.iOS, TextureFormat.RGBA32)]
    public void Uncompressed_becomes_BC7_only_for_PC(BuildTarget target, TextureFormat expected)
        => Assert.AreEqual(expected, TextureShrinker.OutputFormat(TextureFormat.RGBA32, 64, 64, target));

    [Test]
    public void Build_compresses_uncompressed_to_BC7()
    {
        var o = Keep(TextureShrinker.Build(Noise(64, 64, TextureFormat.RGBA32), 64, 64));
        Assert.AreEqual((64, 64, TextureFormat.BC7), (o.width, o.height, o.format));
        Assert.IsNull(TextureShrinker.Build(Noise(30, 30, TextureFormat.RGBA32), 30, 30));
    }

    [Test]
    public void Build_recompresses_crunched_and_caches()
    {
        var directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            var t = Noise(256, 256, TextureFormat.DXT1Crunched);
            var cache = ScoreCache.Load(directory);
            var o = Keep(TextureShrinker.Build(t, 128, 128, cache));
            Assert.AreEqual((128, 128, TextureFormat.DXT1Crunched), (o.width, o.height, o.format));
            Assert.AreEqual(1, Directory.GetFiles(Path.Combine(directory, "blobs")).Length);
            CollectionAssert.AreEqual(TextureShrinker.RawData(o), TextureShrinker.RawData(Keep(TextureShrinker.Build(t, 128, 128, cache))));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Test]
    public void Broken_cache_file_is_rebuilt()
    {
        var directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            var t = Noise(64, 64, TextureFormat.RGBA32);
            var expected = TextureShrinker.RawData(Keep(TextureShrinker.Build(t, 32, 32, ScoreCache.Load(directory))));
            var file = Directory.GetFiles(Path.Combine(directory, "blobs")).Single();
            File.WriteAllBytes(file, File.ReadAllBytes(file).Take(100).ToArray());
            CollectionAssert.AreEqual(expected, TextureShrinker.RawData(Keep(TextureShrinker.Build(t, 32, 32, ScoreCache.Load(directory)))));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Test]
    public void Single_channel_without_mips_survives_the_cache()
    {
        var directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            var t = Keep(new Texture2D(64, 64, TextureFormat.R8, false, true));
            t.SetPixels32(Enumerable.Range(0, 4096).Select(i => new Color32((byte)(i / 64 * 4), 0, 0, 255)).ToArray());
            t.Apply();
            var cache = ScoreCache.Load(directory);
            var first = Keep(TextureShrinker.Build(t, 32, 32, cache));
            Assert.AreEqual((32, TextureFormat.R8), (first.width, first.format));
            var data = TextureShrinker.RawData(first);
            Assert.AreEqual(4 * 31, data[31 * 32] / 2, 3);
            CollectionAssert.AreEqual(data, TextureShrinker.RawData(Keep(TextureShrinker.Build(t, 32, 32, cache))));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Test]
    public void Generated_assets_with_same_content_share_a_hash()
    {
        const string a = "Assets/__jnto_a.asset", b = "Assets/__jnto_b.asset";
        try
        {
            var t = Noise(64, 64, TextureFormat.DXT1);
            AssetDatabase.CreateAsset(Object.Instantiate(t), a);
            AssetDatabase.CreateAsset(Object.Instantiate(t), b);
            Assert.AreEqual(ScoreCache.ContentHash(AssetDatabase.LoadAssetAtPath<Texture2D>(a)), ScoreCache.ContentHash(AssetDatabase.LoadAssetAtPath<Texture2D>(b)));
        }
        finally
        {
            AssetDatabase.DeleteAsset(a);
            AssetDatabase.DeleteAsset(b);
        }
    }

    [Test]
    public void Two_caches_keep_each_others_scores()
    {
        var directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            ScoreCache a = ScoreCache.Load(directory), b = ScoreCache.Load(directory);
            a.Set(1, 1f);
            a.Save();
            b.Set(2, 2f);
            b.Save();
            var merged = ScoreCache.Load(directory);
            Assert.IsTrue(merged.TryGet(1, out _) && merged.TryGet(2, out _));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Test]
    public void Build_without_mips()
    {
        var o = Keep(TextureShrinker.Build(Noise(64, 64, TextureFormat.DXT1, mips: false), 32, 32));
        Assert.AreEqual((32, 32, TextureFormat.DXT1), (o.width, o.height, o.format));
    }

    [Test]
    public void Build_returns_null_when_nothing_changes() => Assert.IsNull(TextureShrinker.Build(Noise(64, 64, TextureFormat.DXT1), 64, 64));

    [TestCase(4096, 4096, 128, 5, 5)]
    [TestCase(1024, 1024, 128, 5, 3)]
    [TestCase(4096, 2048, 32, 99, 7)]
    [TestCase(36, 36, 4, 5, 0)]
    [TestCase(128, 128, 128, 5, 0)]
    public void MaxDrop_limits(int w, int h, int min, int max, int expected)
        => Assert.AreEqual(expected, TextureShrinker.MaxDrop(Keep(new Texture2D(w, h, TextureFormat.R8, false)), min, max));

    [Test]
    public void SizeWithin_keeps_multiple_of_four()
    {
        Assert.AreEqual(new Vector2Int(32, 16), TextureShrinker.SizeWithin(Keep(new Texture2D(4096, 2048, TextureFormat.R8, false)), 32));
        Assert.AreEqual(new Vector2Int(32, 20), TextureShrinker.SizeWithin(Keep(new Texture2D(1000, 700, TextureFormat.R8, false)), 32));
        Assert.AreEqual(new Vector2Int(20, 10), TextureShrinker.SizeWithin(Keep(new Texture2D(20, 10, TextureFormat.R8, false)), 32));
    }

    Texture2D Solid(Color32 c, System.Action<Color32[]> edit = null)
    {
        var t = Keep(new Texture2D(256, 256, TextureFormat.RGBA32, false));
        var px = Enumerable.Repeat(c, 256 * 256).ToArray();
        edit?.Invoke(px);
        t.SetPixels32(px);
        t.Apply();
        return t;
    }

    [Test]
    public void Uniform_looks_only_at_read_channels()
    {
        var alphaVaries = Solid(new Color32(255, 255, 255, 255), px => px[777].a = 0);
        Assert.IsTrue(TextureShrinker.IsUniform(alphaVaries, ChannelMask.RGB));
        Assert.IsFalse(TextureShrinker.IsUniform(alphaVaries, ChannelMask.RGBA));
    }

    [TestCase(20, false)]
    [TestCase(5, false)]
    [TestCase(4, true)]
    public void Uniform_tolerance(int delta, bool expected)
        => Assert.AreEqual(expected, TextureShrinker.IsUniform(Solid(new Color32(100, 100, 100, 255), px => px[65535].g = (byte)(100 + delta)), ChannelMask.RGBA));

    [Test]
    public void FullyLoaded_returns_same_when_complete()
    {
        var t = Noise(64, 64, TextureFormat.DXT1);
        Assert.AreSame(t, TextureShrinker.FullyLoaded(t));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Candidate_has_requested_size(bool mips)
    {
        var o = Keep(TextureShrinker.Candidate(Noise(64, 64, TextureFormat.DXT1, mips), 2));
        Assert.AreEqual((16, 16), (o.width, o.height));
    }

    [Test]
    public void Candidate_accepts_formats_the_gpu_cannot_sample()
    {
        var t = Keep(new Texture2D(64, 64, TextureFormat.RGB24, true));
        t.Apply();
        var o = Keep(TextureShrinker.Candidate(t, 1));
        Assert.AreEqual((32, 32), (o.width, o.height));
    }
}
