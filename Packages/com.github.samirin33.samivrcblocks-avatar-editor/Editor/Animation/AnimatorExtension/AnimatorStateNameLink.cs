using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Samirin33.AvatarEditor.Patching.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// ステート名と Motion 名のリンク、および同一レイヤー内でのステート名の重複回避。
    /// リンク状態は個人設定に保存し、未設定のステートは「Motion があり、名前が Motion 名と一致する」ときだけリンク扱いにする
    /// （Empty として作ったステートは Motion を後から入れてもリンクしない）。
    /// </summary>
    [InitializeOnLoad]
    internal static class AnimatorStateNameLink
    {
        static AnimatorStateNameLink()
        {
            SamiVRCBlocksHarmony.Register(Apply);
            ObjectChangeEvents.changesPublished += OnChangesPublished;
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                var addState = AccessTools.Method(typeof(AnimatorStateMachine), nameof(AnimatorStateMachine.AddState), new[] { typeof(string), typeof(Vector3) });
                if (addState != null)
                    harmony.Patch(addState, postfix: new HarmonyMethod(AccessTools.Method(typeof(AnimatorStateNameLink), nameof(AddStatePostfix))));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] AnimatorExtension: AddState patch に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        /// <summary>AddState で作られたステートの InstanceID。複製・ペースト由来のステートと区別するために覚えておく。</summary>
        private static readonly HashSet<int> CreatedByApi = new HashSet<int>();

        private static void AddStatePostfix(AnimatorState __result)
        {
            if (__result != null)
                CreatedByApi.Add(__result.GetInstanceID());
            QueueEnsureUnique(__result);
        }

        // ---- リンク ----

        public static bool IsLinked(AnimatorState state)
        {
            if (state == null)
                return false;
            var explicitValue = AnimatorPersonalSettings.GetStateLinkOverride(state);
            if (explicitValue.HasValue)
                return explicitValue.Value;
            return state.motion != null && NameMatches(state, state.motion.name);
        }

        public static void SetLinked(AnimatorState state, bool linked)
        {
            if (state == null)
                return;
            AnimatorPersonalSettings.SetStateLinked(state, linked);
            if (linked && state.motion != null)
                RenameUnique(state, state.motion.name, "Link State Name");
        }

        /// <summary>Motion を差し替える。リンク中なら名前も新しい Motion 名に合わせる。</summary>
        public static void AssignMotion(AnimatorState state, Motion motion)
        {
            if (state == null || state.motion == motion)
                return;
            var linked = IsLinked(state);
            Undo.RecordObject(state, "Set Motion");
            state.motion = motion;
            if (linked)
            {
                // 既定（未設定）のリンクは名前の一致で判定しているため、差し替え後もリンクを保つよう明示する
                AnimatorPersonalSettings.SetStateLinked(state, true);
                if (motion != null)
                    state.name = MakeUniqueInLayer(state, motion.name);
            }

            EditorUtility.SetDirty(state);
        }

        private static bool NameMatches(AnimatorState state, string motionName)
        {
            var name = state.name;
            if (name == motionName)
                return true;
            // 重複回避で付けた連番（"Name 1" など）は一致とみなす
            if (!name.StartsWith(motionName + " ", StringComparison.Ordinal))
                return false;
            return int.TryParse(name.Substring(motionName.Length + 1), out _);
        }

        // ---- 重複回避 ----

        public static void RenameUnique(AnimatorState state, string desired, string undoName)
        {
            if (state == null || string.IsNullOrEmpty(desired))
                return;
            var unique = MakeUniqueInLayer(state, desired);
            if (unique == state.name)
                return;
            Undo.RecordObject(state, undoName);
            state.name = unique;
            EditorUtility.SetDirty(state);
        }

        /// <summary>同じレイヤーの他のステートと重ならない名前（重なる場合は " 1", " 2" … を付ける）。</summary>
        public static string MakeUniqueInLayer(AnimatorState state, string desired)
        {
            var names = CollectOtherStateNamesInLayer(state);
            if (names == null || !names.Contains(desired))
                return desired;
            for (var i = 1; ; i++)
            {
                var candidate = desired + " " + i;
                if (!names.Contains(candidate))
                    return candidate;
            }
        }

        /// <summary>
        /// グラフ上でステート名を手入力で変える。リンク中に Motion 名と違う名前へ変えたらリンクを外し、
        /// 同じレイヤーの他のステートと重なる場合は連番を付ける（Inspector のステート名欄と同じ扱い）。
        /// </summary>
        public static void RenameManually(AnimatorState state, string newName)
        {
            if (state == null || string.IsNullOrWhiteSpace(newName) || newName == state.name)
                return;
            var wasLinked = IsLinked(state);
            Undo.RecordObject(state, "Rename State");
            if (wasLinked && state.motion != null && newName != state.motion.name)
                AnimatorPersonalSettings.SetStateLinked(state, false);
            state.name = MakeUniqueInLayer(state, newName);
            EditorUtility.SetDirty(state);
            AnimatorGraphAccess.RebuildGraph();
        }

        /// <summary>
        /// 複製・ペーストで Unity が付けた名前（元の名前 + " 数字"）から元のステート名を逆算し、番号の振り直しと L→R の反転を行う。
        /// 元の名前が同じレイヤーに見つからないとき（複製ではない作成）は何もしない。
        /// </summary>
        /// <remarks>
        /// Unity は "Hoge 0" の複製を "Hoge 0 0"、"Foo_L" の複製を "Foo_L 0" にする。
        /// 番号付きなら "Hoge 1" のように番号を進め、末尾が L / R なら "Foo_R" / "Foo_L" のように反転する。
        /// </remarks>
        private static bool TryMakeCopyName(AnimatorState state, out string copyName)
        {
            copyName = null;
            var names = CollectOtherStateNamesInLayer(state);
            if (names == null || !TrySplitTrailingNumber(state.name, out var source, out _) || !names.Contains(source))
                return false;

            if (!TrySplitTrailingNumber(source, out var baseName, out var number))
            {
                baseName = source;
                number = -1;
            }

            var mirrored = TryMirrorSide(baseName, out var oppositeName);
            // 番号も L/R も無い元（"Hoge" → "Hoge 1" など）は Unity の命名のままでよい
            if (!mirrored && number < 0)
                return false;

            var target = mirrored ? oppositeName : baseName;
            if (mirrored)
            {
                var sameNumber = number >= 0 ? target + " " + number : target;
                if (!names.Contains(sameNumber))
                {
                    copyName = sameNumber;
                    return true;
                }
            }

            for (var i = Math.Max(1, number + 1); ; i++)
            {
                var candidate = target + " " + i;
                if (names.Contains(candidate))
                    continue;
                copyName = candidate;
                return true;
            }
        }

        /// <summary>"Name 12" を ("Name", 12) に分ける。末尾が " 数字" でなければ false。</summary>
        private static bool TrySplitTrailingNumber(string name, out string head, out int number)
        {
            head = name;
            number = -1;
            var cut = name.LastIndexOf(' ');
            if (cut <= 0 || cut == name.Length - 1)
                return false;
            for (var i = cut + 1; i < name.Length; i++)
            {
                if (name[i] < '0' || name[i] > '9')
                    return false;
            }

            if (!int.TryParse(name.Substring(cut + 1), out number))
                return false;
            head = name.Substring(0, cut);
            return true;
        }

        /// <summary>
        /// 末尾が "L" なら "R"、"R" なら "L" に置き換える。"FULL" や "BAR" のように大文字に続く L / R は単語の一部とみなして対象外。
        /// </summary>
        private static bool TryMirrorSide(string name, out string mirrored)
        {
            mirrored = name;
            var last = name.Length - 1;
            if (last < 0 || name[last] != 'L' && name[last] != 'R')
                return false;
            if (last > 0 && char.IsUpper(name[last - 1]))
                return false;
            mirrored = name.Substring(0, last) + (name[last] == 'L' ? "R" : "L");
            return true;
        }

        /// <summary>同じレイヤーにある <paramref name="state"/> 以外のステート名（レイヤーが見つからなければ null）。</summary>
        private static HashSet<string> CollectOtherStateNamesInLayer(AnimatorState state)
        {
            var root = FindLayerRoot(state);
            if (root == null)
                return null;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var other in AnimatorControllerWalker.EnumerateStates(root))
            {
                if (other != state)
                    names.Add(other.name);
            }

            return names;
        }

        private static AnimatorStateMachine FindLayerRoot(AnimatorState state)
        {
            var path = AssetDatabase.GetAssetPath(state);
            if (string.IsNullOrEmpty(path))
                return null;
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if (controller == null)
                return null;
            foreach (var layer in controller.layers)
            {
                if (layer.stateMachine != null && AnimatorControllerWalker.EnumerateStates(layer.stateMachine).Any(s => s == state))
                    return layer.stateMachine;
            }

            return null;
        }

        // ---- 作成・複製の検出 ----

        private static readonly HashSet<AnimatorState> PendingUnique = new HashSet<AnimatorState>();

        private static void QueueEnsureUnique(AnimatorState state)
        {
            if (state == null || !PendingUnique.Add(state))
                return;
            if (PendingUnique.Count == 1)
                EditorApplication.delayCall += FlushPendingUnique;
        }

        private static void FlushPendingUnique()
        {
            var states = new List<AnimatorState>(PendingUnique);
            PendingUnique.Clear();
            // ビルド時に生成されるコントローラー等を書き換えないよう、Animator ウィンドウで開いているものに限る
            var active = AnimatorGraphAccess.ActiveController;
            if (active == null || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            var activePath = AssetDatabase.GetAssetPath(active);
            var renamed = false;
            foreach (var state in states)
            {
                if (state == null || AssetDatabase.GetAssetPath(state) != activePath)
                    continue;
                var before = state.name;
                var desired = !CreatedByApi.Contains(state.GetInstanceID()) && TryMakeCopyName(state, out var copyName)
                    ? copyName
                    : before;
                RenameUnique(state, desired, "Rename State");
                renamed |= state.name != before;
            }

            if (renamed)
                AnimatorGraphAccess.RebuildGraph();
        }

        /// <summary>複製・ペーストなど AddState を通らない作成も拾う。</summary>
        private static void OnChangesPublished(ref ObjectChangeEventStream stream)
        {
            for (var i = 0; i < stream.length; i++)
            {
                if (stream.GetEventType(i) != ObjectChangeKind.CreateAssetObject)
                    continue;
                stream.GetCreateAssetObjectEvent(i, out var data);
                if (EditorUtility.InstanceIDToObject(data.instanceId) is AnimatorState state)
                    QueueEnsureUnique(state);
            }
        }

        // ---- Clip の名前変更 ----

        private sealed class ClipRenamePostprocessor : AssetPostprocessor
        {
            private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                for (var i = 0; i < moved.Length; i++)
                {
                    var oldName = Path.GetFileNameWithoutExtension(movedFrom[i]);
                    var newName = Path.GetFileNameWithoutExtension(moved[i]);
                    if (oldName == newName)
                        continue;
                    if (AssetDatabase.GetMainAssetTypeAtPath(moved[i]) != typeof(AnimationClip))
                        continue;
                    var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(moved[i]);
                    if (clip != null)
                        OnClipRenamed(clip, oldName);
                }
            }
        }

        /// <summary>
        /// 開いているコントローラーで、名前を変えた Clip を使うリンク中のステートを新しい名前へ合わせる。
        /// 名前変更の時点では Clip 名がすでに新しいため、既定のリンク判定は旧名で行う。
        /// </summary>
        private static void OnClipRenamed(AnimationClip clip, string oldName)
        {
            var controller = AnimatorGraphAccess.ActiveController;
            if (controller == null)
                return;
            var renamed = false;
            foreach (var (state, _) in AnimatorControllerWalker.EnumerateStates(controller))
            {
                if (state.motion != clip)
                    continue;
                var linked = AnimatorPersonalSettings.GetStateLinkOverride(state) ?? NameMatches(state, oldName);
                if (!linked)
                    continue;
                RenameUnique(state, clip.name, "Rename Linked State");
                renamed = true;
            }

            if (renamed)
                AnimatorGraphAccess.RebuildGraph();
        }
    }
}
