using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using UnityEngine;
using Object = UnityEngine.Object;
using AnimatorController = UnityEditor.Animations.AnimatorController;
using BlendTree = UnityEditor.Animations.BlendTree;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        [Serializable]
        private class BlendTreeNodeData
        {
            public string name;
            public int blendType;
            public string blendParameter;
            public string blendParameterY;
            public float minThreshold;
            public float maxThreshold;
            public bool useAutomaticThresholds;
            public bool normalizeBlendValues;
            public List<BlendTreeChildNodeData> children = new List<BlendTreeChildNodeData>();
        }

        [Serializable]
        private class BlendTreeChildNodeData
        {
            public bool isEmbeddedBlendTree;
            public BlendTreeNodeData subTree;
            public string motionGuid;
            public float threshold;
            public float posX;
            public float posY;
            public float timeScale = 1f;
            public float cycleOffset;
            public string directBlendParameter;
            public bool mirror;
        }

        private enum BtClipboardKind { None, BlendTree, ChildMotion }
        private enum BtCopyMode { Clone, Link }

        /// <summary>BlendTree 全体と ChildMotion 単体のコピーを共用するクリップボード。</summary>
        private sealed class BtClipboard
        {
            public BtClipboardKind kind = BtClipboardKind.None;
            public BtCopyMode copyMode = BtCopyMode.Clone;

            /// <summary>BlendTree 全体、または子が BlendTree の ChildMotion の複製用データ。</summary>
            public string blendTreeJson;

            public ChildMotion childMotion;

            /// <summary>Link コピー元の InstanceID（リンク関係の表示・リンクペースト用）。</summary>
            public int linkedMotionInstanceId;
            public int linkedBlendTreeInstanceId;

            public bool HasData => kind != BtClipboardKind.None;
        }

        private static readonly BtClipboard _btClipboard = new BtClipboard();

        private static void BtEditor_CopyBlendTree(BlendTree bt, BtCopyMode mode)
        {
            if (bt == null) return;
            _btClipboard.kind = BtClipboardKind.BlendTree;
            _btClipboard.copyMode = mode;
            _btClipboard.blendTreeJson = JsonUtility.ToJson(BtEditor_Serialize(bt), true);
            _btClipboard.childMotion = default;
            _btClipboard.linkedBlendTreeInstanceId = bt.GetInstanceID();
            _btClipboard.linkedMotionInstanceId = 0;
        }

        private static void BtEditor_CopyChildMotion(ChildMotion c, BtCopyMode mode)
        {
            _btClipboard.kind = BtClipboardKind.ChildMotion;
            _btClipboard.copyMode = mode;
            _btClipboard.childMotion = c;
            _btClipboard.blendTreeJson = null;
            _btClipboard.linkedMotionInstanceId = c.motion != null ? c.motion.GetInstanceID() : 0;
            _btClipboard.linkedBlendTreeInstanceId = 0;

            if (c.motion is BlendTree subBt)
            {
                _btClipboard.blendTreeJson = JsonUtility.ToJson(BtEditor_Serialize(subBt), true);
                _btClipboard.linkedBlendTreeInstanceId = subBt.GetInstanceID();
            }
        }

        private static BlendTree BtEditor_GetLinkedSourceBlendTree() =>
            EditorUtility.InstanceIDToObject(_btClipboard.linkedBlendTreeInstanceId) as BlendTree;

        /// <summary>クリップボードの BlendTree データから、<paramref name="assetPath"/> のアセットに内包した新しい BlendTree を作る。</summary>
        private static BlendTree BtEditor_InstantiateClipboardBlendTree(BlendTree hostBt, string assetPath, string undoName)
        {
            if (string.IsNullOrEmpty(_btClipboard.blendTreeJson) || hostBt == null || string.IsNullOrEmpty(assetPath))
                return null;
            var data = JsonUtility.FromJson<BlendTreeNodeData>(_btClipboard.blendTreeJson);
            if (data == null)
                return null;
            var targetAsset = AssetDatabase.LoadMainAssetAtPath(assetPath);
            if (targetAsset == null)
                return null;
            var bt = BtEditor_AddEmbeddedBlendTree(new BlendTree(), targetAsset, undoName);
            BtEditor_ApplyData(bt, data, assetPath);
            return bt;
        }

        /// <summary>クリップボードの内容を BlendTree 全体に適用する（ChildMotion の場合は子として追加）。</summary>
        private static void BtEditor_PasteUnified(BlendTree bt, AnimatorController controller, string assetPath)
        {
            if (bt == null || !_btClipboard.HasData) return;

            if (_btClipboard.kind == BtClipboardKind.BlendTree)
            {
                if (string.IsNullOrEmpty(_btClipboard.blendTreeJson)) return;
                var data = JsonUtility.FromJson<BlendTreeNodeData>(_btClipboard.blendTreeJson);
                if (data == null) return;

                if (_btClipboard.copyMode == BtCopyMode.Link && controller != null)
                {
                    var srcBt = BtEditor_GetLinkedSourceBlendTree();
                    if (srcBt != null && srcBt != bt)
                    {
                        Undo.RegisterCompleteObjectUndo(controller, "Link Paste BlendTree");
                        BtEditor_ReplaceRefsInController(controller, bt, srcBt);
                        SaveOwningAssets(controller);
                        SelectForInspector(srcBt);
                        InternalEditorUtility.RepaintAllViews();
                        return;
                    }
                    // コピー元が見つからない場合は複製としてデータを上書きする
                }

                // 子の破棄を挟むため RecordObject の差分ではなく完全スナップショットで記録する
                Undo.RegisterCompleteObjectUndo(bt, "Paste BlendTree");
                BtEditor_DestroyEmbeddedSubtrees(bt, assetPath);
                BtEditor_ApplyData(bt, data, assetPath);
            }
            else if (_btClipboard.kind == BtClipboardKind.ChildMotion)
            {
                var newChild = BtEditor_PasteAsChildMotion(_btClipboard.childMotion, bt, assetPath);
                Undo.RecordObject(bt, "Paste ChildMotion into BlendTree");
                bt.children = bt.children.Append(newChild).ToArray();
            }
            else
            {
                return;
            }

            SaveOwningAssets(bt, controller);
            InternalEditorUtility.RepaintAllViews();
        }

        /// <summary>クリップボードの内容を ChildMotion としてペーストする。Link は同じ参照、Clone は BlendTree を複製する。</summary>
        private static ChildMotion BtEditor_PasteAsChildMotion(ChildMotion fallback, BlendTree hostBt, string assetPath)
        {
            var isLink = _btClipboard.copyMode == BtCopyMode.Link;
            switch (_btClipboard.kind)
            {
                case BtClipboardKind.ChildMotion:
                {
                    var c = _btClipboard.childMotion;
                    if (!isLink && c.motion is BlendTree)
                    {
                        var cloned = BtEditor_InstantiateClipboardBlendTree(hostBt, assetPath, "Paste ChildMotion");
                        if (cloned != null)
                            c.motion = cloned;
                    }
                    return c;
                }
                case BtClipboardKind.BlendTree:
                {
                    var src = isLink ? BtEditor_GetLinkedSourceBlendTree() : null;
                    if (src == null)
                        src = BtEditor_InstantiateClipboardBlendTree(hostBt, assetPath, "Paste BlendTree");
                    if (src == null)
                        return fallback;
                    var c = fallback;
                    c.motion = src;
                    return c;
                }
                default:
                    return fallback;
            }
        }

        /// <summary>指定の ChildMotion がリンクコピー元と同じ Motion を参照しているか。</summary>
        private static bool BtEditor_IsLinkedMotion(ChildMotion c)
        {
            if (c.motion == null) return false;
            if (!_btClipboard.HasData || _btClipboard.copyMode != BtCopyMode.Link) return false;

            var motionId = c.motion.GetInstanceID();
            return (_btClipboard.linkedMotionInstanceId != 0 && motionId == _btClipboard.linkedMotionInstanceId) ||
                   (_btClipboard.linkedBlendTreeInstanceId != 0 && motionId == _btClipboard.linkedBlendTreeInstanceId);
        }

        /// <summary>同じ Motion を 2 件以上の子が共有しているとき、Motion の InstanceID → 子 index 一覧。</summary>
        private static Dictionary<int, List<int>> BtEditor_FindSharedMotionGroups(IReadOnlyList<ChildMotion> children)
        {
            if (children == null)
                return new Dictionary<int, List<int>>();
            return children
                .Select((c, i) => (motion: c.motion, index: i))
                .Where(x => x.motion != null)
                .GroupBy(x => x.motion.GetInstanceID())
                .Where(g => g.Count() >= 2)
                .ToDictionary(g => g.Key, g => g.Select(x => x.index).ToList());
        }

        private static void BtEditor_DrawSharedMotionLinks(Dictionary<int, List<int>> sharedGroups)
        {
            if (sharedGroups == null || sharedGroups.Count == 0)
                return;

            var linkStyle = new GUIStyle(EditorStyles.miniLabel) { richText = true, wordWrap = true };
            linkStyle.normal.textColor = new Color(0.4f, 0.75f, 1f, 1f);

            EditorGUILayout.LabelField("🔗 リンク関係", EditorStyles.miniLabel);
            foreach (var kvp in sharedGroups)
            {
                var motionObj = EditorUtility.InstanceIDToObject(kvp.Key);
                var motionName = motionObj != null ? motionObj.name : "(?)";
                var indices = string.Join(", ", kvp.Value.Select(i => $"#{i + 1}"));
                EditorGUILayout.LabelField($"  {motionName}: {indices} が同一参照", linkStyle);
            }
            EditorGUILayout.Space(2f);
        }

        private static void BtEditor_DrawClipboardInfo()
        {
            if (!_btClipboard.HasData) return;

            var isLink = _btClipboard.copyMode == BtCopyMode.Link;
            var kindLabel = _btClipboard.kind == BtClipboardKind.BlendTree ? "BlendTree" : "ChildMotion";
            var info = $"📋 クリップボード: {kindLabel} ({(isLink ? "リンク" : "複製")})";

            if (isLink)
            {
                var linkedId = _btClipboard.linkedBlendTreeInstanceId != 0
                    ? _btClipboard.linkedBlendTreeInstanceId
                    : _btClipboard.linkedMotionInstanceId;
                var linkedObj = linkedId != 0 ? EditorUtility.InstanceIDToObject(linkedId) : null;
                info += linkedObj != null ? $" → {linkedObj.name}" : " → (元オブジェクト消失)";
            }

            var style = new GUIStyle(EditorStyles.label) { fontSize = 10, richText = true };
            var color = isLink ? new Color(0.3f, 0.7f, 1f, 0.15f) : new Color(0.5f, 0.5f, 0.5f, 0.1f);
            var rect = EditorGUILayout.GetControlRect(false, 20f);
            EditorGUI.DrawRect(rect, color);
            EditorGUI.LabelField(rect, info, style);
        }

        private static BlendTreeNodeData BtEditor_Serialize(BlendTree bt)
        {
            var btPath = AssetDatabase.GetAssetPath(bt);
            var data = new BlendTreeNodeData
            {
                name = bt.name,
                blendType = (int)bt.blendType,
                blendParameter = bt.blendParameter,
                blendParameterY = bt.blendParameterY,
                minThreshold = bt.minThreshold,
                maxThreshold = bt.maxThreshold,
                useAutomaticThresholds = bt.useAutomaticThresholds,
                normalizeBlendValues = BtEditor_TryGetNormalizedBlendValues(bt, out var norm) && norm
            };

            foreach (var c in bt.children)
            {
                var cd = new BlendTreeChildNodeData
                {
                    threshold = c.threshold,
                    posX = c.position.x,
                    posY = c.position.y,
                    timeScale = Mathf.Approximately(c.timeScale, 0f) ? 1f : c.timeScale,
                    cycleOffset = c.cycleOffset,
                    directBlendParameter = c.directBlendParameter,
                    mirror = c.mirror
                };

                if (c.motion is BlendTree subBt)
                {
                    var subPath = AssetDatabase.GetAssetPath(subBt);
                    cd.isEmbeddedBlendTree = subPath == btPath;
                    cd.subTree = BtEditor_Serialize(subBt);
                    if (!cd.isEmbeddedBlendTree)
                        cd.motionGuid = AssetDatabase.AssetPathToGUID(subPath);
                }
                else if (c.motion != null)
                {
                    cd.motionGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(c.motion));
                }

                data.children.Add(cd);
            }
            return data;
        }

        private static void BtEditor_ApplyData(BlendTree bt, BlendTreeNodeData data, string assetPath)
        {
            bt.name = data.name ?? bt.name;
            bt.blendType = (BlendTreeType)data.blendType;
            bt.blendParameter = data.blendParameter ?? "";
            bt.blendParameterY = data.blendParameterY ?? "";
            bt.minThreshold = data.minThreshold;
            bt.maxThreshold = data.maxThreshold;
            bt.useAutomaticThresholds = data.useAutomaticThresholds;
            BtEditor_SetNormalizedBlendValues(bt, data.normalizeBlendValues);

            var targetAsset = AssetDatabase.LoadMainAssetAtPath(assetPath);
            var newChildren = new List<ChildMotion>();

            foreach (var cd in data.children ?? new List<BlendTreeChildNodeData>())
            {
                Motion motion = null;
                if (cd.isEmbeddedBlendTree && cd.subTree != null)
                {
                    var subBt = BtEditor_AddEmbeddedBlendTree(new BlendTree(), targetAsset, "Paste BlendTree");
                    BtEditor_ApplyData(subBt, cd.subTree, assetPath);
                    motion = subBt;
                }
                else if (!string.IsNullOrEmpty(cd.motionGuid))
                {
                    var motionPath = AssetDatabase.GUIDToAssetPath(cd.motionGuid);
                    if (!string.IsNullOrEmpty(motionPath))
                        motion = AssetDatabase.LoadAssetAtPath<Motion>(motionPath);
                }

                newChildren.Add(new ChildMotion
                {
                    motion = motion,
                    threshold = cd.threshold,
                    position = new Vector2(cd.posX, cd.posY),
                    timeScale = Mathf.Approximately(cd.timeScale, 0f) ? 1f : cd.timeScale,
                    cycleOffset = cd.cycleOffset,
                    directBlendParameter = cd.directBlendParameter ?? "",
                    mirror = cd.mirror
                });
            }
            bt.children = newChildren.ToArray();
        }

        private static void BtEditor_DestroyEmbeddedSubtrees(BlendTree bt, string ownerAssetPath)
        {
            if (bt == null) return;
            foreach (var c in bt.children)
            {
                if (c.motion is BlendTree sub && AssetDatabase.GetAssetPath(sub) == ownerAssetPath)
                {
                    BtEditor_DestroyEmbeddedSubtrees(sub, ownerAssetPath);
                    Undo.DestroyObjectImmediate(sub);
                }
            }
        }
    }
}
