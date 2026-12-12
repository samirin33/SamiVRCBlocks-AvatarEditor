#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Samirin33.Editor;
using Samirin33.AvatarEditor.Animation.Editor;

namespace Samirin33.SamirinVRCUtility.AvatarEditor
{
    /// <summary>クリップ一覧 1 回分の描画で共有する状態。</summary>
    internal sealed class ClipListDrawContext
    {
        public string ControllerPath;
        public GameObject ActiveRoot;
        public Animator Animator;
        public AnimationClip ActiveClip;
        public AnimationClipSelectorSettings Settings;
        public Dictionary<string, bool> FoldoutState;
        public string SearchFilter;
        public bool OpenAnimationWindowOnClipSelect;
        /// <summary>計算済みなら競合エントリ（競合なしは空配列）、未計算なら null。</summary>
        public Func<AnimationClip, ConflictEntry[]> GetPathConflicts;
        /// <summary>null なら Animation ウィンドウへ反映する既定動作。</summary>
        public Action<AnimationClip> ClipSelectOverride;
    }

    /// <summary>クリップ一覧（フォールダウン・各行・警告アイコン）の描画。</summary>
    public partial class AnimationClipSelector
    {
        private const float ClipRowHeight = 16f;
        private const float HeaderFoldoutHeight = 16f;
        private const string ConflictIconName = "sv_icon_dot15_pix16_gizmo";
        private const string MissingIconName = "sv_icon_dot12_pix16_gizmo";

        private static GUIStyle _headerFoldoutStyle;

        private static GUIStyle HeaderFoldoutStyle
        {
            get
            {
                if (_headerFoldoutStyle == null)
                {
                    // miniLabel 相当の小ささにしつつ、上下を潰して見切れないようにする
                    _headerFoldoutStyle = new GUIStyle(EditorStyles.foldout)
                    {
                        fontSize = EditorStyles.miniLabel.fontSize,
                        fontStyle = FontStyle.Normal,
                        alignment = TextAnchor.MiddleLeft,
                        clipping = TextClipping.Overflow,
                        fixedHeight = 0f,
                    };
                    _headerFoldoutStyle.margin = new RectOffset(0, 0, 0, 0);
                    _headerFoldoutStyle.padding = new RectOffset(
                        _headerFoldoutStyle.padding.left, 2, 1, 1);
                }
                return _headerFoldoutStyle;
            }
        }

        internal static GUIContent IconContent(string iconName, string fallbackText, string tooltip)
        {
            var content = EditorGUIUtility.IconContent(iconName);
            if (content == null)
                return new GUIContent(fallbackText, tooltip);
            content.tooltip = tooltip;
            return content;
        }

        private static bool HasConflict(ConflictEntry[] entries) => entries != null && entries.Length > 0;

        /// <summary>レイヤー（isLayer）またはサブグループのフォールダウンと、展開時はその中身を描画する。検索で 0 件なら何も描かない。Alt+クリックで配下もまとめて開閉。</summary>
        internal static void DrawGroupFoldout(ClipListDrawContext ctx, ClipGroup group, string name, string path, bool isLayer)
        {
            var matchingCount = GetMatchingClipCount(group, ctx.SearchFilter);
            var hasSearch = !string.IsNullOrEmpty(ctx.SearchFilter);
            if (hasSearch && matchingCount == 0)
                return;

            var key = ctx.ControllerPath + "|" + path;
            if (!ctx.FoldoutState.TryGetValue(key, out var expanded))
                expanded = true;

            var blockHeight = HeaderFoldoutHeight + ctx.Settings.ItemSpacing;
            var foldoutRect = EditorGUILayout.GetControlRect(false, blockHeight);
            if (!expanded && ctx.ActiveClip != null && ContainsClip(group, ctx.ActiveClip))
                EditorGUI.DrawRect(foldoutRect, new Color(0.3f, 0.5f, 0.8f, isLayer ? 0.1f : 0.15f));

            var countLabel = hasSearch ? $"{matchingCount}/{group.TotalClipCount}件" : $"{group.TotalClipCount}件";
            var foldoutLabel = new GUIContent(
                $"{name} ({countLabel})",
                "Alt+クリック: 配下のフォールアウトもまとめて開閉");
            var prevExpanded = expanded;
            expanded = EditorGUI.Foldout(
                new Rect(foldoutRect.x, foldoutRect.y, foldoutRect.width, HeaderFoldoutHeight),
                expanded,
                foldoutLabel,
                true,
                HeaderFoldoutStyle);
            if (expanded != prevExpanded && Event.current.alt)
                SetGroupFoldouts(group, ctx.ControllerPath, path, expanded, ctx.FoldoutState);
            else
                ctx.FoldoutState[key] = expanded;

            if (!expanded)
            {
                DrawFoldoutIssueIcons(group, foldoutRect, ctx);
                return;
            }

            var oldBg = GUI.backgroundColor;
            GUI.backgroundColor = isLayer ? new Color(0.97f, 0.98f, 1f) : new Color(0.92f, 0.94f, 1f);
            SamirinUi.BeginSection();
            GUI.backgroundColor = oldBg;
            var indent = isLayer ? 1 : 2;
            EditorGUI.indentLevel += indent;
            DrawClipGroup(group, path, ctx);
            EditorGUI.indentLevel -= indent;
            EditorGUILayout.EndVertical();
        }

