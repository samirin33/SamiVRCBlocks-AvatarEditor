using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    /// <summary>
    /// AnimationClip のバインドパス検出・置換・削除の共通処理。
    /// ヒエラルキー監視は AnimationClipBindingPathUtility.HierarchyWatcher.cs。
    /// </summary>
    public static partial class AnimationClipBindingPathUtility
    {
        public static IReadOnlyList<string> GetMissingBindingPaths(Transform root, AnimationClip clip)
        {
            if (root == null || clip == null)
                return new List<string>();

            return AllBindings(clip)
                .Select(b => b.path)
                .Where(path => !string.IsNullOrEmpty(path) && root.Find(path) == null)
                .Distinct()
                .OrderBy(p => p)
                .ToList();
        }

        public static int GetMissingBindingPathCount(Transform root, AnimationClip clip)
        {
            return GetMissingBindingPaths(root, clip).Count;
        }

        public static bool ClipHasBindingAtPath(AnimationClip clip, string path)
        {
            return clip != null && path != null && AllBindings(clip).Any(b => b.path == path);
        }

        public static List<AnimationClip> GetClipsWithMissingPath(Transform root, IEnumerable<AnimationClip> scopeClips, string path)
        {
            var result = new List<AnimationClip>();
            if (root == null || string.IsNullOrEmpty(path) || scopeClips == null)
                return result;

            if (root.Find(path) != null)
                return result;

            foreach (var clip in scopeClips)
            {
                if (clip == null || result.Contains(clip))
                    continue;
                if (ClipHasBindingAtPath(clip, path))
                    result.Add(clip);
            }

            return result;
        }

        public static int RemoveBindingsAtPathFromClips(IEnumerable<AnimationClip> clips, string path)
        {
            if (string.IsNullOrEmpty(path))
                return 0;

            var clipArray = NonNullClips(clips, true);
            if (clipArray.Length == 0)
                return 0;

            Undo.RegisterCompleteObjectUndo(clipArray, "Remove Binding Path");
            var removed = ApplyToClips(clipArray, clip => RemoveBindingsAtPathWithoutUndo(clip, path));
            if (removed > 0)
                SaveClipsIfDirty(clipArray);

            return removed;
        }

        public static int RemoveMissingBindingsFromClips(Transform root, IEnumerable<AnimationClip> clips, IEnumerable<string> paths = null)
        {
            if (root == null || clips == null)
                return 0;

            var clipArray = NonNullClips(clips, true);
            if (clipArray.Length == 0)
                return 0;

            int removed;
            if (paths != null)
            {
                var pathList = paths.ToList();
                Undo.RegisterCompleteObjectUndo(clipArray, "Remove Missing Bindings");
                removed = ApplyToClips(clipArray, clip => pathList.Sum(path => RemoveBindingsAtPathWithoutUndo(clip, path)));
            }
            else
            {
                removed = clipArray.Sum(clip => RemoveMissingBindings(root, clip));
            }

            if (removed > 0)
                SaveClipsIfDirty(clipArray);

            return removed;
        }

        public static int RemoveBindingsAtPath(AnimationClip clip, string path)
        {
            if (clip == null || path == null)
                return 0;

            Undo.RecordObject(clip, "Remove Binding Path");
            return ApplyToClips(new[] { clip }, c => RemoveBindingsAtPathWithoutUndo(c, path));
        }

        public static int RemoveMissingBindings(Transform root, AnimationClip clip, IEnumerable<string> paths = null)
        {
            if (clip == null || root == null)
                return 0;

            var targetPaths = paths?.ToList() ?? GetMissingBindingPaths(root, clip).ToList();
            if (targetPaths.Count == 0)
                return 0;

            Undo.RecordObject(clip, "Remove Missing Bindings");
            return ApplyToClips(new[] { clip }, c => targetPaths.Sum(path => RemoveBindingsAtPathWithoutUndo(c, path)));
        }

        public static int ReplacePathInClips(IEnumerable<AnimationClip> clips, string from, string to)
        {
            if (string.IsNullOrEmpty(from))
                return 0;

            // 重複を除くと同じ Clip への 2 回目の置換（to が from の子孫パスの場合に効く）が変わるため Distinct しない
            var clipArray = NonNullClips(clips, false);
            if (clipArray.Length == 0)
                return 0;

            Undo.RegisterCompleteObjectUndo(clipArray, "Animation Clip Binding Path Replace");
            var replacedCount = ApplyToClips(clipArray, clip => MoveBindingPathsWithoutUndo(clip, path => ApplyRule(path, from, to ?? "")));
            if (replacedCount > 0)
                SaveClipsIfDirty(clipArray);

            return replacedCount;
        }

        /// <summary>
        /// バインドパスを完全一致で置換する。ヒエラルキー変更の自動解決用。Undo と保存は呼び出し側が行う。
        /// </summary>
        public static int ReplaceExactPathsInClips(IEnumerable<AnimationClip> clips, IReadOnlyDictionary<string, string> exactPaths)
        {
            if (exactPaths == null || exactPaths.Count == 0)
                return 0;

            return ApplyToClips(NonNullClips(clips, true), clip => MoveBindingPathsWithoutUndo(clip, path =>
                !string.IsNullOrEmpty(path) && exactPaths.TryGetValue(path, out var newPath) ? newPath ?? "" : path));
        }

        public static string GetPathFromAnimatorRoot(Transform transform)
        {
            if (transform == null)
                return null;

            var animator = transform.GetComponentInParent<Animator>(true);
            return animator != null ? GetTransformPath(transform, animator.transform) : null;
        }

        public static Transform TryResolveTransformFromPath(string path, Transform preferredRoot = null)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            if (preferredRoot != null)
            {
                var fromPreferred = FindChildByPath(preferredRoot, path);
                if (fromPreferred != null)
                    return fromPreferred;
            }

            foreach (var animator in Resources.FindObjectsOfTypeAll<Animator>())
            {
                if (animator == null)
                    continue;

                var found = FindChildByPath(animator.transform, path);
                if (found != null)
                    return found;
            }

            return null;
        }

        internal static string GetGlobalObjectIdString(Object obj)
        {
            try
            {
                return GlobalObjectId.GetGlobalObjectIdSlow(obj).ToString();
            }
            catch
            {
                return "";
            }
        }

        internal static Object LoadFromGlobalObjectIdString(string globalObjectIdString)
        {
            if (string.IsNullOrEmpty(globalObjectIdString) || !GlobalObjectId.TryParse(globalObjectIdString, out var globalObjectId))
                return null;
            return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(globalObjectId);
        }

        private static AnimationClip[] NonNullClips(IEnumerable<AnimationClip> clips, bool distinct)
        {
            if (clips == null)
                return Array.Empty<AnimationClip>();
            var nonNull = clips.Where(c => c != null);
            return (distinct ? nonNull.Distinct() : nonNull).ToArray();
        }

        /// <summary>各 Clip に operation を適用し、変更があった Clip を Dirty にして合計件数を返す。</summary>
        private static int ApplyToClips(IEnumerable<AnimationClip> clips, Func<AnimationClip, int> operation)
        {
            var total = 0;
            foreach (var clip in clips)
            {
                var count = operation(clip);
                if (count > 0)
                    EditorUtility.SetDirty(clip);
                total += count;
            }
            return total;
        }

        private static void SaveClipsIfDirty(IEnumerable<AnimationClip> clips)
        {
            foreach (var clip in clips)
            {
                if (clip != null && EditorUtility.IsPersistent(clip))
                    AssetDatabase.SaveAssetIfDirty(clip);
            }
        }

        private static IEnumerable<EditorCurveBinding> AllBindings(AnimationClip clip)
        {
            return AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip));
        }

        private static int RemoveBindingsAtPathWithoutUndo(AnimationClip clip, string path)
        {
            var removed = 0;

            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                if (binding.path != path)
                    continue;
                AnimationUtility.SetEditorCurve(clip, binding, null);
                removed++;
            }

            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
            {
                if (binding.path != path)
                    continue;
                AnimationUtility.SetObjectReferenceCurve(clip, binding, null);
                removed++;
            }

            return removed;
        }

        private struct BindingMove
        {
            public EditorCurveBinding From;
            public EditorCurveBinding To;
            public bool IsObjectReference;
        }

        /// <summary>
        /// mapPath でパスが変わるバインディングを付け替える。
        /// 付け替え先に同じプロパティのカーブが残る場合は上書きせずスキップして警告する（入れ替えのような同時移動は許可）。
        /// </summary>
        private static int MoveBindingPathsWithoutUndo(AnimationClip clip, Func<string, string> mapPath)
        {
            var curveBindings = AnimationUtility.GetCurveBindings(clip);
            var objectBindings = AnimationUtility.GetObjectReferenceCurveBindings(clip);

            var moves = new List<BindingMove>();
            AddMoves(curveBindings, false, mapPath, moves);
            AddMoves(objectBindings, true, mapPath, moves);
            if (moves.Count == 0)
                return 0;

            var movingKeys = new HashSet<string>(moves.Select(m => BindingKey(m.From)));
            var staticKeys = new HashSet<string>(curveBindings.Concat(objectBindings).Select(BindingKey).Where(key => !movingKeys.Contains(key)));

            // スキップした移動元はその場に残るため、次の周回ではそこも埋まっている扱いにする
            var skipped = new bool[moves.Count];
            bool changed;
            do
            {
                changed = false;
                var occupied = new HashSet<string>(staticKeys);
                for (int i = 0; i < moves.Count; i++)
                {
                    if (skipped[i])
                        occupied.Add(BindingKey(moves[i].From));
                }

                for (int i = 0; i < moves.Count; i++)
                {
                    if (skipped[i])
                        continue;
                    if (!occupied.Add(BindingKey(moves[i].To)))
                    {
                        skipped[i] = true;
                        changed = true;
                    }
                }
            } while (changed);

            var accepted = moves.Where((_, i) => !skipped[i]).ToList();
            var skippedMoves = moves.Where((_, i) => skipped[i]).ToList();

            if (skippedMoves.Count > 0)
                LogSkippedMoves(clip, skippedMoves);
            if (accepted.Count == 0)
                return 0;

            // 入れ替え（A→B, B→A）で読み出し前に上書きしないよう、読み出し・削除・書き込みを分ける
            var curves = new AnimationCurve[accepted.Count];
            var keyframes = new ObjectReferenceKeyframe[accepted.Count][];
            for (int i = 0; i < accepted.Count; i++)
            {
                if (accepted[i].IsObjectReference)
                    keyframes[i] = AnimationUtility.GetObjectReferenceCurve(clip, accepted[i].From);
                else
                    curves[i] = AnimationUtility.GetEditorCurve(clip, accepted[i].From);
            }

            for (int i = 0; i < accepted.Count; i++)
            {
                if (accepted[i].IsObjectReference)
                    AnimationUtility.SetObjectReferenceCurve(clip, accepted[i].From, null);
                else
                    AnimationUtility.SetEditorCurve(clip, accepted[i].From, null);
            }

            for (int i = 0; i < accepted.Count; i++)
            {
                if (accepted[i].IsObjectReference)
                    AnimationUtility.SetObjectReferenceCurve(clip, accepted[i].To, keyframes[i]);
                else
                    AnimationUtility.SetEditorCurve(clip, accepted[i].To, curves[i]);
            }

            return accepted.Count;
        }

        private static void AddMoves(EditorCurveBinding[] bindings, bool isObjectReference, Func<string, string> mapPath, List<BindingMove> moves)
        {
            foreach (var binding in bindings)
            {
                var newPath = mapPath(binding.path);
                if (newPath == null || newPath == binding.path)
                    continue;

                var newBinding = binding;
                newBinding.path = newPath;
                moves.Add(new BindingMove { From = binding, To = newBinding, IsObjectReference = isObjectReference });
            }
        }

        private static string BindingKey(EditorCurveBinding binding)
        {
            return binding.path + "\u001f" + (binding.type != null ? binding.type.FullName : "") + "\u001f" + binding.propertyName;
        }

        private static void LogSkippedMoves(AnimationClip clip, List<BindingMove> skippedMoves)
        {
            const int maxLines = 10;
            var lines = skippedMoves
                .Take(maxLines)
                .Select(m => $"  {m.From.path} → {m.To.path} ({(m.To.type != null ? m.To.type.Name : "?")}.{m.To.propertyName})");
            var more = skippedMoves.Count > maxLines ? $"\n  ...ほか {skippedMoves.Count - maxLines} 件" : "";
            Debug.LogWarning(
                $"[AnimationClipBindingPath] 「{clip.name}」: 置換先に同じプロパティのキーが既にあるため、{skippedMoves.Count} 件のバインディングは置換せず残しました。\n" +
                string.Join("\n", lines) + more,
                clip);
        }

        /// <summary>
        /// from と完全一致するパス、または from + "/" で始まる子孫パスだけを置換する。
        /// 部分文字列一致にすると Body → Body_Shadow や Armature/Body2 まで書き換わってしまう。
        /// </summary>
        private static string ApplyRule(string path, string from, string to)
        {
            var result = path ?? "";
            if (result == from)
                return to;
            if (!result.StartsWith(from + "/", StringComparison.Ordinal))
                return result;

            var rest = result.Substring(from.Length + 1);
            return string.IsNullOrEmpty(to) ? rest : to + "/" + rest;
        }

        private static Transform FindChildByPath(Transform root, string path)
        {
            if (root == null)
                return null;

            if (string.IsNullOrEmpty(path))
                return root;

            var current = root;
            foreach (var part in path.Split('/'))
            {
                if (string.IsNullOrEmpty(part))
                    continue;

                Transform child = null;
                for (int i = 0; i < current.childCount; i++)
                {
                    var candidate = current.GetChild(i);
                    if (candidate.name == part)
                    {
                        child = candidate;
                        break;
                    }
                }

                if (child == null)
                    return null;

                current = child;
            }

            return current;
        }

        /// <summary>pathRoot 基準の相対パス。pathRoot の子孫でなければ null、pathRoot が null ならシーンルートからのパス。</summary>
        internal static string GetTransformPath(Transform transform, Transform pathRoot = null)
        {
            if (transform == null)
                return null;

            var parts = new List<string>();
            var t = transform;
            while (t != null && t != pathRoot)
            {
                parts.Add(t.name);
                t = t.parent;
            }

            if (pathRoot != null && t != pathRoot)
                return null;

            parts.Reverse();
            return string.Join("/", parts);
        }
    }
}
