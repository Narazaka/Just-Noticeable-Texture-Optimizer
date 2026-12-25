using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using Narazaka.VRChat.Jnto.Editor.Sizing;

namespace Narazaka.VRChat.Jnto.Editor.Reporting
{
    /// <summary>直近のビルドで縮めたテクスチャの一覧。</summary>
    public class JntoReportWindow : EditorWindow
    {
        [SerializeField] TreeViewState _state;
        [SerializeField] MultiColumnHeaderState _headerState;
        ResultTreeView _table;

        [MenuItem("Tools/Just-Noticeable Texture Optimizer/Report")]
        public static void Open() => GetWindow<JntoReportWindow>("JNTO Build Report").Show();

        [MenuItem("Tools/Just-Noticeable Texture Optimizer/Clear Cache")]
        static void ClearCache() => ScoreCache.Clear(ScoreCache.DefaultDirectory);

        void OnEnable()
        {
            _table = ResultTreeView.Create(ref _state, ref _headerState, () => JntoNdmfReport.Last);
            JntoNdmfReport.Updated += Refresh;
        }

        void OnDisable() => JntoNdmfReport.Updated -= Refresh;

        void Refresh()
        {
            _table.Reload();
            Repaint();
        }

        void OnGUI()
        {
            if (JntoNdmfReport.Last.Count == 0)
            {
                EditorGUILayout.HelpBox("No build yet in this session.", MessageType.Info);
                return;
            }
            _table.OnGUI(GUILayoutUtility.GetRect(0f, 100000f, 0f, 100000f));
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
                GUILayout.Label(ResultTreeView.Summary(JntoNdmfReport.Last), EditorStyles.miniLabel);
        }
    }
}
