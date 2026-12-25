using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Narazaka.VRChat.Jnto.Editor.Analysis;
using Narazaka.VRChat.Jnto.Editor.Imaging;
using Narazaka.VRChat.Jnto.Editor.Resolution;
using Narazaka.VRChat.Jnto.Editor.Shared;
using Object = UnityEngine.Object;

namespace Narazaka.VRChat.Jnto.Editor.Sizing
{
    /// <summary>
    /// テクスチャごとに、縮めても違いが見えない最小の大きさを選ぶ。
    /// Run を最後まで進めると Decisions がそろう。
    /// </summary>
    public sealed class TextureSizer : IDisposable
    {
        const ulong AlgorithmVersion = 4;
        const int VisibleMinSize = 128;
        const int VisibleMaxDrop = 5;
        const int HiddenSize = 32;
        const int UndecidedSize = 256;
        const float NoEffect = 0.1f;
        /// <summary>1MB 減らすのと引き換えにしてよい違いの増え方。しきい値に対する割合。</summary>
        const float WorthPerMegabyte = 0.5f;
        const int KeptReferences = 2;
        const ulong BlackTag = 1000;
        const ulong WhiteTag = 1001;
        const ulong UniformTag = 1002;
        const ulong SameTag = 1003;

        readonly AvatarModel _model;
        readonly SceneHasher _hasher;
        readonly ScoreCache _cache;
        readonly Dictionary<Renderer, float> _thresholds = new Dictionary<Renderer, float>();
        readonly HashSet<Texture> _excludedTextures = new HashSet<Texture>();
        readonly HashSet<Renderer> _excludedRenderers = new HashSet<Renderer>();
        readonly Renderer _face;
        readonly List<TextureDecision> _decisions = new List<TextureDecision>();
        readonly Dictionary<(Texture2D, int), float> _scores = new Dictionary<(Texture2D, int), float>();
        readonly List<(ulong key, Shots shots)> _references = new List<(ulong, Shots)>();
        readonly Dictionary<ulong, Texture2D> _solids = new Dictionary<ulong, Texture2D>();
        readonly Dictionary<Texture2D, Texture2D> _loaded = new Dictionary<Texture2D, Texture2D>();

        public IReadOnlyList<TextureDecision> Decisions => _decisions;
        public int Total => _model.Textures.Count + _model.Parts.Count;
        public int Processed { get; private set; }
        /// <summary>キャッシュに無く、実際に描いた回数。</summary>
        public int Rendered { get; private set; }

        public TextureSizer(GameObject root, IReadOnlyList<ClipEdits> clips, ScoreCache cache)
        {
            _cache = cache;
            _model = new AvatarModel(root, clips);
            _hasher = new SceneHasher(_model.Stage);
            foreach (var part in _model.Parts)
            {
                var preset = SettingsResolver.Resolve(part.Renderer.transform);
                if (preset != null) _thresholds[part.Renderer] = Threshold(preset.Value);
            }
            foreach (var o in root.GetComponentsInChildren<TextureOptimizer>(true).SelectMany(c => c.ExcludeList))
            {
                if (o is Texture t) _excludedTextures.Add(ObjectRegistry.GetReference(t).Object is Texture original ? original : t);
                var target = o is GameObject g ? g : o is Component c ? c.gameObject : null;
                if (target != null) _excludedRenderers.UnionWith(target.GetComponentsInChildren<Renderer>(true));
            }
            if (root.TryGetComponent<VRCAvatarDescriptor>(out var descriptor)) _face = descriptor.VisemeSkinnedMesh;
        }

        public void Dispose()
        {
            foreach (var (_, shots) in _references) shots.Dispose();
            foreach (var t in _solids.Values.Concat(_loaded.Values)) Object.DestroyImmediate(t);
            _model.Dispose();
        }

        public static float Threshold(QualityPreset preset)
        {
            switch (preset)
            {
                case QualityPreset.Low: return 4.3f;
                case QualityPreset.High: return 1.2f;
                case QualityPreset.Ultra: return 0.6f;
                default: return 2.15f;
            }
        }

