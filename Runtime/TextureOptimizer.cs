using System.Collections.Generic;
using UnityEngine;
using VRC.SDKBase;

namespace Narazaka.VRChat.Jnto
{
    [DisallowMultipleComponent]
    [AddComponentMenu("Just-Noticeable Texture Optimizer")]
    public class TextureOptimizer : MonoBehaviour, IEditorOnly
    {
        public TextureOptimizerMode Mode = TextureOptimizerMode.Root;

        [Tooltip("品質プリセット (Root必須、Override空可)。High ほど違いに厳しく、縮みにくい。")]
        public QualityPresetOverride Preset = new QualityPresetOverride { HasValue = true, Value = QualityPreset.Medium };

        [Tooltip("縮めないテクスチャ。GameObject を入れると、その下の Renderer が使うテクスチャをすべて除外する。")]
        public List<Object> ExcludeList = new List<Object>();
    }

    [System.Serializable] public struct QualityPresetOverride { public bool HasValue; public QualityPreset Value; }
}
