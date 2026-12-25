using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using Narazaka.VRChat.Jnto;
using Narazaka.VRChat.Jnto.Editor.Reporting;

namespace Narazaka.VRChat.Jnto.Editor.Preview
{
    /// <summary>
    /// ビルドせずに ProposalEngine の計算結果を一覧する。
    /// </summary>
    public class JntoProposalWindow : EditorWindow
    {
        [MenuItem("Tools/Jnto/Proposal Window")]
        public static void Open()
        {
            var w = GetWindow<JntoProposalWindow>();
            w.titleContent = new GUIContent("JNTO Proposal");
            w.Show();
        }

        [SerializeField] TreeViewState _treeViewState;
        [SerializeField] MultiColumnHeaderState _headerState;
        ResultTreeView _treeView;
        int _selectedRootIndex;
        GameObject _selectedRoot;

        void OnEnable()
        {
            _treeView = ResultTreeView.Create(ref _treeViewState, ref _headerState, () => ProposalEngine.Instance.ResultsFor(_selectedRoot));
            ProposalEngine.Instance.Updated += OnEngineUpdated;
        }

        void OnDisable()
        {
            ProposalEngine.Instance.Updated -= OnEngineUpdated;
        }

        void OnEngineUpdated()
        {
            if (_treeView != null) _treeView.Reload();
            Repaint();
        }

        void OnGUI()
        {
            var engine = ProposalEngine.Instance;
            DrawStatusBar(engine);
            DrawAvatarSelector(engine);
            DrawTable(engine);
            DrawFooter(engine);
        }

        // ---------- status bar (preview state) ----------

        void DrawStatusBar(ProposalEngine engine)
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            bool globalOn = TextureOptimizerPreviewFilter.Toggle.IsEnabled.Value;
            bool newGlobalOn = GUILayout.Toggle(globalOn,
                globalOn ? "Preview (global): ON" : "Preview (global): OFF",
                EditorStyles.toolbarButton, GUILayout.Width(150));
            if (newGlobalOn != globalOn)
                TextureOptimizerPreviewFilter.Toggle.IsEnabled.Value = newGlobalOn;
            GUILayout.FlexibleSpace();
            GUILayout.Label(EngineStatusText(engine, _selectedRoot), EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();
        }

        /// <summary>選択中ルートの計算状態テキスト (実行中は全体進捗を併記)。</summary>
        internal static string EngineStatusText(ProposalEngine engine, GameObject root)
        {
            if (engine.IsComputing(root))
                return $"Computing {engine.ProcessedCount}/{engine.TotalCount}";
            var results = engine.ResultsFor(root);
            if (results.Count == 0)
                return engine.IsRunning ? $"Not computed (computing others {engine.ProcessedCount}/{engine.TotalCount})" : "Not computed";
            int replaced = 0;
            foreach (var p in results)
                if (p.Replacement != null) replaced++;
            string avatar = root != null ? root.name : "?";
            return $"Computed ({avatar}): {replaced}/{results.Count} replaced";
        }

        // ---------- avatar selection ----------

        /// <summary>
        /// シーン内の TextureOptimizer からアバタールート候補を列挙する。
        /// ルート = Animator を持つ最上位祖先 (NDMF ビルドの avatar root に相当)。
        /// 無ければ transform.root。
        /// </summary>
        static List<GameObject> FindAvatarRoots()
        {
            var roots = new List<GameObject>();
            var seen = new HashSet<GameObject>();
#if UNITY_2022_2_OR_NEWER
            var optimizers = UnityEngine.Object.FindObjectsByType<TextureOptimizer>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
#else
            var optimizers = UnityEngine.Object.FindObjectsOfType<TextureOptimizer>(true);
#endif
            foreach (var to in optimizers)
            {
                var root = FindRootOf(to.transform);
                if (root != null && seen.Add(root)) roots.Add(root);
            }
            return roots;
        }

        /// <summary>TextureOptimizer の transform からアバタールートを解決する (インスペクタからも使用)。</summary>
        internal static GameObject FindRootOf(Transform t)
        {
            Transform topAnimator = null;
            for (var p = t; p != null; p = p.parent)
            {
                if (p.GetComponent<Animator>() != null) topAnimator = p;
            }
            return topAnimator != null ? topAnimator.gameObject : t.root.gameObject;
        }

        void DrawAvatarSelector(ProposalEngine engine)
        {
            var roots = FindAvatarRoots();
            if (roots.Count == 0)
            {
                _selectedRoot = null;
                EditorGUILayout.HelpBox("No TextureOptimizer found in open scenes.", MessageType.Info);
                return;
            }

            var names = new string[roots.Count];
            for (int i = 0; i < roots.Count; i++) names[i] = roots[i].name;
            _selectedRootIndex = Mathf.Clamp(_selectedRootIndex, 0, roots.Count - 1);

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            _selectedRootIndex = EditorGUILayout.Popup("Avatar", _selectedRootIndex, names);
            bool selectionChanged = EditorGUI.EndChangeCheck();
            _selectedRoot = roots[_selectedRootIndex];
            if (selectionChanged)
            {
                engine.Request(_selectedRoot); // アバター切替で自動 Compute (冪等)
                _treeView.Reload();
            }
            if (engine.IsRunning)
            {
                if (GUILayout.Button("Cancel", GUILayout.Width(80)))
                    engine.CancelAll();
            }
            else
            {
                if (GUILayout.Button("Compute", GUILayout.Width(80)))
                    engine.Recompute(_selectedRoot);
            }
            EditorGUILayout.EndHorizontal();
        }

        // ---------- table ----------

        void DrawTable(ProposalEngine engine)
        {
            if (engine.ResultsFor(_selectedRoot).Count == 0 && !engine.IsComputing(_selectedRoot))
            {
                EditorGUILayout.HelpBox("No proposals yet. Select an avatar and press Compute, or turn on the NDMF preview.", MessageType.Info);
                GUILayout.FlexibleSpace();
                return;
            }
            var rect = GUILayoutUtility.GetRect(0f, 100000f, 0f, 100000f);
            _treeView.OnGUI(rect);
        }

        // ---------- footer ----------

        void DrawFooter(ProposalEngine engine)
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label(ResultTreeView.Summary(engine.ResultsFor(_selectedRoot)), EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            if (engine.IsRunning)
            {
                var rect = GUILayoutUtility.GetRect(160f, 16f, GUILayout.Width(160f));
                EditorGUI.ProgressBar(rect, engine.Progress, $"{engine.ProcessedCount}/{engine.TotalCount}");
            }
            EditorGUILayout.EndHorizontal();
        }
    }
}
