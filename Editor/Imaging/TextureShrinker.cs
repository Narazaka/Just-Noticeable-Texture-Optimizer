using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Narazaka.VRChat.Jnto.Editor.Shared;
using Narazaka.VRChat.Jnto.Editor.Sizing;
using Object = UnityEngine.Object;

namespace Narazaka.VRChat.Jnto.Editor.Imaging
{
    /// <summary>
    /// 比較用の縮小版と、ビルドに入れる縮小済みテクスチャを作る。
    /// 圧縮済みでミップがあるテクスチャは、元のミップをそのまま使い再圧縮しない。
    /// </summary>
    public static class TextureShrinker
    {
        const float UniformRange = 4.5f / 255f;

        public static bool Supported(Texture2D t) => BitsPerPixel(t.format) > 0;

        /// <summary>長辺が minSize 以上で、縦横が 4 の倍数のまま使える最大の段。</summary>
        public static int MaxDrop(Texture2D t, int minSize, int maxDrop)
        {
            int drop = 0;
            while (drop < maxDrop)
            {
                int w = t.width >> (drop + 1), h = t.height >> (drop + 1);
                if (Mathf.Max(w, h) < minSize || w % 4 != 0 || h % 4 != 0 || w == 0 || h == 0) break;
                drop++;
            }
            return drop;
        }

        /// <summary>縦横比を保って長辺 longSide 以下にした、4 の倍数の大きさ。</summary>
        public static Vector2Int SizeWithin(Texture2D t, int longSide)
        {
            float scale = Mathf.Min(1f, (float)longSide / Mathf.Max(t.width, t.height));
            int Fit(int v) => scale >= 1f ? v : Mathf.Max(4, Mathf.FloorToInt(v * scale / 4f) * 4);
            return new Vector2Int(Fit(t.width), Fit(t.height));
        }

        /// <summary>全ミップが読み込まれた t。ストリーミングで欠けているときは複製を返す (呼び出し側が破棄)。</summary>
        public static Texture2D FullyLoaded(Texture2D t)
        {
            if (!t.streamingMipmaps || t.loadedMipmapLevel == 0) return t;
            return FromRaw(t, t.width, t.height, t.format, t.mipmapCount, RawData(t), 0);
        }

        /// <summary>比較用の縮小版 (呼び出し側が破棄)。format を渡すと、最上位のミップから縮めてその形式にする。</summary>
        public static Texture Candidate(Texture2D t, int drop, TextureFormat? format = null)
        {
            int w = t.width >> drop, h = t.height >> drop;
            if (format != null)
            {
                var encoded = Encode(t, w, h, format == TextureFormat.DXT1Crunched ? TextureFormat.DXT1 : format.Value, null);
                CopySampler(t, encoded);
                return encoded;
            }
            if (t.mipmapCount <= drop || !SystemInfo.IsFormatSupported(t.graphicsFormat, FormatUsage.Sample))
            {
                var small = JntoShader.Downscale(t, w, h, RenderTextureFormat.ARGB32, ReadWrite(t));
                var rt = new RenderTexture(new RenderTextureDescriptor(w, h, RenderTextureFormat.ARGB32, 0) { sRGB = t.isDataSRGB, useMipMap = true, autoGenerateMips = false });
                Graphics.Blit(small, rt);
                rt.GenerateMips();
                RenderTexture.ReleaseTemporary(small);
                CopySampler(t, rt);
                return rt;
            }
            var o = new Texture2D(w, h, t.graphicsFormat, t.mipmapCount - drop, TextureCreationFlags.MipChain);
            o.Apply(false, true);
            for (int m = 0; m < o.mipmapCount; m++) Graphics.CopyTexture(t, 0, m + drop, o, 0, m);
            CopySampler(t, o);
            return o;
        }

        /// <summary>ビルドに入れる版を作る。元のままでよければ null。changedFormat を渡すとその形式にする。</summary>
        public static Texture2D Build(Texture2D t, int width, int height, ScoreCache cache = null, TextureFormat? changedFormat = null)
        {
            var format = changedFormat ?? OutputFormat(t, width, height);
            if (width == t.width && height == t.height && format == t.format) return null;
            for (int drop = 1; changedFormat == null && format == t.format && !IsCrunched(format) && drop < t.mipmapCount; drop++)
            {
                if (t.width >> drop != width || t.height >> drop != height) continue;
                var raw = RawData(t);
                int offset = 0;
                for (int m = 0; m < drop; m++) offset += MipBytes(t.width >> m, t.height >> m, format);
                return Finish(t, FromRaw(t, width, height, format, t.mipmapCount - drop, raw, offset));
            }
            return Finish(t, Encode(t, width, height, format, cache));
        }