        /// <summary>テクスチャ 1 枚、または部位 1 つごとに区切って進める。</summary>
        public IEnumerator Run()
        {
            foreach (var use in _model.Textures.ToList())
            {
                if (use.Renderers.Any(_thresholds.ContainsKey)) _decisions.Add(Decide(use));
                Processed++;
                yield return null;
            }
            var byTexture = _decisions.ToDictionary(d => d.Texture);
            AlignMasks(byTexture);
            var pending = new Queue<AvatarPart>(_model.Parts.Where(p => p.Id >= 0));
            Processed += _model.Parts.Count - pending.Count;
            int first = pending.Count;
            while (pending.Count > 0)
            {
                var part = pending.Dequeue();
                foreach (var changed in part.Variants.SelectMany(m => CheckTogether(part, m, byTexture)).Distinct().ToList())
                    foreach (var other in _model.Parts)
                        if (other != part && other.Id >= 0 && !pending.Contains(other) && TexturesOf(other.Variants.SelectMany(m => m)).Contains(changed)) pending.Enqueue(other);
                if (first-- > 0) Processed++;
                yield return null;
            }
        }

        TextureDecision Decide(TextureUse use)
        {
            var t = use.Texture;
            if (_excludedTextures.Contains(t) || ObjectRegistry.GetReference(t).Object is Texture original && _excludedTextures.Contains(original) || use.Renderers.Overlaps(_excludedRenderers)) return Keep(use, DecisionReason.Excluded);
            if (_face != null && use.Renderers.Contains(_face)) return Keep(use, DecisionReason.Face);
            if (!TextureShrinker.Supported(t)) return Keep(use, DecisionReason.Unsupported);

            var scenes = (IReadOnlyList<SceneState>)use.Scenes;
            var read = use.Read;
            if (read == ChannelMask.None)
            {
                scenes = _model.ScenesContaining(t).ToList();
                if (!HasEffect(scenes, t)) return Within(use, HiddenSize, DecisionReason.Unused);
                read = ChannelMask.RGBA;
            }
            if (IsUniform(t, read)) return Within(use, HiddenSize, DecisionReason.Uniform);
            if (scenes.Count == 0) return Dropped(use, TextureShrinker.MaxDrop(t, UndecidedSize, int.MaxValue), 0f, DecisionReason.Undecided);

            float threshold = ThresholdOf(use);
            int limit = TextureShrinker.MaxDrop(t, VisibleMinSize, VisibleMaxDrop);
            int undecidedDrop = TextureShrinker.MaxDrop(t, UndecidedSize, int.MaxValue);
            if (use.OutsideMesh) limit = Mathf.Min(limit, undecidedDrop);
            var (best, difference, reason) = Choose(scenes, t, limit, threshold);
            if (limit == 0 || best < limit || HasEffect(scenes, t)) return Dropped(use, best, difference, reason);

            var animated = _model.AnimatedScenes(t).Where(s => HasEffect(new[] { s }, t)).ToList();
            if (animated.Count == 0) return Dropped(use, Mathf.Min(best, undecidedDrop), difference, DecisionReason.Undecided);
            (best, difference, reason) = Choose(animated, t, limit, threshold);
            return Dropped(use, best, difference, reason);
        }

        /// <summary>どの状態でも違いが見えず、違いの増え方に見合う容量が減る最大の段。大きく減る段だけは、しきい値を少し超えてもよい。</summary>
        (int drop, float difference, DecisionReason reason) Choose(IReadOnlyList<SceneState> scenes, Texture2D t, int limit, float threshold)
        {
            float difference = 0f;
            using (var candidates = new CandidateSet(x => (Texture2D)FullyLoaded(x)))
                for (int drop = 1; drop <= limit; drop++)
                {
                    float score = 0f, saved = SavedMegabytes(t, drop - 1, drop), visible = threshold + WorthExcess(threshold, saved);
                    foreach (var scene in scenes)
                        if (score < visible) score = Mathf.Max(score, Score(scene, t, (ulong)drop, () => candidates.Get(t, drop)));
                    _scores[(t, drop)] = score;
                    if (score >= visible) return (drop - 1, difference, DecisionReason.VisibleDifference);
                    if (score - difference >= saved * WorthPerMegabyte * threshold) return (drop - 1, difference, DecisionReason.LittleSaving);
                    difference = score;
                }
            return (limit, difference, DecisionReason.SmallestTried);
        }