        private static void DrawFoldoutIssueIcons(ClipGroup group, Rect foldoutRect, ClipListDrawContext ctx)
        {
            if (group == null || ctx.ActiveRoot == null)
                return;

            var hasConflict = GroupHasVisibleClip(group, ctx, clip => HasConflict(ctx.GetPathConflicts?.Invoke(clip)));
            var hasMissing = GroupHasVisibleClip(group, ctx,
                clip => AnimationClipBindingPathUtility.GetMissingBindingPathCount(ctx.ActiveRoot.transform, clip) > 0);
            if (!hasConflict && !hasMissing)
                return;

            var iconX = foldoutRect.xMax - 6f;
            if (hasConflict)
            {
                GUI.Label(new Rect(iconX - 20f, foldoutRect.y, 20f, HeaderFoldoutHeight),
                    IconContent(ConflictIconName, "!", "この配下にコンフリクトがあります"));
                iconX -= 22f;
            }

            if (hasMissing)
            {
                GUI.Label(new Rect(iconX - 20f, foldoutRect.y, 20f, HeaderFoldoutHeight),
                    IconContent(MissingIconName, "M", "この配下に Missing があります"));
            }
        }

        /// <summary>検索に一致し、無視対象でないクリップのうち predicate を満たすものが配下にあるか。</summary>
        private static bool GroupHasVisibleClip(ClipGroup group, ClipListDrawContext ctx, Func<AnimationClip, bool> predicate)
        {
            if (group == null)
                return false;

            foreach (var clip in group.Clips)
            {
                if (clip == null || !ClipMatchesSearch(clip, ctx.SearchFilter) || ctx.Settings.IsIgnoredClip(clip))
                    continue;
                if (predicate(clip))
                    return true;
            }

            return group.Children.Any(child => GroupHasVisibleClip(child, ctx, predicate));
        }

        private static void DrawClipGroup(ClipGroup group, string pathPrefix, ClipListDrawContext ctx)
        {
            var animatorScopePath = string.IsNullOrEmpty(group.AnimatorScopePath) ? pathPrefix : group.AnimatorScopePath;
            var indentPx = (pathPrefix.Split('|').Length - 1) * 16;

            // BlendTree 入れ子: children 登録順（Clip と入れ子 BT を混在）
            if (group.OrderedItems != null)
            {
                var rowIndex = 0;
                foreach (var item in group.OrderedItems)
                {
                    if (item == null) continue;
                    if (item.Child != null)
                    {
                        DrawGroupFoldout(ctx, item.Child, item.Child.Name, pathPrefix + "|" + item.Child.Name, isLayer: false);
                        continue;
                    }

                    if (item.Clip == null || !ClipMatchesSearch(item.Clip, ctx.SearchFilter))
                        continue;
                    DrawClipRow(ctx, item.Clip, rowIndex++, indentPx, animatorScopePath);
                }
                return;
            }

            foreach (var child in group.Children)
                DrawGroupFoldout(ctx, child, child.Name, pathPrefix + "|" + child.Name, isLayer: false);

            if (group.Clips.Count == 0)
                return;

            var sortedClips = group.Clips.OrderBy(c => c != null ? c.name : "").ToList();
            for (int i = 0; i < sortedClips.Count; i++)
            {
                var clip = sortedClips[i];
                if (clip == null || !ClipMatchesSearch(clip, ctx.SearchFilter)) continue;
                DrawClipRow(ctx, clip, i, indentPx, animatorScopePath);
            }
        }

