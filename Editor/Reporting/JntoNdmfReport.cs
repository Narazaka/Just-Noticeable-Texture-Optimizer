using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.ndmf;
using UnityEngine;
using UnityEngine.UIElements;
using Narazaka.VRChat.Jnto.Editor.Sizing;

namespace Narazaka.VRChat.Jnto.Editor.Reporting
{
    /// <summary>直近のビルドの結果を保持し、NDMF のレポートに出す。</summary>
    public static class JntoNdmfReport
    {
        static readonly List<TextureResult> _last = new List<TextureResult>();

        public static IReadOnlyList<TextureResult> Last => _last;

        public static event Action Updated;

        public static void Emit(IReadOnlyList<TextureResult> results, TimeSpan elapsed)
        {
            _last.Clear();
            _last.AddRange(results);
            Updated?.Invoke();
            if (results.Count == 0) return;

            var summary = $"[JNTO] Saved {results.Sum(r => r.SavedBytes) / 1048576f:F1} MB, shrunk {results.Count(r => r.Replacement != null)}/{results.Count} textures in {elapsed.TotalSeconds:F1}s";
            Debug.Log(summary + "\n" + string.Join("\n", results));
            ErrorReport.ReportError(new InfoError(summary));
            foreach (var r in results)
            {
                var info = new InfoError("[JNTO] " + r);
                info.AddReference(ObjectRegistry.GetReference(r.Texture));
                ErrorReport.ReportError(info);
            }
        }

        sealed class InfoError : IError
        {
            readonly string _message;
            readonly List<ObjectReference> _references = new List<ObjectReference>();

            public InfoError(string message) => _message = message;

            public ErrorSeverity Severity => ErrorSeverity.Information;

            public VisualElement CreateVisualElement(ErrorReport report)
            {
                var root = new VisualElement { style = { paddingLeft = 4, paddingRight = 4, paddingTop = 2, paddingBottom = 2 } };
                root.Add(new Label(_message) { style = { whiteSpace = WhiteSpace.Normal } });
                return root;
            }

            public string ToMessage() => _message;

            public void AddReference(ObjectReference obj)
            {
                if (obj != null) _references.Add(obj);
            }
        }
    }
}
