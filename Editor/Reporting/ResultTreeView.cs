using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using Narazaka.VRChat.Jnto.Editor.Sizing;

namespace Narazaka.VRChat.Jnto.Editor.Reporting
{
    /// <summary>結果の表。列見出しで並べ替え、行をクリックするとテクスチャを示す。</summary>
    internal class ResultTreeView : TreeView
    {
        public enum Column { Texture, Kind, Original, Result, Saved, Difference, Reason }

        class Item : TreeViewItem { public TextureResult Result; }

        static GUIStyle _right;
        static GUIStyle Right => _right ?? (_right = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleRight });

        readonly Func<IReadOnlyList<TextureResult>> _source;

        public ResultTreeView(TreeViewState state, MultiColumnHeader header, Func<IReadOnlyList<TextureResult>> source) : base(state, header)
        {
            _source = source;
            rowHeight = EditorGUIUtility.singleLineHeight + 4f;
            showAlternatingRowBackgrounds = true;
            showBorder = true;
            header.sortingChanged += _ => Reload();
        }

        /// <summary>保存済みの列幅を引き継いで表を作る。初回は減る量の多い順。</summary>
        public static ResultTreeView Create(ref TreeViewState state, ref MultiColumnHeaderState headerState, Func<IReadOnlyList<TextureResult>> source)
        {
            if (state == null) state = new TreeViewState();
            bool first = headerState == null;
            var columns = new MultiColumnHeaderState(new[]
            {
                Header("Texture", 180f, true, true),
                Header("Kind", 90f, true),
                Header("Original", 120f),
                Header("Result", 120f),
                Header("Saved (MB)", 80f),
                Header("Difference", 70f),
                Header("Reason", 320f, true, true),
            });
            if (!first && MultiColumnHeaderState.CanOverwriteSerializedFields(headerState, columns)) MultiColumnHeaderState.OverwriteSerializedFields(headerState, columns);
            headerState = columns;
            var view = new ResultTreeView(state, new MultiColumnHeader(headerState), source);
            if (first) view.multiColumnHeader.SetSorting((int)Column.Saved, false);
            view.Reload();
            return view;
        }

        static MultiColumnHeaderState.Column Header(string name, float width, bool ascending = false, bool autoResize = false)
            => new MultiColumnHeaderState.Column { headerContent = new GUIContent(name), width = width, minWidth = 50f, sortedAscending = ascending, autoResize = autoResize };

        protected override TreeViewItem BuildRoot()
        {
            var root = new TreeViewItem { id = 0, depth = -1 };
            int id = 0;
            root.children = Sorted(_source()).Select(r => (TreeViewItem)new Item { id = ++id, depth = 0, displayName = r.Name, Result = r, parent = root }).ToList();
            return root;
        }

        IEnumerable<TextureResult> Sorted(IEnumerable<TextureResult> results)
        {
            int index = multiColumnHeader.sortedColumnIndex;
            bool ascending = index >= 0 && multiColumnHeader.IsSortedAscending(index);
            IEnumerable<TextureResult> By<T>(Func<TextureResult, T> key) => ascending ? results.OrderBy(key) : results.OrderByDescending(key);
            switch (index < 0 ? Column.Saved : (Column)index)
            {
                case Column.Texture: return By(r => r.Name);
                case Column.Kind: return By(r => r.Kinds);
                case Column.Original: return By(r => (long)r.Width * r.Height);
                case Column.Result: return By(r => (long)r.NewWidth * r.NewHeight);
                case Column.Difference: return By(r => r.Difference);
                case Column.Reason: return By(r => r.ReasonText);
                default: return By(r => r.SavedBytes);
            }
        }

        protected override bool CanMultiSelect(TreeViewItem item) => false;

        protected override void SingleClickedItem(int id)
        {
            if (FindItem(id, rootItem) is Item item && item.Result.Texture != null) EditorGUIUtility.PingObject(item.Result.Texture);
        }

        protected override void RowGUI(RowGUIArgs args)
        {
            var r = ((Item)args.item).Result;
            using (new EditorGUI.DisabledScope(r.SavedBytes == 0))
                for (int i = 0; i < args.GetNumVisibleColumns(); i++)
                {
                    var rect = args.GetCellRect(i);
                    CenterRectUsingSingleLineHeight(ref rect);
                    var column = (Column)args.GetColumn(i);
                    GUI.Label(rect, new GUIContent(Text(r, column), column == Column.Reason || column == Column.Texture ? Text(r, column) : ""), column == Column.Saved || column == Column.Difference ? Right : EditorStyles.label);
                }
        }

        static string Text(TextureResult r, Column column)
        {
            switch (column)
            {
                case Column.Texture: return r.Name;
                case Column.Kind: return r.Kinds;
                case Column.Original: return $"{r.Width}x{r.Height} {r.Format}";
                case Column.Result: return r.SavedBytes == 0 ? "(keep)" : $"{r.NewWidth}x{r.NewHeight} {r.NewFormat}";
                case Column.Saved: return (r.SavedBytes / 1048576f).ToString("F2");
                case Column.Difference: return r.Difference.ToString("F2");
                default: return r.ReasonText;
            }
        }

        public static string Summary(IReadOnlyList<TextureResult> results)
            => $"{results.Count} textures | {results.Count(r => r.Replacement != null || r.SavedBytes != 0)} shrunk | {results.Sum(r => r.SavedBytes) / 1048576f:F1} MB saved";
    }
}
