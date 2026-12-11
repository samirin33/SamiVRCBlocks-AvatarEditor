using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Usage = Samirin33.AvatarEditor.Tools.Editor.AnimatorParameterUsageFinder.Usage;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>Project ウィンドウで選んだ AnimationClip が、Animator ウィンドウで開いているコントローラーのどこで使われているかを一覧する。</summary>
    internal sealed class AnimatorClipUsageWindow : EditorWindow
    {
        private const string MenuPath = "Assets/現在のAnimator内での使用箇所を検索";

        private AnimatorController _controller;
        private List<AnimationClip> _clips = new List<AnimationClip>();
        private readonly List<Usage> _usages = new List<Usage>();
        private Vector2 _scroll;

        [MenuItem(MenuPath, true)]
        private static bool Validate() =>
            AnimatorGraphAccess.ActiveController != null && Selection.objects.OfType<AnimationClip>().Any();

        [MenuItem(MenuPath, false, 2000)]
        private static void Open()
        {
            var window = GetWindow<AnimatorClipUsageWindow>(true, "Clip の使用箇所");
            window.minSize = new Vector2(360f, 160f);
            window.wantsMouseMove = true;
            window.Search(AnimatorGraphAccess.ActiveController, Selection.objects.OfType<AnimationClip>().ToList());
        }

        private void Search(AnimatorController controller, List<AnimationClip> clips)
        {
            _controller = controller;
            _clips = clips;
            _usages.Clear();
            if (controller == null)
                return;
            var set = new HashSet<AnimationClip>(clips);
            AnimatorParameterUsageFinder.WalkLayers(controller, _usages, (collector, sm) =>
            {
                foreach (var cs in sm.states)
                {
                    var state = cs.state;
                    if (state == null)
                        continue;
                    var motion = collector.IsSynced ? collector.Layer.GetOverrideMotion(state) : state.motion;
                    foreach (var detail in FindInMotion(motion, set, ""))
                        collector.Add(state, cs.position, state, null, detail);
                }
            });

            Repaint();
        }

        /// <summary>Motion 内で対象 Clip が見つかった位置（BlendTree の子なら「BlendTree名 / 子番号」）。</summary>
        private static IEnumerable<string> FindInMotion(Motion motion, HashSet<AnimationClip> clips, string prefix)
        {
            switch (motion)
            {
                case AnimationClip clip when clips.Contains(clip):
                    yield return prefix + clip.name;
                    break;
                case BlendTree tree:
                {
                    var children = tree.children;
                    for (var i = 0; i < children.Length; i++)
                    {
                        foreach (var hit in FindInMotion(children[i].motion, clips, $"{prefix}{tree.name} [{i}] / "))
                            yield return hit;
                    }

                    break;
                }
            }
        }

        private void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                AnimatorUsageListGUI.ControllerLabel(_controller);
                if (AnimatorUsageListGUI.CountAndRefreshButton(_usages.Count))
                    Search(AnimatorGraphAccess.ActiveController, _clips.Where(c => c != null).ToList());
            }

            if (_usages.Count == 0)
            {
                AnimatorUsageListGUI.EmptyMessage("使用箇所は見つかりませんでした。");
                return;
            }

            AnimatorUsageListGUI.DrawList(this, ref _scroll, _controller, _usages, usage =>
            {
                if (usage.State == null)
                    return null;
                var path = string.Join(" / ", usage.Hierarchy.Skip(1).Select(sm => sm.name).Append(usage.State.name));
                return new GUIContent($"{usage.LayerName}  ›  {path}", AssetPreview.GetMiniTypeThumbnail(typeof(AnimatorState)), usage.Detail);
            });
        }
    }
}
