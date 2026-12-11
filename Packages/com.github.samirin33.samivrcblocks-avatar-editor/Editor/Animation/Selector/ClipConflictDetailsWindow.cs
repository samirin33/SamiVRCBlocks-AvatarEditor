#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Samirin33.Editor;
using Samirin33.AvatarEditor.Animation.Editor;

namespace Samirin33.SamirinVRCUtility.AvatarEditor
{
    /// <summary>競合先のレイヤー＋クリップ一覧</summary>
    public class ConflictTargetInfo
    {
        public string LayerName;
        public List<AnimationClip> Clips = new List<AnimationClip>();
    }

    /// <summary>選択Clip側の競合パス1件（パス＋属性＋競合先リスト）</summary>
    public class ConflictEntry
    {
        public string Path;
        public string LastObjectName;
        public string PropertyName;
        public string TypeName;
        /// <summary>選択 Clip と同じレイヤー上で、このパス＋属性を持つ Clip 一覧</summary>
        public List<ConflictTargetInfo> SelfTargets = new List<ConflictTargetInfo>();
        public List<ConflictTargetInfo> Targets = new List<ConflictTargetInfo>();
    }

    /// <summary>
    /// 多レイヤー競合している Transform パス＋属性の詳細を表示する専用ウィンドウ。
    /// 選択Clipの競合パスごとにセクションで区切り、最後のオブジェクト名・コンフリクト先をクリックで選択可能にする。
    /// </summary>
    internal class ClipConflictDetailsWindow : EditorWindow
    {
        private AnimationClip _clip;
        private List<ConflictEntry> _entries = new List<ConflictEntry>();
        private GameObject _root;
        private Vector2 _scroll;

        private GUIStyle _clickableLabelStyle;

        private GUIStyle ClickableLabelStyle =>
            _clickableLabelStyle ??= new GUIStyle(EditorStyles.label) { richText = true };

        public static void Open(AnimationClip clip, IReadOnlyList<ConflictEntry> entries, GameObject root)
        {
            var window = GetWindow<ClipConflictDetailsWindow>("Clip Conflict Details");
            window._clip = clip;
            window._entries = entries != null ? new List<ConflictEntry>(entries) : new List<ConflictEntry>();
            window._root = root;
            window.minSize = new Vector2(480, 300);
            window.Show();
            window.Focus();
        }

        private void OnEnable()
        {
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            AnimationClipSelectorStateManager.FlushPendingSave();
        }

        private void OnUndoRedo()
        {
            AnimationClipSelectorStateManager.RequestSave();
            RebuildConflictEntries();
            AnimationClipSelector.RefreshOpenMissingBindingWindows();
        }

        /// <summary>現在の Controller・無視設定から一覧を作り直す。Preferences から無視を戻したときなどウィンドウ外からも呼ぶ。</summary>
        internal void RebuildConflictEntries()
        {
            if (_clip == null || _root == null) return;
            var entries = AnimationClipSelector.GetConflictEntriesForClip(_clip, _root);
            _entries = entries != null ? new List<ConflictEntry>(entries) : new List<ConflictEntry>();
            Repaint();
        }

        private void OnGUI()
        {
            SamirinEditorStyleHelper.DrawWithBlueBackground(() =>
            {
                EditorGUILayout.LabelField("多レイヤー競合の詳細", EditorStyles.boldLabel);

                if (_clip != null)
                {
                    var clipStyle = new GUIStyle(EditorStyles.label) { fontStyle = FontStyle.Italic };
                    EditorGUILayout.LabelField("選択 Clip: " + _clip.name, clipStyle);
                }

                EditorGUILayout.Space(4);
                SamirinEditorStyleHelper.DrawHelpBoxWithDefaultFont(
                    "同じ Transform パス＋属性を、異なるレイヤーの Clip が同時に制御しようとしています。\n" +
                    "これが意図的なものでない場合、正しく再生されない可能性があります。",
                MessageType.Info);

                EditorGUILayout.Space();

                if (_entries == null || _entries.Count == 0)
                {
                    SamirinEditorStyleHelper.DrawHelpBoxWithDefaultFont("表示可能な競合情報がありません。", MessageType.Info);
                    return;
                }

                _scroll = EditorGUILayout.BeginScrollView(_scroll);
                var toRemoveEntries = new List<ConflictEntry>();
                var toRemoveClips = new List<(ConflictTargetInfo target, AnimationClip clip)>();
                foreach (var entry in _entries)
                {
                    if (entry == null) continue;
                    DrawConflictEntry(entry, toRemoveEntries, toRemoveClips);
                    EditorGUILayout.Space(6);
                }
                foreach (var e in toRemoveEntries)
                    _entries.Remove(e);
                foreach (var (target, clip) in toRemoveClips)
                    target?.Clips?.Remove(clip);

                var emptyCount = _entries.RemoveAll(entry =>
                    entry?.Targets == null || !entry.Targets.Any(t => t?.Clips != null && t.Clips.Count > 0));

                if (toRemoveEntries.Count > 0 || toRemoveClips.Count > 0 || emptyCount > 0)
                    Repaint();
                EditorGUILayout.EndScrollView();
            }, new Rect(0, 0, position.width, position.height));
        }