        private static void DrawClipRow(ClipListDrawContext ctx, AnimationClip clip, int index, int indentPx, string animatorScopePath)
        {
            var isActive = clip == ctx.ActiveClip;
            var bgColor = isActive
                ? new Color(0.3f, 0.5f, 0.8f, 0.25f)
                : (index % 2 == 0 ? new Color(1, 1, 1, 0.04f) : Color.clear);

            EditorGUILayout.BeginVertical();
            var rect = EditorGUILayout.GetControlRect(false, ClipRowHeight + ctx.Settings.ItemSpacing);
            if (indentPx > 0)
            {
                rect.x += indentPx;
                rect.width -= indentPx;
            }
            EditorGUI.DrawRect(rect, bgColor);

            var isIgnoredClip = ctx.Settings.IsIgnoredClip(clip);
            var conflictEntries = ctx.GetPathConflicts?.Invoke(clip);
            var hasMultiLayerConflict = !isIgnoredClip && HasConflict(conflictEntries);
            var missingBindingCount = isIgnoredClip ? 0 : AnimationClipBindingPathUtility.GetMissingBindingPathCount(ctx.ActiveRoot.transform, clip);
            var rightMargin = 54f + 6f;
            if (hasMultiLayerConflict) rightMargin += 26f;
            if (missingBindingCount > 0) rightMargin += 26f;

            var btnRect = new Rect(rect.x + 8, rect.y, rect.width - rightMargin, ClipRowHeight);
            var labelStyle = isActive ? EditorStyles.boldLabel : EditorStyles.label;
            if (GUI.Button(btnRect, new GUIContent((isActive ? "● " : "  ") + clip.name, clip.name), labelStyle))
                OnClipClicked(ctx, clip);

            var iconX = rect.xMax - 54;
            if (hasMultiLayerConflict)
            {
                var content = IconContent(ConflictIconName, "!",
                    $"異なるレイヤーで同一パスを制御しようとしています。(警告パス数:{conflictEntries.Length}個)\nクリックで対象パスを表示");
                if (IssueIconButton(new Rect(iconX - 26, rect.y, 26, ClipRowHeight), content))
                    ShowConflictPathsInAnimationWindow(clip, conflictEntries, ctx.ActiveRoot);
                iconX -= 26;
            }

            if (missingBindingCount > 0)
            {
                var content = IconContent(MissingIconName, "M",
                    $"ルートオブジェクトから見て存在しない Transform パスにバインドされたキーがあります。(Missing パス数:{missingBindingCount}個)\nクリックで詳細と置換・削除");
                if (IssueIconButton(new Rect(iconX - 26, rect.y, 26, ClipRowHeight), content))
                {
                    ShowMissingBindingsPopup(clip, ctx.ActiveRoot);
                    AnimationWindowHelper.EnsureAnimationWindowOpenAndSetClip(clip);
                }
            }

            var animatorRect = new Rect(rect.xMax - 54, rect.y, 24, ClipRowHeight);
            if (GUI.Button(animatorRect, IconContent("AnimatorStateMachine Icon", "A", "Animatorでの使用箇所を選択")))
                SelectUsageInAnimator(ctx.Animator.gameObject, ctx.Animator.runtimeAnimatorController, clip, animatorScopePath);

            var zoomRect = new Rect(rect.xMax - 26, rect.y, 24, ClipRowHeight);
            if (GUI.Button(zoomRect, EditorGUIUtility.IconContent("AnimationClip Icon")))
            {
                EditorGUIUtility.PingObject(clip);
                Selection.activeObject = clip;
                EditorApplication.ExecuteMenuItem("Window/General/Project");
            }

            EditorGUILayout.EndVertical();
        }

        /// <summary>枠無しボタンで矩形全体を当たり判定にし、その上にアイコンを描く。</summary>
        private static bool IssueIconButton(Rect rect, GUIContent icon)
        {
            var clicked = GUI.Button(rect, GUIContent.none, GUIStyle.none);
            GUI.Label(rect, icon);
            return clicked;
        }

        private static void OnClipClicked(ClipListDrawContext ctx, AnimationClip clip)
        {
            if (ctx.ClipSelectOverride != null)
            {
                ctx.ClipSelectOverride(clip);
                return;
            }

            var activeRoot = ctx.ActiveRoot;
            var currentSelection = Selection.activeGameObject;
            var shouldChangeSelection =
                activeRoot != null &&
                (currentSelection == null ||
                 (currentSelection != activeRoot && !currentSelection.transform.IsChildOf(activeRoot.transform)));
            if (shouldChangeSelection)
                Selection.activeGameObject = activeRoot;

            if (ctx.OpenAnimationWindowOnClipSelect)
                AnimationWindowHelper.EnsureAnimationWindowOpenAndSetClip(clip);
            else
                AnimationWindowHelper.SetAnimationWindowClip(clip);

            _pendingClipSelection = clip;
            AnimationClipSelectorStateManager.NotifyClipSelected(ctx.ControllerPath, clip);
        }

        /// <summary>Animation ウィンドウに対象クリップをセットし、競合パス＋属性の詳細は専用ウィンドウで表示する。</summary>
        private static void ShowConflictPathsInAnimationWindow(AnimationClip clip, ConflictEntry[] conflictEntries, GameObject root)
        {
            if (clip == null || conflictEntries == null || conflictEntries.Length == 0) return;
            AnimationWindowHelper.EnsureAnimationWindowOpenAndSetClip(clip);
            ClipConflictDetailsWindow.Open(clip, conflictEntries, root);
        }

        private static void ShowMissingBindingsPopup(AnimationClip clip, GameObject root)
        {
            if (clip == null || root == null) return;

            var animator = GetAnimatorFromRoot(root);
            var controllerClips = animator != null && animator.runtimeAnimatorController != null
                ? GetAllAnimationClips(animator.runtimeAnimatorController)
                : new List<AnimationClip> { clip };
            ClipMissingBindingDetailsWindow.Open(clip, root, controllerClips);
        }
    }
}
#endif