        /// <summary>
        /// 色のテクスチャより 2 段以上粗く、見た目に効いているマスクを、色の 1 段下まで戻す。
        /// 粗いマスクは色の境目からはみ出し、線や文字に縁がついて見える。
        /// </summary>
        void AlignMasks(Dictionary<Texture2D, TextureDecision> decisions)
        {
            foreach (var m in _model.Parts.SelectMany(p => p.Variants).SelectMany(v => v).Where(m => m != null && m.HasProperty("_MainTex")).Distinct())
            {
                if (!(m.GetTexture("_MainTex") is Texture2D main) || !decisions.TryGetValue(main, out var color)) continue;
                foreach (var t in TexturesOf(new[] { m }))
                {
                    if (!decisions.TryGetValue(t, out var mask) || !mask.Kinds.Contains("Mask") || !Chosen(mask) && mask.Reason != DecisionReason.FinerColor) continue;
                    float threshold = ThresholdOf(_model.Textures.First(u => u.Texture == t));
                    while (mask.Drop > 0 && mask.Width * 2 < color.Width && mask.Difference >= threshold / 2f)
                        SetDrop(mask, mask.Drop - 1, ScoreAt(t, mask.Drop - 1), DecisionReason.FinerColor);
                }
            }
        }

        static bool Chosen(TextureDecision d) => d.Reason == DecisionReason.VisibleDifference || d.Reason == DecisionReason.SmallestTried || d.Reason == DecisionReason.LittleSaving;

        /// <summary>
        /// 部位のテクスチャをまとめて縮めて確かめ、違いが見えるうちは 1 枚ずつ戻す。戻したテクスチャを返す。
        /// 増える容量の割に、許す違いを超えた分が最も減るものから戻し、最後に、戻さなくてよかったものを縮め直す。
        /// 1 枚でしきい値を超えて許したものがあれば、それより 1 割大きい違いまで許す。
        /// しきい値の 1.5 倍までなら、32MB につきしきい値 1 つ分より違いが減らない戻し方はしない。
        /// </summary>
        List<Texture2D> CheckTogether(AvatarPart part, Material[] materials, Dictionary<Texture2D, TextureDecision> decisions)
        {
            var scene = new SceneState();
            scene.Parts.Add((part.Id, materials));
            var visible = TexturesOf(materials).Where(decisions.ContainsKey).Select(t => decisions[t])
                .Where(d => Chosen(d) || d.Reason == DecisionReason.SteppedBack || d.Reason == DecisionReason.FinerColor).ToList();
            var alone = visible.ToDictionary(d => d, d => d.Drop);
            if (alone.Count(d => d.Value > 0) < 2) return new List<Texture2D>();
            float threshold = visible.Min(d => ThresholdOf(_model.Textures.First(u => u.Texture == d.Texture)));
            using (var candidates = new CandidateSet(t => (Texture2D)FullyLoaded(t)))
            {
                float Limit() => Mathf.Max(threshold, visible.Where(d => d.Difference > threshold).Select(d => d.Difference * 1.1f).DefaultIfEmpty().Max());
                float Together(TextureDecision changed, int to) => Score(scene, visible.Select(d => (d.Texture, drop: d == changed ? to : d.Drop)).Where(x => x.drop > 0)
                    .Select(x => (x.Texture, (ulong)x.drop, (Func<Texture>)(() => candidates.Get(x.Texture, x.drop)))).ToList());
                while (visible.Any(d => d.Drop > 0))
                {
                    float together = Together(null, 0), limit = Limit();
                    if (together < limit) break;
                    var moves = visible.SelectMany(d => Enumerable.Range(0, d.Drop).Select(to => (d, to, gain: together - Mathf.Max(limit, Together(d, to)), added: SavedMegabytes(d.Texture, to, d.Drop))))
                        .Where(m => together >= threshold * 1.5f || m.gain >= threshold * m.added / 32f).ToList();
                    if (moves.Count == 0) break;
                    var move = moves.OrderByDescending(m => m.gain / m.added).First();
                    SetDrop(move.d, move.to, ScoreAt(move.d.Texture, move.to), DecisionReason.SteppedBack);
                }
                foreach (var d in visible.Where(d => d.Drop < alone[d]).OrderByDescending(d => SavedMegabytes(d.Texture, d.Drop, alone[d])).ToList())
                    for (int to = alone[d]; to > d.Drop; to--)
                        if (Together(d, to) < Limit()) SetDrop(d, to, ScoreAt(d.Texture, to), DecisionReason.SteppedBack);
            }
            return visible.Where(d => d.Drop < alone[d]).Select(d => d.Texture).ToList();
        }

