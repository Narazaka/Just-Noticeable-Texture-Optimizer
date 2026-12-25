using System.Collections.Generic;
using UnityEngine;
using Narazaka.VRChat.Jnto.Editor.Imaging;

namespace Narazaka.VRChat.Jnto.Editor.Sizing
{
    /// <summary>テクスチャ 1 枚の結果。</summary>
    public sealed class TextureResult
    {
        public Texture2D Texture;
        /// <summary>縮めたテクスチャ。元のままなら null。</summary>
        public Texture2D Replacement;
        public string Name;
        public string Kinds;
        public int Width, Height, NewWidth, NewHeight;
        public TextureFormat Format, NewFormat;
        public long SavedBytes;
        public float Difference;
        public DecisionReason Reason;

        public string ReasonText
        {
            get
            {
                switch (Reason)
                {
                    case DecisionReason.VisibleDifference: return "Smaller would be visible";
                    case DecisionReason.LittleSaving: return "Smaller would save too little for the change";
                    case DecisionReason.FinerColor: return "Smaller would bleed over the edges of the color texture";
                    case DecisionReason.SmallestTried: return "Not visible even at the smallest size tried";
                    case DecisionReason.SteppedBack: return "Restored: visible together with other textures of the part";
                    case DecisionReason.Unused: return "Not used by the material (up to 32)";
                    case DecisionReason.Uniform: return "Uniform (up to 32)";
                    case DecisionReason.Undecided: return "Effect could not be measured (up to 256)";
                    case DecisionReason.Excluded: return "Excluded";
                    case DecisionReason.Face: return "Face";
                    default: return "Unsupported format";
                }
            }
        }

        public override string ToString()
            => $"{Name} [{Kinds}]: {Width}x{Height} {Format} -> {NewWidth}x{NewHeight} {NewFormat}, saved {SavedBytes / 1048576f:F2} MB, difference {Difference:F2} ({ReasonText})";

        public static List<TextureResult> Build(IEnumerable<TextureDecision> decisions, ScoreCache cache)
        {
            var results = new List<TextureResult>();
            foreach (var d in decisions)
            {
                var t = d.Texture;
                bool untouched = d.Reason == DecisionReason.Excluded || d.Reason == DecisionReason.Face || d.Reason == DecisionReason.Unsupported;
                var replacement = untouched ? null : TextureShrinker.Build(t, d.Width, d.Height, cache, d.Format);
                var result = replacement != null ? replacement : t;
                results.Add(new TextureResult
                {
                    Texture = t,
                    Replacement = replacement,
                    Name = t.name,
                    Kinds = d.Kinds,
                    Width = t.width,
                    Height = t.height,
                    Format = t.format,
                    NewWidth = result.width,
                    NewHeight = result.height,
                    NewFormat = result.format,
                    SavedBytes = Bytes(t) - Bytes(result),
                    Difference = d.Difference,
                    Reason = d.Reason,
                });
            }
            return results;
        }

        static long Bytes(Texture2D t) => TextureShrinker.Bytes(t.width, t.height, t.format, t.mipmapCount);
    }
}
