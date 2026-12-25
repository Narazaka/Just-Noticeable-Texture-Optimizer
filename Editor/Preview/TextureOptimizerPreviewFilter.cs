using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading.Tasks;
using nadena.dev.ndmf.preview;
using UnityEditor;
using UnityEngine;

namespace Narazaka.VRChat.Jnto.Editor.Preview
{
    /// <summary>
    /// NDMF Preview (D3): ProposalEngine の完了済み結果 (TextureResult.Replacement) を
    /// Scene View の proxy renderer に反映する IRenderFilter。
    ///
    /// - GetTargetGroups: シーン内 TextureOptimizer 配下の Renderer をアバター単位で RenderGroup 化
    ///   (アバタールートを WithData で添付)
    /// - Instantiate: プレビュー ON のアバターは ProposalEngine.Request を delayCall でキック
    ///   (冪等 — 未計算/構成変化時のみ計算が走る)。proxy の sharedMaterials を複製し
    ///   テクスチャを Replacement に差し替え (重い処理はここで一度だけ)
    /// - OnFrame: NDMF は毎フレーム proxy.sharedMaterials を original から再コピーするため、
    ///   複製マテリアルへの差し替えは OnFrame で適用する (ModularAvatar MaterialSetterPreview と同じ流儀)
    /// - エンジンの世代カウンタ (Generation) を PublishedValue 経由で Observe し、
    ///   新しい結果が出るたび node を再 Instantiate する (出来た分から順次差し替え)
    /// - 複製マテリアルは node 所有 (Dispose で破棄)。Replacement テクスチャは engine 所有 (参照のみ)
    /// </summary>
    public class TextureOptimizerPreviewFilter : IRenderFilter
    {
        public static TogglablePreviewNode Toggle = TogglablePreviewNode.Create(
            () => "Just-Noticeable Texture Optimizer: Preview Optimization",
            "net.narazaka.vrchat.jnto/preview",
            initialState: false);

        /// <summary>
        /// ProposalEngine.Generation の鏡 (NDMF の Observe は PublishedValue / UnityEngine.Object のみ対応のため)。
        /// 値が変わった時のみ依存 ComputeContext が invalidate される (進捗のみの Updated では変化しない)。
        /// </summary>
        static readonly PublishedValue<int> EngineGeneration =
            new PublishedValue<int>(ProposalEngine.Instance.Generation, "jnto.ProposalEngine.Generation");

        static TextureOptimizerPreviewFilter()
        {
            ProposalEngine.Instance.Updated += () => EngineGeneration.Value = ProposalEngine.Instance.Generation;
        }

        // ---------- per-component preview toggle ----------

        /// <summary>
        /// per-component 無効集合 (SessionState) の世代カウンタ。
        /// 変更を ComputeContext (GetTargetGroups) に伝えるための鏡。
        /// </summary>
        static readonly PublishedValue<int> ComponentToggleGeneration =
            new PublishedValue<int>(0, "jnto.ComponentToggleGeneration");

        const string ComponentDisabledKeyPrefix = "net.narazaka.vrchat.jnto.previewDisabled.";

        static string ComponentKey(TextureOptimizer optimizer) =>
            optimizer == null ? null : ComponentDisabledKeyPrefix + GlobalObjectId.GetGlobalObjectIdSlow(optimizer);

        /// <summary>
        /// この TextureOptimizer 配下のプレビューが有効か (デフォルト ON、セッション限り)。
        /// グローバルトグル (Toggle) とは独立 — グローバル OFF なら全体 OFF。
        /// </summary>
        public static bool IsComponentPreviewEnabled(TextureOptimizer optimizer)
        {
            var key = ComponentKey(optimizer);
            return key == null || !SessionState.GetBool(key, false);
        }

        /// <summary>
        /// この TextureOptimizer 配下のプレビュー有効/無効を切り替える。
        /// 変更時は ComponentToggleGeneration を bump して GetTargetGroups を invalidate する。
        /// </summary>
        public static void SetComponentPreviewEnabled(TextureOptimizer optimizer, bool enabled)
        {
            var key = ComponentKey(optimizer);
            if (key == null || IsComponentPreviewEnabled(optimizer) == enabled) return;
            if (enabled) SessionState.EraseBool(key);
            else SessionState.SetBool(key, true);
            ComponentToggleGeneration.Value = ComponentToggleGeneration.Value + 1;
        }

        public IEnumerable<TogglablePreviewNode> GetPreviewControlNodes() { yield return Toggle; }
        public bool IsEnabled(ComputeContext ctx) => ctx.Observe(Toggle.IsEnabled);