        /// <summary>減る容量と引き換えに、しきい値を超えてよい違い。4MB までは 0、16MB でしきい値と同じ。High 以上では超えさせない。</summary>
        static float WorthExcess(float threshold, float megabytes)
            => threshold < Threshold(QualityPreset.Medium) ? 0f : threshold * Mathf.Clamp01((megabytes - 4f) / 12f);

        static float SavedMegabytes(Texture2D t, int from, int to) => (TextureShrinker.BytesAt(t, from) - TextureShrinker.BytesAt(t, to)) / 1048576f;

        float ScoreAt(Texture2D t, int drop) => drop > 0 ? _scores[(t, drop)] : 0f;

        /// <summary>黒か白に差し替えて違いが出るか。輪郭の画素は描くたびにわずかに変わるので、同じ状態を描き直した差を除く。</summary>
        bool HasEffect(IEnumerable<SceneState> scenes, Texture2D t)
            => scenes.Any(s =>
            {
                float limit = NoEffect + Score(s, t, SameTag, () => FullyLoaded(t));
                return Score(s, t, BlackTag, () => Solid(BlackTag, Color.clear)) >= limit || Score(s, t, WhiteTag, () => Solid(WhiteTag, Color.white)) >= limit;
            });

        bool IsUniform(Texture2D t, ChannelMask channels)
        {
            ulong key = ScoreCache.Combine(AlgorithmVersion, UniformTag, _hasher.Of(t), (ulong)channels);
            if (!_cache.TryGet(key, out var value)) _cache.Set(key, value = TextureShrinker.IsUniform(t, channels) ? 1f : 0f);
            return value > 0f;
        }

        float Score(SceneState scene, Texture2D t, ulong tag, Func<Texture> replacement) => Score(scene, new List<(Texture2D, ulong, Func<Texture>)> { (t, tag, replacement) });

        /// <summary>scene で、指定したテクスチャを差し替えたときの違い。</summary>
        float Score(SceneState scene, List<(Texture2D texture, ulong tag, Func<Texture> replacement)> replacements)
        {
            ulong sceneHash = _hasher.Of(scene);
            ulong key = ScoreCache.Combine(replacements.OrderBy(r => _hasher.Of(r.texture)).SelectMany(r => new[] { _hasher.Of(r.texture), r.tag, Placement(scene, r.texture) }).Prepend(sceneHash).Prepend(AlgorithmVersion).ToArray());
            if (_cache.TryGet(key, out var score)) return score;

            var reference = Reference(scene, sceneHash);
            using (var shots = Shoot(scene, replacements.ToDictionary(r => (Texture)r.texture, r => r.replacement())))
                score = RenderStage.Difference(reference, shots);
            _cache.Set(key, score);
            return score;
        }

        Shots Reference(SceneState scene, ulong sceneHash)
        {
            int index = _references.FindIndex(r => r.key == sceneHash);
            if (index >= 0) return _references[index].shots;
            if (_references.Count >= KeptReferences)
            {
                _references[0].shots.Dispose();
                _references.RemoveAt(0);
            }
            var shots = Shoot(scene, new Dictionary<Texture, Texture>());
            _references.Add((sceneHash, shots));
            return shots;
        }

