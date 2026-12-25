using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf.animator;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace Narazaka.VRChat.Jnto.Editor.Analysis
{
    /// <summary>1 つのアニメーションクリップが部位の素材に加える変更 (最後のキーの値)。</summary>
    public sealed class ClipEdits
    {
        const string SlotPrefix = "m_Materials.Array.data[";
        const string MaterialPrefix = "material.";

        public readonly List<(Renderer renderer, int slot, Material material)> Swaps = new List<(Renderer, int, Material)>();
        public readonly List<(Renderer renderer, string property, float value)> Values = new List<(Renderer, string, float)>();

        /// <summary>ビルド中の全アニメーターから集める。</summary>
        public static List<ClipEdits> FromServices(GameObject root, AnimatorServicesContext services)
        {
            var paths = Renderers(root).ToLookup(r => services.ObjectPathRemapper.GetVirtualPathForObject(r.gameObject));
            var clips = paths.SelectMany(g => services.AnimationIndex.GetClipsForObjectPath(g.Key)).Distinct();
            var result = new List<ClipEdits>();
            foreach (var clip in clips)
                Collect(result, path => paths[path],
                    clip.GetFloatCurveBindings().Select(b => (b, clip.GetFloatCurve(b))),
                    clip.GetObjectCurveBindings().Select(b => (b, clip.GetObjectCurve(b))));
            return result;
        }

        /// <summary>ビルド前のアバターが直接参照しているアニメーターから集める。</summary>
        public static List<ClipEdits> FromAvatar(GameObject root)
        {
            var controllers = new List<(Transform origin, RuntimeAnimatorController controller)>();
            foreach (var animator in root.GetComponentsInChildren<Animator>(true))
                controllers.Add((animator.transform, animator.runtimeAnimatorController));
            if (root.TryGetComponent<VRCAvatarDescriptor>(out var descriptor))
                foreach (var layer in (descriptor.baseAnimationLayers ?? Array.Empty<VRCAvatarDescriptor.CustomAnimLayer>()).Concat(descriptor.specialAnimationLayers ?? Array.Empty<VRCAvatarDescriptor.CustomAnimLayer>()))
                    controllers.Add((root.transform, layer.animatorController));

            var result = new List<ClipEdits>();
            var seen = new HashSet<(Transform, AnimationClip)>();
            foreach (var (origin, controller) in controllers)
            {
                if (controller == null) continue;
                var paths = Renderers(origin.gameObject).ToLookup(r => AnimationUtility.CalculateTransformPath(r.transform, origin));
                foreach (var clip in controller.animationClips)
                {
                    if (clip == null || !seen.Add((origin, clip))) continue;
                    Collect(result, path => paths[path],
                        AnimationUtility.GetCurveBindings(clip).Select(b => (b, AnimationUtility.GetEditorCurve(clip, b))),
                        AnimationUtility.GetObjectReferenceCurveBindings(clip).Select(b => (b, AnimationUtility.GetObjectReferenceCurve(clip, b))));
                }
            }
            return result;
        }

        static IEnumerable<Renderer> Renderers(GameObject root) => root.GetComponentsInChildren<Renderer>(true);

        static void Collect(List<ClipEdits> result, Func<string, IEnumerable<Renderer>> find,
            IEnumerable<(EditorCurveBinding binding, AnimationCurve curve)> floats,
            IEnumerable<(EditorCurveBinding binding, ObjectReferenceKeyframe[] keys)> objects)
        {
            var last = new ClipEdits();
            var earlier = new List<ClipEdits>();
            foreach (var (binding, curve) in floats)
            {
                if (curve == null || curve.length == 0 || !binding.propertyName.StartsWith(MaterialPrefix)) continue;
                foreach (var r in Targets(find, binding))
                    last.Values.Add((r, binding.propertyName.Substring(MaterialPrefix.Length), curve[curve.length - 1].value));
            }
            foreach (var (binding, keys) in objects)
            {
                if (keys == null || !TryParseSlot(binding.propertyName, out var slot)) continue;
                var materials = keys.Select(k => k.value as Material).Where(m => m != null).Reverse().Distinct().ToList();
                foreach (var r in Targets(find, binding))
                    for (int i = 0; i < materials.Count; i++)
                    {
                        while (i > earlier.Count) earlier.Add(new ClipEdits());
                        (i == 0 ? last : earlier[i - 1]).Swaps.Add((r, slot, materials[i]));
                    }
            }
            result.AddRange(earlier.Prepend(last).Where(e => e.Swaps.Count > 0 || e.Values.Count > 0));
        }

        static IEnumerable<Renderer> Targets(Func<string, IEnumerable<Renderer>> find, EditorCurveBinding binding)
            => find(binding.path).Where(r => binding.type != null && binding.type.IsInstanceOfType(r));

        static bool TryParseSlot(string property, out int slot)
        {
            slot = -1;
            return property.StartsWith(SlotPrefix) && int.TryParse(property.Substring(SlotPrefix.Length).TrimEnd(']'), out slot);
        }
    }
}