        public static bool IsUniform(Texture2D t, ChannelMask channels)
        {
            var min = Reduce(t, JntoShader.PassMin);
            var max = Reduce(t, JntoShader.PassMax);
            for (int c = 0; c < 4; c++)
                if (((int)channels & (1 << c)) != 0 && max[c] - min[c] > UniformRange) return false;
            return true;
        }

        public static bool IsOpaque(Texture2D t) => Reduce(t, JntoShader.PassMin).a >= 253.5f / 255f;

        /// <summary>ミップ込みの VRAM 使用量。</summary>
        public static long Bytes(int width, int height, TextureFormat format, int mips)
        {
            long sum = 0;
            for (int m = 0; m < mips; m++) sum += MipBytes(width >> m, height >> m, format);
            return sum;
        }

        /// <summary>drop 段縮めて出力したときの VRAM。</summary>
        public static long BytesAt(Texture2D t, int drop, TextureFormat? format = null)
        {
            int width = t.width >> drop, height = t.height >> drop;
            return Bytes(width, height, format ?? OutputFormat(t, width, height), Mathf.Max(1, t.mipmapCount - drop));
        }

        /// <summary>形式を変えないときに出力する形式。PC 向けの無圧縮は BC7 にする。</summary>
        public static TextureFormat OutputFormat(Texture2D t, int width, int height)
            => OutputFormat(t.format, width, height, EditorUserBuildSettings.activeBuildTarget);

        internal static TextureFormat OutputFormat(TextureFormat format, int width, int height, BuildTarget target)
        {
            switch (format)
            {
                case TextureFormat.RGBA32:
                case TextureFormat.ARGB32:
                case TextureFormat.BGRA32:
                case TextureFormat.RGB24:
                    return width % 4 == 0 && height % 4 == 0 && BuildPipeline.GetBuildTargetGroup(target) == BuildTargetGroup.Standalone ? TextureFormat.BC7 : format;
                default:
                    return format;
            }
        }

        static Texture2D Encode(Texture2D t, int width, int height, TextureFormat format, ScoreCache cache)
        {
            ulong key = 0;
            if (cache != null)
            {
                key = ScoreCache.Combine(ScoreCache.ContentHash(t), (ulong)width, (ulong)height, (ulong)format);
                var blob = cache.LoadBlob(key);
                if (blob != null && (IsCrunched(format) || blob.LongLength == Bytes(width, height, format, FullMipCount(width, height))))
                    return FromRaw(t, width, height, format, FullMipCount(width, height), blob, 0);
            }
            var small = JntoShader.Downscale(t, width, height, RenderTextureFormat.ARGB32, ReadWrite(t));
            var o = new Texture2D(width, height, TextureFormat.RGBA32, true, !t.isDataSRGB);
            var active = RenderTexture.active;
            RenderTexture.active = small;
            o.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            RenderTexture.active = active;
            RenderTexture.ReleaseTemporary(small);
            o.Apply(true);
            if (IsBlock(format)) EditorUtility.CompressTexture(o, format, TextureCompressionQuality.Normal);
            else if (format != TextureFormat.RGBA32)
            {
                var converted = new Texture2D(width, height, format, true, !t.isDataSRGB);
                converted.SetPixels32(o.GetPixels32());
                converted.Apply(true);
                Object.DestroyImmediate(o);
                o = converted;
            }
            cache?.StoreBlob(key, o.GetRawTextureData());
            return o;
        }

        static Texture2D FromRaw(Texture2D like, int width, int height, TextureFormat format, int mips, byte[] raw, int offset)
        {
            var o = new Texture2D(width, height, format, mips, !like.isDataSRGB);
            if (IsCrunched(format)) o.LoadRawTextureData(raw);
            else
            {
                var data = o.GetRawTextureData<byte>();
                NativeArray<byte>.Copy(raw, offset, data, 0, data.Length);
            }
            o.Apply(false, false);
            CopySampler(like, o);
            return o;
        }

