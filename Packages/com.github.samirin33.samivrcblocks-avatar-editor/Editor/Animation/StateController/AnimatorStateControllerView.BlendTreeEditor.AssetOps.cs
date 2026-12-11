using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using UnityEngine;
using Object = UnityEngine.Object;
using AnimatorController = UnityEditor.Animations.AnimatorController;
using AnimatorControllerLayer = UnityEditor.Animations.AnimatorControllerLayer;
using BlendTree = UnityEditor.Animations.BlendTree;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        // ---- 内包⇔アセット判定・親探索 ----

        private static bool BtEditor_IsMainBlendTreeAsset(BlendTree bt)
        {
            if (bt == null) return false;
            var p = AssetDatabase.GetAssetPath(bt);
            return !string.IsNullOrEmpty(p) && ReferenceEquals(AssetDatabase.LoadMainAssetAtPath(p), bt);
        }

        private static bool BtEditor_IsEmbeddedSubAsset(BlendTree bt) =>
            bt != null && AssetDatabase.Contains(bt) && !BtEditor_IsMainBlendTreeAsset(bt);

        private static bool BtEditor_TryFindAssetParentBlendTreeInSameAsset(BlendTree child, out BlendTree parent)
        {
            parent = null;
            if (child == null) return false;
            var path = AssetDatabase.GetAssetPath(child);
            if (string.IsNullOrEmpty(path)) return false;
            parent = AssetDatabase.LoadAllAssetsAtPath(path).OfType<BlendTree>().FirstOrDefault(cand =>
                cand != null && !ReferenceEquals(cand, child) &&
                BtEditor_IsMainBlendTreeAsset(cand) && BtEditor_IsReferencedBy(cand, child));
            return parent != null;
        }

        private static int _btAssetParentCacheTargetId;
        private static BlendTree _btAssetParentCacheResult;
        private static double _btAssetParentCacheTime = double.NegativeInfinity;
        private const double BtAssetParentCacheSeconds = 1.0;

        /// <summary>OnGUI から毎フレーム呼ばれるため、全体検索の結果を短時間キャッシュする。</summary>
        private static bool BtEditor_TryFindAnyAssetParentBlendTreeCached(BlendTree target, out BlendTree parent)
        {
            parent = null;
            if (target == null) return false;
            var now = EditorApplication.timeSinceStartup;
            var id = target.GetInstanceID();
            if (id != _btAssetParentCacheTargetId || now - _btAssetParentCacheTime > BtAssetParentCacheSeconds)
            {
                BtEditor_TryFindAnyAssetParentBlendTree(target, out _btAssetParentCacheResult);
                _btAssetParentCacheTargetId = id;
                _btAssetParentCacheTime = now;
            }
            parent = _btAssetParentCacheResult;
            return parent != null;
        }

        private static bool BtEditor_TryFindAnyAssetParentBlendTree(BlendTree target, out BlendTree parent)
        {
            parent = null;
            if (target == null) return false;

            var targetPath = AssetDatabase.GetAssetPath(target);
            var targetDir = string.IsNullOrEmpty(targetPath) ? null : Path.GetDirectoryName(targetPath)?.Replace('\\', '/');
            var visited = new HashSet<string>();

            // 親は同じフォルダにあることが多いので、先に近傍だけを探してから全体検索に落とす
            if (!string.IsNullOrEmpty(targetDir) && AssetDatabase.IsValidFolder(targetDir) &&
                BtEditor_TryFindAssetParentIn(AssetDatabase.FindAssets("t:BlendTree", new[] { targetDir }), target, visited, out parent))
                return true;

            return BtEditor_TryFindAssetParentIn(AssetDatabase.FindAssets("t:BlendTree"), target, visited, out parent);
        }

        private static bool BtEditor_TryFindAssetParentIn(string[] guids, BlendTree target, HashSet<string> visited, out BlendTree parent)
        {
            parent = null;
            foreach (var guid in guids)
            {
                var p = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(p) || !visited.Add(p)) continue;
                // t:BlendTree は BlendTree を内包する .controller も返すため、メインが BlendTree のものだけをロードする
                if (AssetDatabase.GetMainAssetTypeAtPath(p) != typeof(BlendTree)) continue;
                var cand = AssetDatabase.LoadMainAssetAtPath(p) as BlendTree;
                if (cand == null || ReferenceEquals(cand, target)) continue;
                if (BtEditor_IsReferencedBy(cand, target))
                {
                    parent = cand;
                    return true;
                }
            }
            return false;
        }

        private static bool BtEditor_IsReferencedBy(BlendTree parent, BlendTree target)
        {
            if (parent == null) return false;
            foreach (var c in parent.children)
            {
                if (ReferenceEquals(c.motion, target)) return true;
                if (c.motion is BlendTree sub && BtEditor_IsReferencedBy(sub, target)) return true;
            }
            return false;
        }

        private static bool BtEditor_IsMotionReferencing(Motion motion, BlendTree target) =>
            ReferenceEquals(motion, target) || (motion is BlendTree bt && BtEditor_IsReferencedBy(bt, target));

        /// <summary>同期レイヤーなら、同期元ステートと Override Motion の組を列挙する。</summary>
        private static IEnumerable<(AnimatorState state, Motion motion)> BtEditor_EnumerateSyncedOverrideMotions(
            AnimatorControllerLayer[] layers, AnimatorControllerLayer layer)
        {
            if (layer.syncedLayerIndex < 0 || layer.syncedLayerIndex >= layers.Length)
                yield break;
            foreach (var st in AnimatorControllerWalker.EnumerateStates(layers[layer.syncedLayerIndex].stateMachine))
                yield return (st, layer.GetOverrideMotion(st));
        }

        private static bool BtEditor_IsReferencedByController(AnimatorController ctrl, BlendTree target)
        {
            if (ctrl == null || target == null)
                return false;
            var layers = ctrl.layers;
            return layers.Any(layer =>
                AnimatorControllerWalker.EnumerateStates(layer.stateMachine).Any(st => BtEditor_IsMotionReferencing(st.motion, target)) ||
                BtEditor_EnumerateSyncedOverrideMotions(layers, layer).Any(x => BtEditor_IsMotionReferencing(x.motion, target)));
        }

        // ---- 参照の差し替え ----

        private static void BtEditor_ReplaceRefsInController(AnimatorController ctrl, BlendTree old, BlendTree newBt)
        {
            var layers = ctrl.layers;
            var layersChanged = false;
            foreach (var layer in layers)
            {
                foreach (var st in AnimatorControllerWalker.EnumerateStates(layer.stateMachine))
                {
                    if (ReferenceEquals(st.motion, old))
                    {
                        Undo.RecordObject(st, "Replace BlendTree Reference");
                        st.motion = newBt;
                        EditorUtility.SetDirty(st);
                    }
                    else if (st.motion is BlendTree parentBt)
                    {
                        BtEditor_ReplaceRefsInBT(parentBt, old, newBt);
                    }
                }

                foreach (var (st, overrideMotion) in BtEditor_EnumerateSyncedOverrideMotions(layers, layer))
                {
                    if (ReferenceEquals(overrideMotion, old))
                    {
                        layer.SetOverrideMotion(st, newBt);
                        layersChanged = true;
                    }
                    else if (overrideMotion is BlendTree overrideBt)
                    {
                        BtEditor_ReplaceRefsInBT(overrideBt, old, newBt);
                    }
                }
            }

            if (layersChanged)
            {
                // layers はコピーで返るため、書き戻さないと同期レイヤーの Override Motion が反映されない
                Undo.RecordObject(ctrl, "Replace BlendTree Reference");
                ctrl.layers = layers;
                EditorUtility.SetDirty(ctrl);
            }
        }

        private static void BtEditor_ReplaceRefsInBT(BlendTree bt, BlendTree old, BlendTree newBt)
        {
            if (bt == null) return;
            var children = bt.children;
            var changed = false;
            for (var i = 0; i < children.Length; i++)
            {
                if (ReferenceEquals(children[i].motion, old))
                {
                    children[i].motion = newBt;
                    changed = true;
                }
                else if (children[i].motion is BlendTree sub)
                {
                    BtEditor_ReplaceRefsInBT(sub, old, newBt);
                }
            }
            if (changed)
            {
                Undo.RecordObject(bt, "Replace BlendTree Reference");
                bt.children = children;
                EditorUtility.SetDirty(bt);
            }
        }

        // ---- 内包 → 外部アセット ----

        private static string BtEditor_PromptSaveAssetPath(BlendTree bt, string nearAssetPath) =>
            EditorUtility.SaveFilePanelInProject(
                "BlendTree をアセットとして保存",
                bt.name + ".asset", "asset",
                "保存先を選択してください", Path.GetDirectoryName(nearAssetPath));

        /// <summary><paramref name="src"/> を <paramref name="savePath"/> の新規アセットへ複製する（同じアセットに内包されたサブツリーも複製）。</summary>
        private static BlendTree BtEditor_CreateAssetCopy(BlendTree src, string savePath, string srcOwnerPath)
        {
            var newBt = new BlendTree();
            AssetDatabase.CreateAsset(newBt, savePath);
            BtEditor_CopyFields(src, newBt);
            BtEditor_CloneChildrenIntoAsset(src, newBt, AssetDatabase.LoadMainAssetAtPath(savePath), srcOwnerPath);
            return newBt;
        }

        /// <summary>アセット操作後に保存・リフレッシュし、結果を選択する。<paramref name="reselectAfterReload"/> はリロード後に選択が外れる操作向け。</summary>
        private static void BtEditor_FinishAssetOperation(Object select, bool reselectAfterReload, params Object[] save)
        {
            SaveOwningAssets(save);
            AssetDatabase.Refresh();
            SelectForInspector(select);
            if (reselectAfterReload)
            {
                EditorApplication.delayCall += () =>
                {
                    if (select != null)
                        SelectForInspector(select);
                };
            }
            InternalEditorUtility.RepaintAllViews();
        }

        private static void BtEditor_ExtractEmbeddedToExternalAsset(BlendTree bt, BlendTree parentAssetBlendTree)
        {
            if (bt == null || parentAssetBlendTree == null) return;
            var savePath = BtEditor_PromptSaveAssetPath(bt, AssetDatabase.GetAssetPath(parentAssetBlendTree));
            if (string.IsNullOrEmpty(savePath)) return;

            var ownerPath = AssetDatabase.GetAssetPath(bt);
            var newBt = BtEditor_CreateAssetCopy(bt, savePath, ownerPath);

            Undo.RegisterCompleteObjectUndo(parentAssetBlendTree, "Extract BlendTree to Asset");
            BtEditor_ReplaceRefsInBT(parentAssetBlendTree, bt, newBt);
            BtEditor_DestroyEmbeddedSubtrees(bt, ownerPath);
            Undo.DestroyObjectImmediate(bt);

            BtEditor_FinishAssetOperation(newBt, false, parentAssetBlendTree, newBt);
        }

        private static void BtEditor_ExtractToAsset(BlendTree bt, AnimatorController controller)
        {
            if (!EditorUtility.DisplayDialog(
                    "BlendTree をアセットに抽出",
                    "コントローラ側の変更は Undo で戻せますが、作成したアセットファイルは削除されません。続行しますか？",
                    "抽出する", "キャンセル"))
                return;

            var ctrlPath = AssetDatabase.GetAssetPath(controller);
            var savePath = BtEditor_PromptSaveAssetPath(bt, ctrlPath);
            if (string.IsNullOrEmpty(savePath)) return;

            var newBt = BtEditor_CreateAssetCopy(bt, savePath, ctrlPath);

            Undo.RegisterCompleteObjectUndo(controller, "Extract BlendTree to Asset");
            BtEditor_ReplaceRefsInController(controller, bt, newBt);
            BtEditor_DestroyEmbeddedSubtrees(bt, ctrlPath);
            Undo.DestroyObjectImmediate(bt);

            BtEditor_FinishAssetOperation(newBt, true, controller, newBt);
        }

        private static void BtEditor_CopyFields(BlendTree src, BlendTree dst)
        {
            dst.name = src.name;
            dst.blendType = src.blendType;
            dst.blendParameter = src.blendParameter;
            dst.blendParameterY = src.blendParameterY;
            dst.minThreshold = src.minThreshold;
            dst.maxThreshold = src.maxThreshold;
            dst.useAutomaticThresholds = src.useAutomaticThresholds;
            if (BtEditor_TryGetNormalizedBlendValues(src, out var norm))
                BtEditor_SetNormalizedBlendValues(dst, norm);
        }

        private static void BtEditor_CloneChildrenIntoAsset(BlendTree src, BlendTree dst, Object targetAsset, string srcOwnerPath)
        {
            var srcChildren = src.children;
            var dstChildren = (ChildMotion[])srcChildren.Clone();

            for (var i = 0; i < srcChildren.Length; i++)
            {
                if (srcChildren[i].motion is BlendTree subSrc && AssetDatabase.GetAssetPath(subSrc) == srcOwnerPath)
                {
                    var subDst = BtEditor_AddEmbeddedBlendTree(new BlendTree(), targetAsset, null);
                    BtEditor_CopyFields(subSrc, subDst);
                    BtEditor_CloneChildrenIntoAsset(subSrc, subDst, targetAsset, srcOwnerPath);
                    dstChildren[i].motion = subDst;
                }
            }
            dst.children = dstChildren;
        }

        // ---- 外部アセット → 内包 ----

        private static void BtEditor_EmbedIntoParentBlendTreeAsset(BlendTree bt)
        {
            if (bt == null) return;
            if (!BtEditor_TryFindAnyAssetParentBlendTree(bt, out var parent))
            {
                EditorUtility.DisplayDialog(
                    "AnimatorStateController",
                    "このBlendTreeを参照している親BlendTree（アセット型）が見つかりません。",
                    "OK");
                return;
            }

            Undo.RegisterCompleteObjectUndo(parent, "Embed BlendTree into Parent BlendTree");
            var embedded = BtEditor_DeepCloneIntoAsset(bt, parent);
            BtEditor_ReplaceRefsInBT(parent, bt, embedded);
            BtEditor_FinishAssetOperation(embedded, false, parent);
        }

        private static void BtEditor_EmbedIntoController(BlendTree bt)
        {
            var ctrl = AnimatorGraphAccess.EditingController;
            if (ctrl == null)
                ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(AssetDatabase.GetAssetPath(bt));

            if (ctrl == null)
            {
                EditorUtility.DisplayDialog(
                    "AnimatorStateController",
                    "Animatorウィンドウで編集中のAnimatorControllerが見つかりません。",
                    "OK");
                return;
            }

            if (!BtEditor_IsReferencedByController(ctrl, bt))
            {
                EditorUtility.DisplayDialog(
                    "AnimatorStateController",
                    "編集中のAnimatorController内で、このBlendTreeを参照していません。",
                    "OK");
                return;
            }

            Undo.RegisterCompleteObjectUndo(ctrl, "Embed BlendTree into Controller");
            var embedded = BtEditor_DeepCloneIntoAsset(bt, ctrl);
            BtEditor_ReplaceRefsInController(ctrl, bt, embedded);
            BtEditor_FinishAssetOperation(embedded, true, ctrl);
        }

        private static BlendTree BtEditor_DeepCloneIntoAsset(BlendTree src, Object targetAsset)
        {
            var dst = BtEditor_AddEmbeddedBlendTree(new BlendTree(), targetAsset, "Embed BlendTree");
            BtEditor_CopyFields(src, dst);

            var srcChildren = src.children;
            var dstChildren = (ChildMotion[])srcChildren.Clone();
            for (var i = 0; i < srcChildren.Length; i++)
            {
                if (srcChildren[i].motion is BlendTree subBt)
                    dstChildren[i].motion = BtEditor_DeepCloneIntoAsset(subBt, targetAsset);
            }
            dst.children = dstChildren;
            return dst;
        }

        /// <summary>
        /// <paramref name="bt"/> を <paramref name="targetAsset"/> のサブアセットとして追加し、内包用の HideFlags と既定値を設定する。
        /// <paramref name="undoName"/> が null のときは作成を Undo に登録しない。
        /// </summary>
        private static BlendTree BtEditor_AddEmbeddedBlendTree(BlendTree bt, Object targetAsset, string undoName)
        {
            AssetDatabase.AddObjectToAsset(bt, targetAsset);
            if (undoName != null)
                Undo.RegisterCreatedObjectUndo(bt, undoName);
            bt.hideFlags = HideFlags.HideInHierarchy | HideFlags.HideInInspector;
            Samirin33.AvatarEditor.Animation.Editor.AnimatorDefaultSetting.ApplyDefaultsToBlendTreeFromScript(bt);
            EditorUtility.SetDirty(bt);
            return bt;
        }
    }
}
