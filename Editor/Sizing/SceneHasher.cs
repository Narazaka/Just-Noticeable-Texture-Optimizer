using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Narazaka.VRChat.Jnto.Editor.Analysis;
using Narazaka.VRChat.Jnto.Editor.Imaging;
using Object = UnityEngine.Object;

namespace Narazaka.VRChat.Jnto.Editor.Sizing
{
    /// <summary>描画結果を決めるもの (形・位置・素材・テクスチャの中身) のハッシュ。</summary>
    sealed class SceneHasher
    {
        readonly RenderStage _stage;
        readonly Dictionary<int, ulong> _geometry = new Dictionary<int, ulong>();
        readonly Dictionary<Material, ulong> _materials = new Dictionary<Material, ulong>();
        readonly Dictionary<Texture, ulong> _textures = new Dictionary<Texture, ulong>();

        public SceneHasher(RenderStage stage) => _stage = stage;

        public ulong Of(SceneState scene)
            => ScoreCache.Combine(scene.Parts.OrderBy(p => p.part).SelectMany(p => p.materials.Select(Of).Prepend(Geometry(p.part))).ToArray());

        public ulong Of(Texture t)
        {
            if (t == null) return 0;
            if (!_textures.TryGetValue(t, out var hash)) _textures[t] = hash = ScoreCache.ContentHash(t);
            return hash;
        }

        ulong Geometry(int part)
        {
            if (_geometry.TryGetValue(part, out var hash)) return hash;
            var mesh = _stage.MeshOf(part);
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                var m = _stage.MatrixOf(part);
                for (int i = 0; i < 16; i++) w.Write((float)Math.Round(m[i], 4));
                if (AssetDatabase.Contains(mesh)) w.Write(AssetHash(mesh));
                else if (!mesh.isReadable) w.Write(ScoreCache.SessionOnlyHash(mesh));
                else
                {
                    foreach (var v in mesh.vertices) Write(w, v);
                    foreach (var v in mesh.normals) Write(w, v);
                    foreach (var c in mesh.colors32) { w.Write(c.r); w.Write(c.g); w.Write(c.b); w.Write(c.a); }
                    for (int channel = 0; channel < 4; channel++)
                    {
                        var uv = new List<Vector2>();
                        mesh.GetUVs(channel, uv);
                        foreach (var v in uv) { w.Write(v.x); w.Write(v.y); }
                    }
                    for (int s = 0; s < mesh.subMeshCount; s++)
                    {
                        w.Write(-1);
                        foreach (var i in mesh.GetIndices(s)) w.Write(i);
                    }
                }
                w.Flush();
                return _geometry[part] = ScoreCache.Hash(stream.ToArray());
            }
        }

        ulong Of(Material m)
        {
            if (m == null) return 0;
            if (_materials.TryGetValue(m, out var hash)) return hash;
            var shader = m.shader;
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream))
            {
                w.Write(shader.name);
                w.Write(AssetHash(shader));
                w.Write(m.renderQueue);
                w.Write(string.Join(" ", m.shaderKeywords.OrderBy(k => k)));
                for (int i = 0; i < shader.GetPropertyCount(); i++)
                {
                    int id = shader.GetPropertyNameId(i);
                    switch (shader.GetPropertyType(i))
                    {
                        case ShaderPropertyType.Texture:
                            w.Write(Of(m.GetTexture(id)));
                            if ((shader.GetPropertyFlags(i) & ShaderPropertyFlags.NoScaleOffset) != 0) break;
                            var scale = m.GetTextureScale(id);
                            var offset = m.GetTextureOffset(id);
                            w.Write(scale.x); w.Write(scale.y); w.Write(offset.x); w.Write(offset.y);
                            break;
                        case ShaderPropertyType.Color:
                        case ShaderPropertyType.Vector:
                            var v = m.GetVector(id);
                            w.Write(v.x); w.Write(v.y); w.Write(v.z); w.Write(v.w);
                            break;
                        case ShaderPropertyType.Int:
                            w.Write(m.GetInteger(id));
                            break;
                        default:
                            w.Write(m.GetFloat(id));
                            break;
                    }
                }
                w.Flush();
                return _materials[m] = ScoreCache.Hash(stream.ToArray());
            }
        }

        static ulong AssetHash(Object asset)
            => AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out var guid, out long localId)
                ? ScoreCache.Hash($"{guid}:{localId}:{AssetDatabase.GetAssetDependencyHash(AssetDatabase.GUIDToAssetPath(guid))}")
                : ScoreCache.SessionOnlyHash(asset);

        static void Write(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
    }
}
