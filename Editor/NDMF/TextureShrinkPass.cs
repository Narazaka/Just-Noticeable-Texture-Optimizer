using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using UnityEngine;
using UnityEngine.Rendering;
using Narazaka.VRChat.Jnto.Editor.Analysis;
using Narazaka.VRChat.Jnto.Editor.Reporting;
using Narazaka.VRChat.Jnto.Editor.Sizing;

namespace Narazaka.VRChat.Jnto.Editor
{
    /// <summary>違いが見えない大きさまでテクスチャを縮め、複製した素材とアニメーションに入れる。</summary>
    public class TextureShrinkPass : Pass<TextureShrinkPass>
    {
        public override string DisplayName => "Shrink textures";

        protected override void Execute(BuildContext ctx)
        {
            var root = ctx.AvatarRootObject;
            if (root.GetComponentInChildren<TextureOptimizer>(true) == null) return;
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Debug.LogWarning("[JNTO] Skipped: textures are measured by rendering, which needs a graphics device (remove -nographics).");
                return;
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var services = ctx.Extension<AnimatorServicesContext>();
            var cache = ScoreCache.Load(ScoreCache.DefaultDirectory);
            List<TextureResult> results;
            using (var sizer = new TextureSizer(root, ClipEdits.FromServices(root, services), cache))
            {
                for (var run = sizer.Run(); run.MoveNext();) { }
                cache.Save();
                results = TextureResult.Build(sizer.Decisions, cache);
            }
            Replace(root, services.AnimationIndex, results.Where(r => r.Replacement != null).ToDictionary(r => r.Texture, r => r.Replacement));
            JntoNdmfReport.Emit(results, watch.Elapsed);
        }

        static void Replace(GameObject root, AnimationIndex animations, Dictionary<Texture2D, Texture2D> replacements)
        {
            if (replacements.Count == 0) return;
            foreach (var kv in replacements) ObjectRegistry.RegisterReplacedObject(kv.Key, kv.Value);

            var clones = new Dictionary<Material, Material>();
            Material Convert(Material m)
            {
                if (m == null || m.shader == null) return m;
                if (clones.TryGetValue(m, out var clone)) return clone;
                clone = m;
                foreach (var p in TextureReadAnalyzer.TextureProperties(m).ToList())
                {
                    if (!(m.GetTexture(p) is Texture2D t) || !replacements.TryGetValue(t, out var small)) continue;
                    if (clone == m)
                    {
                        clone = Object.Instantiate(m);
                        clone.name = m.name;
                        ObjectRegistry.RegisterReplacedObject(m, clone);
                    }
                    clone.SetTexture(p, small);
                }
                return clones[m] = clone;
            }

            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                r.sharedMaterials = r.sharedMaterials.Select(Convert).ToArray();
            animations.RewriteObjectCurves(o => o is Material m ? Convert(m) : o is Texture2D t && replacements.TryGetValue(t, out var small) ? small : o);
        }
    }
}
