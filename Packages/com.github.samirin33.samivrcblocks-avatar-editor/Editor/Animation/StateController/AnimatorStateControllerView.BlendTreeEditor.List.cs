using System;
using System.Collections.Generic;
using System.Linq;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using UnityEngine;
using AnimatorController = UnityEditor.Animations.AnimatorController;
using BlendTree = UnityEditor.Animations.BlendTree;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        private static void BtEditor_DrawChildren(
            BlendTree bt, AnimatorController controller, string assetPath,
            BlendTreeType blendType, List<string> allParams)
        {
            var btId = bt.GetInstanceID();
            var originalChildren = bt.children ?? Array.Empty<ChildMotion>();
            if (!_btChildBuffers.TryGetValue(btId, out var editableChildren))
            {
                editableChildren = originalChildren.ToList();
                _btChildBuffers[btId] = editableChildren;
            }
            else if (!BtEditor_AreChildrenEqual(originalChildren, editableChildren))
            {
                editableChildren.Clear();
                editableChildren.AddRange(originalChildren);
            }

            if (!_btChildLists.TryGetValue(btId, out var list) || list == null)
            {
                list = new ReorderableList(editableChildren, typeof(ChildMotion), true, true, false, false);
                _btChildLists[btId] = list;
            }
            else
            {
                list.list = editableChildren;
            }

            list.drawHeaderCallback = rect => EditorGUI.LabelField(rect, "Motion");
            var sharedGroups = BtEditor_FindSharedMotionGroups(editableChildren);
            list.elementHeight = EditorGUIUtility.singleLineHeight + (sharedGroups.Count > 0 ? 8f : 6f);
            var pendingDeleteIndex = -1;
            list.drawElementCallback = (rect, index, _, _) =>
            {
                if (index < 0 || index >= editableChildren.Count)
                    return;
                var c = editableChildren[index];
                if (BtEditor_DrawChildRow(rect, ref c, bt, assetPath, blendType, allParams))
                    pendingDeleteIndex = index;
                editableChildren[index] = c;
            };

            if (BtEditor_HasBlendSpacePreview(blendType))
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField("プレビュー 座標スナップ", GUILayout.Width(130f));
                _btPreviewSnapStep = Mathf.Max(0f, EditorGUILayout.FloatField(_btPreviewSnapStep, GUILayout.Width(72f)));
                if (Mathf.Approximately(_btPreviewSnapStep, 0f)) EditorGUILayout.LabelField("（0=オフ）", EditorStyles.miniLabel, GUILayout.Width(52f));
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.Space(2f);
            }

            var hasCurrent = BtEditor_TryGetBlendInputPoint(bt, out var currentX, out var currentY);
            BtEditor_DrawChildrenBlendSpacePreview(
                bt, blendType, editableChildren, controller, list, hasCurrent, currentX, currentY);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (AnimatorUi.IconButton(SamirinUi.Icons.Add, "空の Motion を追加", 28f))
                    editableChildren.Add(BtEditor_CreateEmptyChildMotion(blendType, allParams, editableChildren));

                if (AnimatorUi.IconButton(SamirinUi.Icons.BlendTree, "空の BlendTree を追加", 28f) &&
                    BtEditor_TryCreateEmbeddedEmptyBlendTree(bt, assetPath, out var subBt))
                {
                    var c = BtEditor_CreateEmptyChildMotion(blendType, allParams, editableChildren);
                    c.motion = subBt;
                    editableChildren.Add(c);
                }
            }

            list.DoLayoutList();
            BtEditor_DrawSharedMotionLinks(sharedGroups);
            BtEditor_HandleMotionDropIntoList(GUILayoutUtility.GetLastRect(), editableChildren, blendType, allParams);
            if (pendingDeleteIndex >= 0 && pendingDeleteIndex < editableChildren.Count)
            {
                editableChildren.RemoveAt(pendingDeleteIndex);
                if (list.index >= editableChildren.Count)
                    list.index = editableChildren.Count - 1;
            }

            if (!BtEditor_AreChildrenEqual(originalChildren, editableChildren))
            {
                Undo.RecordObject(bt, "Edit BlendTree Children");
                bt.children = editableChildren.ToArray();
                BtEditor_MarkEdited(bt, controller);
            }
        }

        /// <summary>子モーション 1 行（Motion・しきい値 / 座標 / Direct パラメーター・C/L/P/X ボタン）。削除ボタンが押されたら true。</summary>
        private static bool BtEditor_DrawChildRow(
            Rect rect, ref ChildMotion c, BlendTree bt, string assetPath, BlendTreeType blendType, List<string> allParams)
        {
            var y = rect.y + 2f;
            var h = EditorGUIUtility.singleLineHeight;
            var x = rect.x;
            const float actionsW = 100f;
            var motionW = Mathf.Min(220f, Mathf.Max(100f, rect.width * 0.38f));
            var actionX = rect.xMax - actionsW;

            var motionRect = new Rect(x, y, motionW, h);
            c.motion = (Motion)EditorGUI.ObjectField(motionRect, c.motion, typeof(Motion), false);
            x = motionRect.xMax + 6f;

            if (blendType == BlendTreeType.Simple1D)
            {
                c.threshold = EditorGUI.FloatField(new Rect(x, y, 64f, h), c.threshold);
            }
            else if (blendType == BlendTreeType.Direct)
            {
                // 右端の操作ボタン（とリンク表示）までの残り幅をテキスト＋選択に使う
                var rightLimit = actionX - (BtEditor_IsLinkedMotion(c) ? 20f : 4f);
                var paramW = Mathf.Max(80f, rightLimit - x);
                c.directBlendParameter = DrawTextOrSelectFieldInlineRect(new Rect(x, y, paramW, h), c.directBlendParameter, allParams);
            }
            else
            {
                var px = EditorGUI.FloatField(new Rect(x, y, 52f, h), c.position.x);
                var py = EditorGUI.FloatField(new Rect(x + 56f, y, 52f, h), c.position.y);
                c.position = new Vector2(px, py);
            }

            if (BtEditor_IsLinkedMotion(c))
                GUI.Label(new Rect(actionX - 18f, y, 16f, h), "🔗", EditorStyles.miniLabel);

            const float btnW = 22f;
            const float btnStep = btnW + 1f;
            if (GUI.Button(new Rect(actionX, y, btnW, h), "C", EditorStyles.miniButton))
                BtEditor_CopyChildMotion(c, BtCopyMode.Clone);
            if (GUI.Button(new Rect(actionX + btnStep, y, btnW, h), "L", EditorStyles.miniButton))
                BtEditor_CopyChildMotion(c, BtCopyMode.Link);
            using (new EditorGUI.DisabledScope(!_btClipboard.HasData))
            {
                if (GUI.Button(new Rect(actionX + btnStep * 2f, y, btnW, h), "P", EditorStyles.miniButton))
                    c = BtEditor_PasteAsChildMotion(c, bt, assetPath);
            }

            return GUI.Button(new Rect(actionX + btnStep * 3f, y, btnW, h), "X", EditorStyles.miniButton);
        }

        private static ChildMotion BtEditor_CreateEmptyChildMotion(
            BlendTreeType blendType, List<string> allParams, IReadOnlyList<ChildMotion> existing = null)
        {
            var directDefaultParam = string.Empty;
            if (blendType == BlendTreeType.Direct)
            {
                directDefaultParam = Samirin33.AvatarEditor.Animation.Editor.AnimatorDefaultSetting
                    .ResolveDirectBlendParameter(existing);
                if (string.IsNullOrEmpty(directDefaultParam))
                    directDefaultParam = allParams?.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? directDefaultParam;
            }

            return new ChildMotion
            {
                motion = null,
                threshold = 0f,
                position = Vector2.zero,
                timeScale = 1f,
                cycleOffset = 0f,
                directBlendParameter = directDefaultParam,
                mirror = false
            };
        }

        private static bool BtEditor_TryCreateEmbeddedEmptyBlendTree(BlendTree hostBt, string hostAssetPath, out BlendTree subBt)
        {
            subBt = null;
            if (hostBt == null)
                return false;
            if (!AssetDatabase.Contains(hostBt) || string.IsNullOrEmpty(hostAssetPath))
            {
                Debug.LogWarning("BlendTree のアセット先が取得できないため、空のBlendTreeを追加できません。");
                return false;
            }
            subBt = BtEditor_AddEmbeddedBlendTree(
                new BlendTree { name = "New BlendTree", blendType = BlendTreeType.Simple1D }, hostBt, "Add Empty BlendTree");
            SaveOwningAssets(hostBt);
            return true;
        }

        private static void BtEditor_HandleMotionDropIntoList(
            Rect listRect, List<ChildMotion> editableChildren, BlendTreeType blendType, List<string> allParams)
        {
            var e = Event.current;
            if (e == null || editableChildren == null)
                return;
            if (!listRect.Contains(e.mousePosition))
                return;
            if (e.type != EventType.DragUpdated && e.type != EventType.DragPerform)
                return;

            var refs = DragAndDrop.objectReferences;
            if (!refs.Any(o => o is Motion))
                return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                foreach (var motion in refs.OfType<Motion>())
                {
                    var c = BtEditor_CreateEmptyChildMotion(blendType, allParams, editableChildren);
                    c.motion = motion;
                    editableChildren.Add(c);
                }
            }
            e.Use();
        }
    }
}