        static Texture2D Finish(Texture2D like, Texture2D o)
        {
            CopySampler(like, o);
            o.name = like.name;
            var so = new SerializedObject(o);
            so.FindProperty("m_StreamingMipmaps").boolValue = like.streamingMipmaps;
            so.ApplyModifiedPropertiesWithoutUndo();
            SetReadable(o, false);
            return o;
        }

        /// <summary>全ミップの生データ。読み取り不可でも取り出す。</summary>
        public static byte[] RawData(Texture2D t)
        {
            if (t.isReadable) return t.GetRawTextureData();
            if (AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(t)) is TextureImporter)
            {
                var copy = Object.Instantiate(t);
                try
                {
                    SetReadable(copy, true);
                    return copy.GetRawTextureData();
                }
                finally { Object.DestroyImmediate(copy); }
            }
            bool dirty = EditorUtility.IsDirty(t);
            SetReadable(t, true);
            try { return t.GetRawTextureData(); }
            finally
            {
                SetReadable(t, false);
                if (!dirty) EditorUtility.ClearDirty(t);
            }
        }

        static void SetReadable(Texture2D t, bool value)
        {
            var so = new SerializedObject(t);
            so.FindProperty("m_IsReadable").boolValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static Color Reduce(Texture2D t, int pass)
        {
            var material = JntoShader.Material;
            Texture current = t;
            int w = t.width, h = t.height;
            do
            {
                material.SetTexture("_A", current);
                material.SetVector("_Size", new Vector4(w, h));
                w = (w + JntoShader.BlockSize - 1) / JntoShader.BlockSize;
                h = (h + JntoShader.BlockSize - 1) / JntoShader.BlockSize;
                var next = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, ReadWrite(t));
                Graphics.Blit(null, next, material, pass);
                if (current != t) RenderTexture.ReleaseTemporary((RenderTexture)current);
                current = next;
            } while (w > 1 || h > 1);
            var pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false, !t.isDataSRGB);
            var active = RenderTexture.active;
            RenderTexture.active = (RenderTexture)current;
            pixel.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
            RenderTexture.active = active;
            RenderTexture.ReleaseTemporary((RenderTexture)current);
            var c = pixel.GetPixel(0, 0);
            Object.DestroyImmediate(pixel);
            return c;
        }

        static RenderTextureReadWrite ReadWrite(Texture2D t) => t.isDataSRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear;

        static void CopySampler(Texture from, Texture to)
        {
            to.wrapModeU = from.wrapModeU;
            to.wrapModeV = from.wrapModeV;
            to.wrapModeW = from.wrapModeW;
            to.filterMode = from.filterMode;
            to.anisoLevel = from.anisoLevel;
            to.mipMapBias = from.mipMapBias;
        }

        static bool IsCrunched(TextureFormat f) => f == TextureFormat.DXT1Crunched || f == TextureFormat.DXT5Crunched;

        static int FullMipCount(int width, int height) => Mathf.FloorToInt(Mathf.Log(Mathf.Max(width, height), 2) + 0.001f) + 1;

        static int MipBytes(int width, int height, TextureFormat f)
        {
            width = Mathf.Max(1, width);
            height = Mathf.Max(1, height);
            return IsBlock(f) ? (width + 3) / 4 * ((height + 3) / 4) * BitsPerPixel(f) * 2 : width * height * BitsPerPixel(f) / 8;
        }

        static bool IsBlock(TextureFormat f)
        {
            switch (f)
            {
                case TextureFormat.DXT1:
                case TextureFormat.DXT1Crunched:
                case TextureFormat.BC4:
                case TextureFormat.DXT5:
                case TextureFormat.DXT5Crunched:
                case TextureFormat.BC5:
                case TextureFormat.BC7:
                    return true;
                default:
                    return false;
            }
        }

        static int BitsPerPixel(TextureFormat f)
        {
            switch (f)
            {
                case TextureFormat.DXT1:
                case TextureFormat.DXT1Crunched:
                case TextureFormat.BC4:
                    return 4;
                case TextureFormat.DXT5:
                case TextureFormat.DXT5Crunched:
                case TextureFormat.BC5:
                case TextureFormat.BC7:
                case TextureFormat.R8:
                case TextureFormat.Alpha8:
                    return 8;
                case TextureFormat.RGB24:
                    return 24;
                case TextureFormat.RGBA32:
                case TextureFormat.ARGB32:
                case TextureFormat.BGRA32:
                    return 32;
                default:
                    return 0;
            }
        }
    }
}
