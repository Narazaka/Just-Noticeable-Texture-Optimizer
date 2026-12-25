using UnityEditor;
using UnityEngine;

namespace Narazaka.VRChat.Jnto.Editor.Imaging
{
    static class JntoShader
    {
        public const int BlockSize = 16;
        public const int PassDifference = 0;
        public const int PassMin = 1;
        public const int PassMax = 2;
        public const int PassDownscale = 3;
        public const int PassAverage4 = 4;
        public const int PassCopy = 5;
        public const int PassDetail = 6;

        static Material _material;

        public static Material Material
        {
            get
            {
                if (_material == null)
                    _material = new Material(AssetDatabase.LoadAssetAtPath<Shader>("Packages/net.narazaka.vrchat.jnto/Editor/Imaging/Jnto.shader")) { hideFlags = HideFlags.HideAndDontSave };
                return _material;
            }
        }

        /// <summary>src を 2:1 ずつ width×height まで縮めた一時 RenderTexture を返す。</summary>
        public static RenderTexture Downscale(Texture src, int width, int height, RenderTextureFormat format, RenderTextureReadWrite readWrite)
        {
            Texture current = src;
            int w = src.width, h = src.height;
            do
            {
                w = Mathf.Max(width, w / 2);
                h = Mathf.Max(height, h / 2);
                var next = RenderTexture.GetTemporary(w, h, 0, format, readWrite);
                Graphics.Blit(current, next, Material, PassDownscale);
                if (current != src) RenderTexture.ReleaseTemporary((RenderTexture)current);
                current = next;
            } while (w != width || h != height);
            return (RenderTexture)current;
        }
    }
}