        Shots Shoot(SceneState scene, Dictionary<Texture, Texture> replacements)
        {
            Rendered++;
            var clones = new Dictionary<Material, Material>();
            Material Wear(Material m)
            {
                if (m == null) return null;
                if (clones.TryGetValue(m, out var worn)) return worn;
                worn = m;
                foreach (var p in TextureReadAnalyzer.TextureProperties(m).ToList())
                {
                    var texture = m.GetTexture(p);
                    if (!replacements.TryGetValue(texture, out var replacement)) replacement = FullyLoaded(texture);
                    if (replacement == texture) continue;
                    if (worn == m) worn = new Material(m) { hideFlags = HideFlags.HideAndDontSave };
                    worn.SetTexture(p, replacement);
                }
                return clones[m] = worn;
            }
            try
            {
                return _model.Stage.Shoot(scene.Parts.Select(p => (p.part, p.materials.Select(Wear).ToArray())).ToList());
            }
            finally
            {
                foreach (var kv in clones)
                    if (kv.Key != kv.Value) Object.DestroyImmediate(kv.Value);
            }
        }

        /// <summary>ミップがそろったテクスチャ。欠けているものは複製を Dispose まで持つ。</summary>
        Texture FullyLoaded(Texture texture)
        {
            if (!(texture is Texture2D t)) return texture;
            if (_loaded.TryGetValue(t, out var loaded)) return loaded;
            loaded = TextureShrinker.FullyLoaded(t);
            if (loaded != t) _loaded[t] = loaded;
            return loaded;
        }

        /// <summary>scene のどこに texture が入っているか。同じ中身のテクスチャが複数あるときに鍵を分ける。</summary>
        static ulong Placement(SceneState scene, Texture2D texture)
        {
            var places = scene.Parts.OrderBy(p => p.part).SelectMany((p, i) => p.materials.SelectMany((m, slot) =>
                m == null ? Enumerable.Empty<string>() : TextureReadAnalyzer.TextureProperties(m).Where(name => m.GetTexture(name) == texture).Select(name => $"{i}.{slot}.{name}")));
            return ScoreCache.Hash(string.Join(";", places));
        }

        float ThresholdOf(TextureUse use) => use.Renderers.Where(_thresholds.ContainsKey).Min(r => _thresholds[r]);

        Texture2D Solid(ulong tag, Color color)
        {
            if (_solids.TryGetValue(tag, out var t)) return t;
            t = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixels(Enumerable.Repeat(color, 16).ToArray());
            t.Apply();
            return _solids[tag] = t;
        }

        static IEnumerable<Texture2D> TexturesOf(IEnumerable<Material> materials)
            => materials.Where(m => m != null && m.shader != null).Distinct().SelectMany(m => TextureReadAnalyzer.TextureProperties(m).Select(p => m.GetTexture(p) as Texture2D)).Where(t => t != null).Distinct();

        static TextureDecision Keep(TextureUse use, DecisionReason reason) => Dropped(use, 0, 0f, reason);

        static TextureDecision Dropped(TextureUse use, int drop, float difference, DecisionReason reason)
        {
            var d = new TextureDecision { Texture = use.Texture, Kinds = string.Join("/", use.Kinds) };
            SetDrop(d, drop, difference, reason);
            return d;
        }

        static void SetDrop(TextureDecision d, int drop, float difference, DecisionReason reason)
        {
            d.Drop = drop;
            d.Width = d.Texture.width >> drop;
            d.Height = d.Texture.height >> drop;
            d.Difference = difference;
            d.Reason = reason;
        }

        static TextureDecision Within(TextureUse use, int longSide, DecisionReason reason)
        {
            var d = Dropped(use, 0, 0f, reason);
            var size = TextureShrinker.SizeWithin(use.Texture, longSide);
            d.Width = size.x;
            d.Height = size.y;
            while (use.Texture.width >> d.Drop > size.x) d.Drop++;
            return d;
        }

        sealed class CandidateSet : IDisposable
        {
            readonly Dictionary<(Texture2D, int), Texture> _made = new Dictionary<(Texture2D, int), Texture>();
            readonly Func<Texture2D, Texture2D> _fullyLoaded;

            public CandidateSet(Func<Texture2D, Texture2D> fullyLoaded) => _fullyLoaded = fullyLoaded;

            public Texture Get(Texture2D t, int drop)
            {
                if (_made.TryGetValue((t, drop), out var c)) return c;
                return _made[(t, drop)] = TextureShrinker.Candidate(_fullyLoaded(t), drop);
            }

            public void Dispose()
            {
                foreach (var t in _made.Values) Object.DestroyImmediate(t);
            }
        }
    }
}
