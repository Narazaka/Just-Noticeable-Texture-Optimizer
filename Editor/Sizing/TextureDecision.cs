using UnityEngine;

namespace Narazaka.VRChat.Jnto.Editor.Sizing
{
    public enum DecisionReason
    {
        /// <summary>これ以上縮めると違いが見える。</summary>
        VisibleDifference,
        /// <summary>試した最小の大きさでも違いが見えない。</summary>
        SmallestTried,
        /// <summary>これ以上縮めても、違いの割に容量が減らない。</summary>
        LittleSaving,
        /// <summary>色のテクスチャより粗すぎるマスクを戻した。</summary>
        FinerColor,
        /// <summary>部位のテクスチャをまとめて縮めると違いが見えたので戻した。</summary>
        SteppedBack,
        Unused,
        Uniform,
        /// <summary>使われうるが、描画では影響を確かめられない。</summary>
        Undecided,
        Excluded,
        Face,
        Unsupported,
    }

    public sealed class TextureDecision
    {
        public Texture2D Texture;
        public string Kinds;
        public int Drop;
        public int Width;
        public int Height;
        /// <summary>変えた圧縮形式。元の形式のままなら null。</summary>
        public TextureFormat? Format;
        /// <summary>選んだ大きさでの違い。</summary>
        public float Difference;
        public DecisionReason Reason;
    }
}