        private void DrawConflictEntry(ConflictEntry entry, List<ConflictEntry> toRemoveEntries, List<(ConflictTargetInfo target, AnimationClip clip)> toRemoveClips)
        {
            SamirinUi.BeginSection();

            SamirinEditorStyleHelper.DrawWithDefaultFont(() =>
            {
                var lastName = string.IsNullOrEmpty(entry.LastObjectName) ? entry.Path : entry.LastObjectName;
                var pathLabel = string.IsNullOrEmpty(entry.PropertyName)
                    ? lastName
                    : $"{lastName}.{entry.PropertyName}";
                if (!string.IsNullOrEmpty(entry.TypeName))
                    pathLabel += $" [{entry.TypeName}]";

                var pathRect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
                if (GUI.Button(pathRect, pathLabel, ClickableLabelStyle))
                {
                    SelectTransformAtPath(entry.Path);
                    AnimationWindowHelper.EnsureAnimationWindowOpenAndSetClip(_clip);
                }
                if (pathRect.Contains(Event.current.mousePosition))
                    EditorGUIUtility.AddCursorRect(pathRect, MouseCursor.Link);

                EditorGUILayout.Space(4);

                EditorGUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();
                if (SamirinUi.IconButton(SamirinUi.Icons.Hidden,
                        "このコンフリクトを無視する: この Controller では、このパス＋属性の競合警告を出さないようにします。Preferences の Animation Clip Selector から戻せます。", 28f))
                {
                    if (AnimationClipSelector.IgnoreConflict(_root, entry.Path, entry.PropertyName, entry.TypeName))
                        toRemoveEntries.Add(entry);
                }
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.Space(4);

                var selfTargets = entry.SelfTargets != null && entry.SelfTargets.Count > 0
                    ? entry.SelfTargets
                    : BuildFallbackSelfTargets();

                foreach (var selfTarget in selfTargets)
                {
                    if (selfTarget?.Clips == null || selfTarget.Clips.Count == 0)
                        continue;

                    EditorGUILayout.LabelField($"選択 Clip（{selfTarget.LayerName} レイヤー）", EditorStyles.miniBoldLabel);

                    if (SamirinUi.IconButton(SamirinUi.Icons.Delete, $"{selfTarget.LayerName}レイヤー側からすべて削除", 28f)
                        && RemoveBindingFromClips(selfTarget.Clips, entry.Path, entry.PropertyName, $"{selfTarget.LayerName}レイヤー側から競合プロパティを削除"))
                    {
                        toRemoveEntries.Add(entry);
                        OnBindingRemoved(entry);
                    }

                    SamirinUi.BeginSection();

                    foreach (var clip in selfTarget.Clips)
                    {
                        if (clip == null) continue;
                        EditorGUILayout.BeginHorizontal();
                        DrawClipLink(clip, entry.Path);
                        GUILayout.FlexibleSpace();

                        if (_clip != null && selfTarget.Clips.Contains(_clip)
                            && SamirinUi.IconButton(SamirinUi.Icons.Delete, "選択 Clip から削除", 24f)
                            && RemoveBindingFromClip(_clip, entry.Path, entry.PropertyName, "選択 Clip から競合プロパティを削除"))
                        {
                            toRemoveEntries.Add(entry);
                            OnBindingRemoved(entry);
                        }

                        EditorGUILayout.EndHorizontal();
                    }

                    EditorGUILayout.EndVertical();
                    EditorGUILayout.Space(4);
                }

                var hasOtherLayerClips = entry.Targets != null && entry.Targets.Any(t => t?.Clips != null && t.Clips.Count > 0);
                if (!hasOtherLayerClips)
                {
                    EditorGUILayout.EndVertical();
                    return;
                }

                EditorGUILayout.LabelField("他レイヤーで同じパスを制御している Clip", EditorStyles.miniBoldLabel);

                if (SamirinUi.IconButton(SamirinUi.Icons.Delete, "他レイヤー側からすべて削除", 28f))
                {
                    var anyRemoved = false;
                    foreach (var target in entry.Targets)
                    {
                        if (target?.Clips == null) continue;
                        foreach (var clip in target.Clips)
                        {
                            if (!RemoveBindingFromClip(clip, entry.Path, entry.PropertyName, "他レイヤー側から競合プロパティを削除"))
                                continue;
                            anyRemoved = true;
                            toRemoveClips.Add((target, clip));
                        }
                    }

                    if (anyRemoved)
                    {
                        toRemoveEntries.Add(entry);
                        OnBindingRemoved(entry);
                    }
                }

                foreach (var target in entry.Targets)
                {
                    if (target?.Clips == null || target.Clips.Count == 0) continue;

                    EditorGUILayout.Space(4);
                    SamirinUi.BeginSection();
                    EditorGUILayout.LabelField(target.LayerName, EditorStyles.boldLabel);

                    foreach (var clip in target.Clips)
                    {
                        if (clip == null) continue;
                        EditorGUILayout.BeginHorizontal();
                        DrawClipLink(clip, entry.Path);

                        if (SamirinUi.IconButton(SamirinUi.Icons.Delete, "この Clip から削除", 24f)
                            && RemoveBindingFromClip(clip, entry.Path, entry.PropertyName, "競合 Clip からプロパティを削除"))
                        {
                            toRemoveClips.Add((target, clip));
                            OnBindingRemoved(entry);
                        }
                        EditorGUILayout.EndHorizontal();
                    }
                    EditorGUILayout.EndVertical();
                }
            });
            EditorGUILayout.EndVertical();
        }

