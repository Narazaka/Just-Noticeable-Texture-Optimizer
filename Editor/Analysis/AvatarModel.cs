using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Narazaka.VRChat.Jnto.Editor.Imaging;
using Narazaka.VRChat.Jnto.Editor.Shared;
using Object = UnityEngine.Object;

namespace Narazaka.VRChat.Jnto.Editor.Analysis
{
    /// <summary>1 つの状態で、あるテクスチャを使う部位と素材。</summary>
    public sealed class SceneState
    {
        public readonly List<(int part, Material[] materials)> Parts = new List<(int, Material[])>();
    }

    public sealed class AvatarPart
    {
        public Renderer Renderer;
        /// <summary>RenderStage での番号。描けない部位は -1。</summary>
        public int Id;
        /// <summary>普段の素材 (収集した時点の写し)。</summary>
        public Material[] Materials;
        /// <summary>普段の素材と、アニメーションで差し替わる・見えるようになる素材の組。</summary>
        public readonly List<Material[]> Variants = new List<Material[]>();
        /// <summary>アニメーションで動く素材プロパティ名。</summary>
        public readonly HashSet<string> Animated = new HashSet<string>();
    }

    public sealed class TextureUse
    {
        public Texture2D Texture;
        /// <summary>どれかの状態で読まれうるチャンネル。None なら未使用。</summary>
        public ChannelMask Read;
        public readonly SortedSet<string> Kinds = new SortedSet<string>();
        public readonly HashSet<Renderer> Renderers = new HashSet<Renderer>();
        public readonly List<SceneState> Scenes = new List<SceneState>();
        /// <summary>メッシュ以外 (パーティクルなど) からも使われる。</summary>
        public bool OutsideMesh;
        /// <summary>使われうるが、使われる状態を 1 つも作れない。</summary>
        public bool Undecided => Read != ChannelMask.None && Scenes.Count == 0;
    }

    /// <summary>アバターの部位と、テクスチャが使われる状態の一覧。</summary>
    public sealed class AvatarModel : IDisposable
    {
        public readonly RenderStage Stage;
        public readonly List<AvatarPart> Parts = new List<AvatarPart>();

        readonly Dictionary<Texture2D, TextureUse> _textures = new Dictionary<Texture2D, TextureUse>();
        readonly Dictionary<(Material, AvatarPart), Dictionary<string, ChannelMask>> _possibleReads = new Dictionary<(Material, AvatarPart), Dictionary<string, ChannelMask>>();
        readonly Dictionary<Material, Dictionary<string, ChannelMask>> _reads = new Dictionary<Material, Dictionary<string, ChannelMask>>();
        readonly Dictionary<Material, Material> _snapshots = new Dictionary<Material, Material>();
        readonly List<Material> _ownedMaterials = new List<Material>();
        readonly IReadOnlyList<ClipEdits> _clips;
        readonly Dictionary<Renderer, AvatarPart> _partOf;

        public IReadOnlyCollection<TextureUse> Textures => _textures.Values;

        public AvatarModel(GameObject root, IReadOnlyList<ClipEdits> clips)
        {
            Stage = new RenderStage(root.transform) { HipHeight = HipHeightOf(root) };
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (IsEditorOnly(r.transform, root.transform)) continue;
                var part = new AvatarPart { Renderer = r, Id = Stage.Add(r), Materials = r.sharedMaterials.Select(Snapshot).ToArray() };
                part.Variants.Add(part.Materials);
                Parts.Add(part);
            }
            _clips = clips;
            _partOf = Parts.ToDictionary(p => p.Renderer);
            foreach (var clip in clips)
                foreach (var (renderer, property, _) in clip.Values)
                    if (_partOf.TryGetValue(renderer, out var part)) part.Animated.Add(BaseName(property));

            CollectBase();
            foreach (var clip in clips) CollectClip(clip);
        }

