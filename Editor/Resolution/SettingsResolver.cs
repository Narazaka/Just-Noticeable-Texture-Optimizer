using UnityEngine;

namespace Narazaka.VRChat.Jnto.Editor.Resolution
{
    public static class SettingsResolver
    {
        /// <summary>leaf に最も近い指定のプリセット。TextureOptimizer の下でなければ null。</summary>
        public static QualityPreset? Resolve(Transform leaf)
        {
            bool found = false;
            for (var t = leaf; t != null; t = t.parent)
            {
                if (!t.TryGetComponent<TextureOptimizer>(out var c)) continue;
                if (c.Preset.HasValue) return c.Preset.Value;
                found = true;
            }
            return found ? QualityPreset.Medium : (QualityPreset?)null;
        }
    }
}