        private void DrawClipLink(AnimationClip clip, string path)
        {
            if (GUILayout.Button("  • " + clip.name, ClickableLabelStyle))
            {
                SelectTransformAtPath(path);
                AnimationWindowHelper.EnsureAnimationWindowOpenAndSetClip(clip);
            }
        }

        private void OnBindingRemoved(ConflictEntry entry)
        {
            SelectTransformAtPath(entry.Path);
            AnimationClipSelector.InvalidatePathConflictCache();
        }

        private List<ConflictTargetInfo> BuildFallbackSelfTargets()
        {
            if (_clip == null)
                return new List<ConflictTargetInfo>();

            return new List<ConflictTargetInfo>
            {
                new ConflictTargetInfo
                {
                    LayerName = "選択",
                    Clips = new List<AnimationClip> { _clip }
                }
            };
        }

        private static bool RemoveBindingFromClips(IEnumerable<AnimationClip> clips, string path, string propertyName, string undoName)
        {
            var anyRemoved = false;
            foreach (var clip in clips)
                anyRemoved |= RemoveBindingFromClip(clip, path, propertyName, undoName);
            return anyRemoved;
        }

        /// <summary>指定パス＋属性のカーブを削除する。削除した場合は Clip を Dirty にして true。</summary>
        private static bool RemoveBindingFromClip(AnimationClip clip, string path, string propertyName, string undoName)
        {
            if (clip == null) return false;

            Undo.RecordObject(clip, undoName);
            var removed = false;

            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                if (binding.path != path || binding.propertyName != propertyName) continue;
                AnimationUtility.SetEditorCurve(clip, binding, null);
                removed = true;
            }

            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
            {
                if (binding.path != path || binding.propertyName != propertyName) continue;
                AnimationUtility.SetObjectReferenceCurve(clip, binding, null);
                removed = true;
            }

            if (removed)
                EditorUtility.SetDirty(clip);
            return removed;
        }

        private void SelectTransformAtPath(string path)
        {
            var t = _root != null && !string.IsNullOrEmpty(path) ? _root.transform.Find(path) : null;
            if (t == null)
            {
                Selection.activeGameObject = _root;
                return;
            }

            Selection.activeGameObject = t.gameObject;
            EditorGUIUtility.PingObject(t.gameObject);
        }
    }
}
#endif