        public void Dispose()
        {
            foreach (var m in _ownedMaterials.Concat(_snapshots.Values)) Object.DestroyImmediate(m);
            Stage.Dispose();
        }

        static float HipHeightOf(GameObject root)
        {
            if (!root.TryGetComponent<Animator>(out var animator) || !animator.isHuman) return 0f;
            var leg = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            return leg == null ? 0f : (Quaternion.Inverse(root.transform.rotation) * (leg.position - root.transform.position)).y;
        }

        /// <summary>
        /// texture を使う部位の素材の数値を動かすクリップごとの状態。
        /// 普段は見た目に出ないテクスチャが、動かした状態で現れるかを調べるのに使う。
        /// </summary>
        public IEnumerable<SceneState> AnimatedScenes(Texture2D texture)
        {
            foreach (var clip in _clips)
            {
                var scene = new SceneState();
                foreach (var values in clip.Values.ToLookup(v => v.renderer))
                {
                    if (!_partOf.TryGetValue(values.Key, out var part) || part.Id < 0) continue;
                    var materials = Apply(part, clip);
                    if (materials.Any(m => m != null && Reads(m, texture))) scene.Parts.Add((part.Id, materials));
                }
                if (scene.Parts.Count > 0) yield return scene;
            }
        }

        /// <summary>texture が入っている素材を、読まれるかどうかに関係なく部位ごとに描く状態。</summary>
        public IEnumerable<SceneState> ScenesContaining(Texture2D texture)
        {
            foreach (var part in Parts)
            {
                if (part.Id < 0) continue;
                foreach (var materials in part.Variants)
                {
                    if (!materials.Any(m => m != null && TexturesOf(m).Contains(texture))) continue;
                    var scene = new SceneState();
                    scene.Parts.Add((part.Id, materials));
                    yield return scene;
                }
            }
        }

        void CollectBase()
        {
            var scenes = new Dictionary<Texture2D, SceneState>();
            foreach (var part in Parts)
            {
                foreach (var m in Distinct(part.Materials))
                    foreach (var use in Register(part, m))
                        if (part.Id >= 0 && Reads(m, use.Texture)) AddPart(scenes, use, part, part.Materials);
            }
        }

        void CollectClip(ClipEdits clip)
        {
            var scenes = new Dictionary<Texture2D, SceneState>();
            var swaps = clip.Swaps.ToLookup(s => s.renderer);
            foreach (var renderer in clip.Swaps.Select(s => s.renderer).Union(clip.Values.Select(v => v.renderer)))
            {
                if (!_partOf.TryGetValue(renderer, out var part)) continue;
                foreach (var (_, slot, material) in swaps[renderer])
                    if (slot < part.Materials.Length) Register(part, Snapshot(material));
                if (part.Id < 0) continue;
                bool changesReads = part.Materials.Any(m => m != null && HasHiddenTexture(m, part));
                if (!swaps[renderer].Any() && !changesReads) continue;

                var edited = Apply(part, clip);
                bool used = swaps[renderer].Any();
                for (int i = 0; i < edited.Length; i++)
                {
                    if (edited[i] == null) continue;
                    bool swapped = swaps[renderer].Any(s => s.slot == i);
                    foreach (var texture in TexturesOf(edited[i]))
                    {
                        if (!Reads(edited[i], texture) || !swapped && Reads(part.Materials[i], texture)) continue;
                        AddPart(scenes, _textures[texture], part, edited);
                        used = true;
                    }
                }
                if (used) part.Variants.Add(edited);
            }
        }

        /// <summary>クリップの差し替えと数値を加えた、部位の素材。</summary>
        Material[] Apply(AvatarPart part, ClipEdits clip)
        {
            var materials = (Material[])part.Materials.Clone();
            foreach (var (renderer, slot, material) in clip.Swaps)
                if (renderer == part.Renderer && slot < materials.Length) materials[slot] = Snapshot(material);
            var values = clip.Values.Where(v => v.renderer == part.Renderer).ToList();
            return materials.Select(m => m == null ? null : WithValues(m, values)).ToArray();
        }