        public ImmutableList<RenderGroup> GetTargetGroups(ComputeContext ctx)
        {
            var optimizers = ctx.GetComponentsByType<TextureOptimizer>();
            if (optimizers.IsEmpty) return ImmutableList<RenderGroup>.Empty;

            // per-component トグル変更 (SetComponentPreviewEnabled) で再計算させる
            ctx.Observe(ComponentToggleGeneration);

            // アバター単位で配下 Renderer を集約 (ネストした TextureOptimizer は HashSet で重複排除)
            // NOTE: 無効化された TextureOptimizer は配下 Renderer を提供しない。
            // ただしネスト時に有効な親が同じ Renderer をカバーしていればそちら経由で対象になる。
            var byAvatar = new Dictionary<GameObject, HashSet<Renderer>>();
            var avatarOrder = new List<GameObject>();
            foreach (var optimizer in optimizers)
            {
                if (optimizer == null) continue;
                if (!IsComponentPreviewEnabled(optimizer)) continue;
                var avatar = ctx.GetAvatarRoot(optimizer.gameObject);
                var key = avatar != null ? avatar : optimizer.transform.root.gameObject;
                if (!byAvatar.TryGetValue(key, out var renderers))
                {
                    renderers = new HashSet<Renderer>();
                    byAvatar.Add(key, renderers);
                    avatarOrder.Add(key);
                }
                foreach (var r in ctx.GetComponentsInChildren<Renderer>(optimizer.gameObject, true))
                {
                    // NDMF の proxy は MeshRenderer / SkinnedMeshRenderer のみ対応
                    if (r is MeshRenderer || r is SkinnedMeshRenderer) renderers.Add(r);
                }
            }

            var groups = ImmutableList.CreateBuilder<RenderGroup>();
            foreach (var avatar in avatarOrder)
            {
                var renderers = byAvatar[avatar];
                if (renderers.Count == 0) continue;
                // アバタールートを添付 (Instantiate で自動 Request / ResultsFor に使用)
                groups.Add(RenderGroup.For(renderers).WithData(avatar));
            }
            return groups.ToImmutable();
        }

        public Task<IRenderFilterNode> Instantiate(RenderGroup group, IEnumerable<(Renderer, Renderer)> proxyPairs, ComputeContext ctx)
        {
            // エンジンが新しい結果を出す (世代が進む) たびに node を作り直す
            ctx.Observe(EngineGeneration);

            var avatarRoot = group.GetData<GameObject>();

            // プレビュー ON でこのアバターが未計算 (or 構成変化) なら自動で計算開始。
            // Request は冪等なので毎回呼んで良い。NDMF の計算コンテキスト内で直接
            // engine を駆動しない (EditorApplication.update への hook 等があるため delayCall 経由)。
            // delayCall の多重登録は Request の冪等性により無害。
            EditorApplication.delayCall += () => ProposalEngine.Instance.Request(avatarRoot);

            // 完了済み結果のみ: orig → replacement (Replacement == null は kept original なので対象外)
            var replacements = new Dictionary<Texture2D, Texture2D>();
            foreach (var proposal in ProposalEngine.Instance.ResultsFor(avatarRoot))
            {
                if (proposal.Texture == null || proposal.Replacement == null) continue;
                replacements[proposal.Texture] = proposal.Replacement;
            }

            // マテリアル複製 (グループ内で共有されるマテリアルは 1 回だけ複製)
            var materialMap = new Dictionary<Material, Material>();
            if (replacements.Count > 0)
            {
                foreach (var pair in proxyPairs)
                {
                    var proxy = pair.Item2;
                    if (proxy == null) continue;
                    foreach (var material in proxy.sharedMaterials)
                    {
                        if (material == null || materialMap.ContainsKey(material)) continue;
                        var clone = CloneWithReplacedTextures(material, replacements);
                        if (clone != null) materialMap.Add(material, clone);
                    }
                }
            }

            return Task.FromResult<IRenderFilterNode>(new PreviewNode(materialMap));
        }

        /// <summary>
        /// material のテクスチャプロパティに replacement 対象があればマテリアルを複製して差し替える。
        /// 対象が 1 つも無ければ null (複製しない)。
        /// </summary>
        static Material CloneWithReplacedTextures(Material material, Dictionary<Texture2D, Texture2D> replacements)
        {
            Material clone = null;
            foreach (var propId in material.GetTexturePropertyNameIDs())
            {
                var tex = material.GetTexture(propId) as Texture2D;
                if (tex == null) continue;
                if (!replacements.TryGetValue(tex, out var replacement) || replacement == null) continue;
                if (clone == null)
                {
                    clone = new Material(material);
                    clone.name = material.name + " (JNTO Preview)";
                    clone.hideFlags = HideFlags.HideAndDontSave;
                }
                clone.SetTexture(propId, replacement);
            }
            return clone;
        }

        class PreviewNode : IRenderFilterNode
        {
            readonly Dictionary<Material, Material> _materialMap;

            public PreviewNode(Dictionary<Material, Material> materialMap)
            {
                _materialMap = materialMap;
            }

            public RenderAspects WhatChanged => RenderAspects.Material | RenderAspects.Texture;

            public void OnFrame(Renderer original, Renderer proxy)
            {
                if (proxy == null || _materialMap.Count == 0) return;

                // 配列長と null 要素は保持し、対象スロットのみ複製マテリアルに置換
                var materials = proxy.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < materials.Length; i++)
                {
                    if (materials[i] == null) continue;
                    if (_materialMap.TryGetValue(materials[i], out var clone))
                    {
                        materials[i] = clone;
                        changed = true;
                    }
                }
                if (changed) proxy.sharedMaterials = materials;
            }

            public void Dispose()
            {
                foreach (var clone in _materialMap.Values)
                {
                    if (clone != null) Object.DestroyImmediate(clone);
                }
                _materialMap.Clear();
            }
        }
    }
}
