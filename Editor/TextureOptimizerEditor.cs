using UnityEditor;
using UnityEngine;
using Narazaka.VRChat.Jnto.Editor.Preview;

namespace Narazaka.VRChat.Jnto.Editor
{
    [CustomEditor(typeof(TextureOptimizer))]
    public class TextureOptimizerEditor : UnityEditor.Editor
    {
        void OnEnable()
        {
            // 計算進捗/結果の変化で状態ボックスを更新する
            ProposalEngine.Instance.Updated += OnEngineUpdated;
        }

        void OnDisable()
        {
            ProposalEngine.Instance.Updated -= OnEngineUpdated;
        }

        void OnEngineUpdated() => Repaint();

        public override void OnInspectorGUI()
        {
            var tc = (TextureOptimizer)target;
            bool hasAncestor = HasAncestorOptimizer(tc);

            serializedObject.Update();
            var modeProp = serializedObject.FindProperty("Mode");
            using (new EditorGUI.DisabledScope(!hasAncestor))
            {
                EditorGUILayout.PropertyField(modeProp);
                if (!hasAncestor && modeProp.enumValueIndex == (int)TextureOptimizerMode.Override)
                {
                    modeProp.enumValueIndex = (int)TextureOptimizerMode.Root;
                }
            }

            bool isRoot = modeProp.enumValueIndex == (int)TextureOptimizerMode.Root;
            DrawOverrideField("Preset", isRoot);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("ExcludeList"), true);

            serializedObject.ApplyModifiedProperties();

            DrawPreviewSection(tc);
        }

        // ---------- preview state (visualization + toggles) ----------

        void DrawPreviewSection(TextureOptimizer tc)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Preview", EditorStyles.boldLabel);

            var engine = ProposalEngine.Instance;
            var root = JntoProposalWindow.FindRootOf(tc.transform);

            // グローバルプレビュー (NDMF TogglablePreviewNode) — クリックで切替可
            bool globalOn = TextureOptimizerPreviewFilter.Toggle.IsEnabled.Value;
            bool newGlobalOn = EditorGUILayout.Toggle(
                new GUIContent("Global Preview", "NDMF preview toggle for JNTO "), globalOn);
            if (newGlobalOn != globalOn)
            {
                TextureOptimizerPreviewFilter.Toggle.IsEnabled.Value = newGlobalOn;
                // ON にしたら即計算をキック (Preview filter 経由でも走るが、即応性のため。冪等)
                if (newGlobalOn && root != null) engine.Request(root);
            }

            // この TextureOptimizer 配下のみの ON/OFF (セッション限り)
            bool compOn = TextureOptimizerPreviewFilter.IsComponentPreviewEnabled(tc);
            bool newCompOn = EditorGUILayout.Toggle(
                new GUIContent("Preview This Component", "Enable preview for renderers under this TextureOptimizer (session only)"), compOn);
            if (newCompOn != compOn)
            {
                TextureOptimizerPreviewFilter.SetComponentPreviewEnabled(tc, newCompOn);
                if (newCompOn && root != null) engine.Request(root);
            }

            // このアバターの計算状態 + 実際に差し替え中のテクスチャ数
            var results = engine.ResultsFor(root);
            string status;
            var msgType = MessageType.Info;
            bool showCompute = false;
            if (engine.IsComputing(root))
            {
                status = $"Computing proposals... {engine.ProcessedCount}/{engine.TotalCount}";
            }
            else if (results.Count == 0)
            {
                status = "Proposals not computed for this avatar. Turn on the preview or press Compute.";
                showCompute = true;
            }
            else
            {
                int replaced = 0;
                foreach (var p in results)
                    if (p.Replacement != null) replaced++;
                status = $"Computed: {results.Count} textures, {replaced} replaced.";

                if (!newGlobalOn)
                {
                    status += "\nPreview is OFF (global toggle).";
                    msgType = MessageType.Warning;
                }
                else if (!newCompOn)
                {
                    status += "\nPreview is OFF for this component.";
                    msgType = MessageType.Warning;
                }
                else
                {
                    status += $"\nPreviewing {replaced} replaced textures on this avatar.";
                }
            }
            EditorGUILayout.HelpBox(status, msgType);

            if (showCompute && root != null && GUILayout.Button("Compute This Avatar"))
                engine.Request(root);

            if (GUILayout.Button("Open Proposal Window"))
                JntoProposalWindow.Open();
        }

        void DrawOverrideField(string name, bool forceHasValue)
        {
            var p = serializedObject.FindProperty(name);
            var hv = p.FindPropertyRelative("HasValue");
            if (forceHasValue) hv.boolValue = true;

            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(forceHasValue))
            {
                EditorGUILayout.PropertyField(hv, new GUIContent(name), GUILayout.Width(EditorGUIUtility.labelWidth + 20));
            }
            using (new EditorGUI.DisabledScope(!hv.boolValue))
            {
                EditorGUILayout.PropertyField(p.FindPropertyRelative("Value"), GUIContent.none);
            }
            EditorGUILayout.EndHorizontal();
        }

        static bool HasAncestorOptimizer(TextureOptimizer self)
        {
            for (var t = self.transform.parent; t != null; t = t.parent)
                if (t.GetComponent<TextureOptimizer>() != null) return true;
            return false;
        }
    }
}
