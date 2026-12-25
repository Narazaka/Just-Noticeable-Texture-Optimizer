using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Narazaka.VRChat.Jnto.Editor.Shared;

namespace Narazaka.VRChat.Jnto.Editor.Analysis
{
    /// <summary>
    /// 素材の設定の組み合わせから、画像プロパティのどのチャンネルが読まれるかを求める。
    /// lilToon 以外のシェーダーはすべて読まれるものとして扱う。
    /// </summary>
    public static class TextureReadAnalyzer
    {
        static readonly ISet<string> NoAnimation = new HashSet<string>();

        /// <summary>None は未使用。animated はアニメーションで動くプロパティ名 (null なら無し)。</summary>
        public static ChannelMask Read(Material material, string property, ISet<string> animated)
            => ReadAll(material, animated).TryGetValue(property, out var channels) ? channels : ChannelMask.None;

        /// <summary>画像が入っている全プロパティの、読まれるチャンネル。</summary>
        public static Dictionary<string, ChannelMask> ReadAll(Material material, ISet<string> animated)
        {
            var result = new Dictionary<string, ChannelMask>();
            if (material == null || material.shader == null) return result;
            var properties = TextureProperties(material).ToList();
            var isLilToon = LilToonShaderIdentifier.TryGetVariantId(material.shader) != null;
            var unused = isLilToon ? UnusedProperties(material, properties, animated ?? NoAnimation) : null;
            foreach (var p in properties)
            {
                if (!isLilToon) result[p] = ChannelMask.RGBA;
                else if (unused.Contains(p)) result[p] = ChannelMask.None;
                else result[p] = ReadChannels(material, p, animated ?? NoAnimation);
            }
            return result;
        }

        public static IEnumerable<string> TextureProperties(Material material)
        {
            var shader = material.shader;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                if (shader.GetPropertyType(i) != ShaderPropertyType.Texture) continue;
                var name = shader.GetPropertyName(i);
                if (material.GetTexture(name) != null) yield return name;
            }
        }

        public static string Kind(string property)
        {
            if (property.Contains("Bump") && !property.Contains("Mask") || property.Contains("Normal")) return "Normal";
            if (property.Contains("Mask") || property.Contains("Metallic") || property.Contains("Smoothness")) return "Mask";
            if (property.Contains("MatCap")) return "MatCap";
            if (property.Contains("Main") || property.Contains("Color") || property.Contains("Emission") || property == "_OutlineTex" || property == "_BaseMap") return "Color";
            return "Other";
        }

        static HashSet<string> UnusedProperties(Material m, List<string> properties, ISet<string> animated)
        {
            var unused = new HashSet<string> { "_BaseMap", "_BaseColorMap" };
#if JNTO_LILTOON
            var probe = new Material(m);
            try
            {
                lilToon.lilMaterialUtils.RemoveUnusedTextureOnly(probe, m.shader.name.Contains("Lite"), animated.ToArray());
                foreach (var p in properties)
                    if (probe.GetTexture(p) == null) unused.Add(p);
            }
            finally
            {
                Object.DestroyImmediate(probe);
            }
#endif
            // _UseReflection に関係なく読むパスがある
            if (m.shader.name.Contains("Gem") || m.shader.name.Contains("Refraction")) unused.Remove("_SmoothnessTex");
            bool Zero(string name) => !m.HasProperty(name) || m.GetFloat(name) == 0f && !animated.Contains(name);
            bool ZeroIfPresent(string name) => m.HasProperty(name) && Zero(name);
            bool Clear(string color) => m.HasProperty(color) && m.GetColor(color).a == 0f && !animated.Contains(color);
            bool Is(string name, params float[] values) => m.HasProperty(name) && (animated.Contains(name) || values.Contains(m.GetFloat(name)));
            bool NoDissolve(string vector) => !m.HasProperty(vector) || m.GetVector(vector).x == 0f && !animated.Contains(vector);
            var opaque = IsOpaque(m);

            if (!Zero("_UseAudioLink") && (Is("_AudioLinkUVMode", 3f, 4f) || Is("_AudioLinkVertexUVMode", 3f))) unused.Remove("_AudioLinkMask");
            if (opaque || Zero("_AlphaMaskMode")) unused.Add("_AlphaMask");
            if (Zero("_MatCapCustomNormal")) unused.Add("_MatCapBumpMap");
            if (Zero("_MatCap2ndCustomNormal")) unused.Add("_MatCap2ndBumpMap");
            if (Zero("_UseBacklight")) unused.Add("_BacklightColorTex");
            if (Zero("_EmissionUseGrad")) unused.Add("_EmissionGradTex");
            if (Zero("_Emission2ndUseGrad")) unused.Add("_Emission2ndGradTex");
            if (opaque || NoDissolve("_DissolveParams"))
                unused.UnionWith(new[] { "_DissolveMask", "_DissolveNoiseMask" });
            if (ZeroIfPresent("_BumpScale")) unused.Add("_BumpMap");
            if (ZeroIfPresent("_Bump2ndScale")) unused.UnionWith(new[] { "_Bump2ndMap", "_Bump2ndScaleMask" });
            foreach (var layer in new[] { "_MatCap", "_MatCap2nd", "_Emission", "_Emission2nd" })
                if (ZeroIfPresent(layer + "Blend")) unused.UnionWith(properties.Where(p => LayerOf(p) == layer));
            if (Clear("_Color2nd") && Zero("_Main2ndTexAlphaMode") && NoDissolve("_Main2ndDissolveParams")) unused.UnionWith(properties.Where(p => p.StartsWith("_Main2nd")));
            if (Clear("_Color3rd") && Zero("_Main3rdTexAlphaMode") && NoDissolve("_Main3rdDissolveParams")) unused.UnionWith(properties.Where(p => p.StartsWith("_Main3rd")));
            return unused;
        }

        static string LayerOf(string property)
        {
            foreach (var layer in new[] { "_MatCap2nd", "_MatCap", "_Emission2nd", "_Emission" })
                if (property.StartsWith(layer)) return layer;
            return null;
        }

        static ChannelMask ReadChannels(Material m, string property, ISet<string> animated)
        {
            if (!LilToonPropertyCatalog.TryGet(m.shader, property, out var info)) return ChannelMask.RGBA;
            var channels = info.ReadChannels;
            var maskReplacesAlpha = property == "_MainTex" && IsCore(m.shader) && !IsSpecial(m.shader.name)
                && m.HasProperty("_AlphaMaskMode") && m.GetFloat("_AlphaMaskMode") == 1f && !animated.Contains("_AlphaMaskMode");
            if ((property == "_MainTex" || property == "_OutlineTex") && IsOpaque(m) || maskReplacesAlpha) channels &= ChannelMask.RGB;
            return channels;
        }

        /// <summary>透過もくり抜きも行わない描画モードか。分からなければ false。</summary>
        static bool IsOpaque(Material m)
        {
            var name = m.shader.name;
            if (!IsCore(m.shader) || IsSpecial(name)) return false;
            if (name.Contains("Multi")) return m.HasProperty("_TransparentMode") && m.GetFloat("_TransparentMode") == 0f;
            return !name.Contains("Transparent") && !name.Contains("Cutout") && !name.Contains("Overlay");
        }

        static bool IsSpecial(string shaderName)
            => shaderName.Contains("Fur") || shaderName.Contains("Gem") || shaderName.Contains("Refraction") || shaderName.Contains("FakeShadow");

        static bool IsCore(Shader shader)
            => AssetDatabase.GetAssetPath(shader).Replace('\\', '/').Contains("/jp.lilxyzw.liltoon/");
    }
}