        /// <summary>計算中に編集されても影響を受けないよう、素材は写しを使う。</summary>
        Material Snapshot(Material m)
        {
            if (m == null || m.shader == null) return null;
            if (!_snapshots.TryGetValue(m, out var copy)) _snapshots[m] = copy = new Material(m) { hideFlags = HideFlags.HideAndDontSave };
            return copy;
        }

        /// <summary>素材のテクスチャを登録し、対応する TextureUse を返す。</summary>
        List<TextureUse> Register(AvatarPart part, Material m)
        {
            var uses = new List<TextureUse>();
            if (m == null) return uses;
            if (!_possibleReads.TryGetValue((m, part), out var reads))
                _possibleReads[(m, part)] = reads = TextureReadAnalyzer.ReadAll(m, part.Animated);
            foreach (var kv in reads)
            {
                if (!(m.GetTexture(kv.Key) is Texture2D t)) continue;
                if (!_textures.TryGetValue(t, out var use)) _textures[t] = use = new TextureUse { Texture = t };
                use.Read |= kv.Value;
                use.Kinds.Add(TextureReadAnalyzer.Kind(kv.Key));
                use.Renderers.Add(part.Renderer);
                if (part.Id < 0) use.OutsideMesh = true;
                if (!uses.Contains(use)) uses.Add(use);
            }
            return uses;
        }

        /// <summary>普段は読まれないが、アニメーション次第で読まれうるテクスチャがあるか。</summary>
        bool HasHiddenTexture(Material m, AvatarPart part)
            => _possibleReads[(m, part)].Any(kv => kv.Value != ChannelMask.None && ReadsOf(m)[kv.Key] == ChannelMask.None);

        Dictionary<string, ChannelMask> ReadsOf(Material m)
        {
            if (!_reads.TryGetValue(m, out var reads)) _reads[m] = reads = TextureReadAnalyzer.ReadAll(m, null);
            return reads;
        }

        bool Reads(Material m, Texture2D texture)
            => m != null && ReadsOf(m).Any(kv => kv.Value != ChannelMask.None && m.GetTexture(kv.Key) == texture);

        IEnumerable<Texture2D> TexturesOf(Material m) => ReadsOf(m).Keys.Select(p => m.GetTexture(p) as Texture2D).Where(t => t != null).Distinct();

        Material WithValues(Material m, IEnumerable<(Renderer, string property, float value)> values)
        {
            Material edited = null;
            foreach (var (_, property, value) in values)
            {
                var name = BaseName(property);
                if (!m.HasProperty(name)) continue;
                if (edited == null) _ownedMaterials.Add(edited = new Material(m) { hideFlags = HideFlags.HideAndDontSave });
                if (name == property) edited.SetFloat(name, value);
                else
                {
                    var v = edited.GetVector(name);
                    v["xyzwrgba".IndexOf(property[property.Length - 1]) % 4] = value;
                    edited.SetVector(name, v);
                }
            }
            return edited != null ? edited : m;
        }

        static void AddPart(Dictionary<Texture2D, SceneState> scenes, TextureUse use, AvatarPart part, Material[] materials)
        {
            if (!scenes.TryGetValue(use.Texture, out var scene))
            {
                scenes[use.Texture] = scene = new SceneState();
                use.Scenes.Add(scene);
            }
            if (scene.Parts.All(p => p.part != part.Id)) scene.Parts.Add((part.Id, materials));
        }

        static IEnumerable<Material> Distinct(Material[] materials) => materials.Where(m => m != null).Distinct();

        static string BaseName(string property)
        {
            int dot = property.LastIndexOf('.');
            return dot < 0 ? property : property.Substring(0, dot);
        }

        static bool IsEditorOnly(Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent)
                if (t.CompareTag("EditorOnly")) return true;
            return false;
        }
    }
}
