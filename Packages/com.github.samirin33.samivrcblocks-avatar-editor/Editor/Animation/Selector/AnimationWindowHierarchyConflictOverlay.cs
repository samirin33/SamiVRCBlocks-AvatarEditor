#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEditor;
using UnityEngine;
using Samirin33.AvatarEditor.Animation.Editor;
using Samirin33.AvatarEditor.Patching.Editor;

namespace Samirin33.SamirinVRCUtility.AvatarEditor
{
    /// <summary>
    /// Animation ウィンドウ左ペインで競合パスを Missing と同様に「(Conflict!)」接尾辞＋色変更で表示し、
    /// 名前の中クリックで競合詳細を開く。
    /// </summary>
    [InitializeOnLoad]
    internal static class AnimationWindowHierarchyConflictOverlay
    {
        private static readonly Color ConflictTextColor = new Color(0.75f, 0.35f, 1f, 1f);
        private const string ConflictSuffix = " (Conflict!)";
        private const float ValueFieldOffsetFromRightSide = 100f;

        private static Type _hierarchyGuiType;
        private static Type _nodeType;
        private static Type _propertyNodeType;
        private static FieldInfo _nodePathField;
        private static FieldInfo _nodePropertyField;
        private static FieldInfo _nodeTypeField;
        private static PropertyInfo _displayNameProp;
        private static PropertyInfo _foldoutStyleWidthProp;
        private static FieldInfo _lineStyleField;

        private static int _cachedClipId;
        private static int _cachedControllerId;
        private static int _cachedGeneration = -1;
        private static ConflictEntry[] _cachedEntries = Array.Empty<ConflictEntry>();
        private static GameObject _cachedRoot;
        private static AnimationClip _cachedClip;
        private static double _nextRefreshTime;

        private static object _activeConflictNode;
        private static string _savedDisplayName;
        private static List<ConflictEntry> _activeMatched;
        private static GameObject _activeRoot;
        private static AnimationClip _activeClip;
        private static bool _overrideNextTextColor;

        static AnimationWindowHierarchyConflictOverlay()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                CacheReflection();
                var doIconAndName = AccessTools.DeclaredMethod(
                    _hierarchyGuiType,
                    "DoIconAndName",
                    new[] { typeof(Rect), _nodeType, typeof(bool), typeof(bool), typeof(float) });
                if (doIconAndName == null)
                    throw new MissingMethodException(_hierarchyGuiType.FullName, "DoIconAndName");

                var prefix = AccessTools.Method(typeof(AnimationWindowHierarchyConflictOverlay), nameof(DoIconAndNamePrefix));
                var postfix = AccessTools.Method(typeof(AnimationWindowHierarchyConflictOverlay), nameof(DoIconAndNamePostfix));
                harmony.Patch(doIconAndName, prefix: new HarmonyMethod(prefix), postfix: new HarmonyMethod(postfix));

                var setColor = AccessTools.DeclaredMethod(_hierarchyGuiType, "SetStyleTextColor", new[] { typeof(GUIStyle), typeof(Color) });
                if (setColor != null)
                {
                    var colorPrefix = AccessTools.Method(typeof(AnimationWindowHierarchyConflictOverlay), nameof(SetStyleTextColorPrefix));
                    harmony.Patch(setColor, prefix: new HarmonyMethod(colorPrefix));
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning(
                    $"[SamiVRCBlocks] AnimationWindow 競合オーバーレイの patch に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        private static void CacheReflection()
        {
            var asm = typeof(EditorWindow).Assembly;
            _hierarchyGuiType = asm.GetType("UnityEditorInternal.AnimationWindowHierarchyGUI")
                                ?? throw new TypeLoadException("UnityEditorInternal.AnimationWindowHierarchyGUI");
            _nodeType = asm.GetType("UnityEditorInternal.AnimationWindowHierarchyNode")
                        ?? throw new TypeLoadException("UnityEditorInternal.AnimationWindowHierarchyNode");
            _propertyNodeType = asm.GetType("UnityEditorInternal.AnimationWindowHierarchyPropertyNode");

            _nodePathField = AccessTools.Field(_nodeType, "path");
            _nodePropertyField = AccessTools.Field(_nodeType, "propertyName");
            _nodeTypeField = AccessTools.Field(_nodeType, "animatableObjectType");

            var treeViewItemType = typeof(UnityEditor.IMGUI.Controls.TreeViewItem);
            _displayNameProp = AccessTools.Property(treeViewItemType, "displayName")
                               ?? AccessTools.Property(_nodeType, "displayName");

            var treeViewGuiType = asm.GetType("UnityEditor.IMGUI.Controls.TreeViewGUI")
                                  ?? asm.GetType("UnityEditorInternal.TreeViewGUI");
            _lineStyleField = AccessTools.Field(_hierarchyGuiType, "lineStyle")
                              ?? (treeViewGuiType != null ? AccessTools.Field(treeViewGuiType, "lineStyle") : null);
            _foldoutStyleWidthProp = AccessTools.Property(_hierarchyGuiType, "foldoutStyleWidth")
                                     ?? (treeViewGuiType != null
                                         ? AccessTools.Property(treeViewGuiType, "foldoutStyleWidth")
                                         : null);
        }

        private static void SetStyleTextColorPrefix(ref Color color)
        {
            // DoIconAndName 内の「描画用」1回目だけ紫へ。直後の restore は触らない。
            if (!_overrideNextTextColor)
                return;
            color = ConflictTextColor;
            _overrideNextTextColor = false;
        }

        private static void ClearActiveNode()
        {
            _activeConflictNode = null;
            _activeMatched = null;
            _savedDisplayName = null;
            _overrideNextTextColor = false;
        }

        private static void DoIconAndNamePrefix(object __instance, Rect rect, object node, bool selected, bool focused, float indent)
        {
            ClearActiveNode();

            if (node == null || _displayNameProp == null)
                return;

            var path = _nodePathField?.GetValue(node) as string;
            if (path == null)
                return;

            if (!TryGetConflictContext(out var root, out var clip, out var entries) || entries.Length == 0)
                return;

            var propertyName = _nodePropertyField?.GetValue(node) as string;
            var animType = _nodeTypeField?.GetValue(node) as Type;
            if (!TryFindMatchingConflicts(entries, path, propertyName, animType, out var matched) || matched.Count == 0)
                return;

            // Missing と同じく displayName + warningText を一度の Label で描く
            _savedDisplayName = _displayNameProp.GetValue(node) as string ?? "";
            if (!_savedDisplayName.EndsWith(ConflictSuffix, StringComparison.Ordinal))
                _displayNameProp.SetValue(node, _savedDisplayName + ConflictSuffix);

            _overrideNextTextColor = true;
            _activeConflictNode = node;
            _activeMatched = matched;
            _activeRoot = root;
            _activeClip = clip;
        }

        private static void DoIconAndNamePostfix(object __instance, Rect rect, object node, bool selected, bool focused, float indent)
        {
            if (_activeConflictNode == null || node == null || !ReferenceEquals(_activeConflictNode, node))
                return;

            if (_displayNameProp != null && _savedDisplayName != null)
                _displayNameProp.SetValue(node, _savedDisplayName);

            var nameRect = GetNameLabelRect(__instance, rect, node, indent);
            var evt = Event.current;
            if (evt != null
                && evt.type == EventType.MouseDown
                && evt.button == 2
                && nameRect.Contains(evt.mousePosition)
                && _activeMatched != null
                && _activeMatched.Count > 0)
            {
                ClipConflictDetailsWindow.Open(_activeClip, _activeMatched, _activeRoot);
                evt.Use();
            }

            ClearActiveNode();
        }

        private static Rect GetNameLabelRect(object hierarchyGui, Rect rect, object node, float indent)
        {
            var labelRect = rect;
            if (_propertyNodeType != null && _propertyNodeType.IsInstanceOfType(node))
                labelRect.width -= ValueFieldOffsetFromRightSide + 2f;

            float foldoutWidth = 14f;
            if (_foldoutStyleWidthProp != null)
            {
                try
                {
                    foldoutWidth = Convert.ToSingle(_foldoutStyleWidthProp.GetValue(hierarchyGui, null));
                }
                catch
                {
                }
            }

            float marginLeft = 0f;
            var lineStyle = _lineStyleField?.GetValue(hierarchyGui) as GUIStyle;
            if (lineStyle != null)
                marginLeft = lineStyle.margin.left;

            labelRect.xMin += (int)(indent + foldoutWidth + marginLeft);
            labelRect.yMin = labelRect.y + (labelRect.height - EditorGUIUtility.singleLineHeight) * 0.5f;
            labelRect.height = EditorGUIUtility.singleLineHeight;
            return labelRect;
        }

        private static bool TryGetConflictContext(out GameObject root, out AnimationClip clip, out ConflictEntry[] entries)
        {
            root = null;
            clip = null;
            entries = Array.Empty<ConflictEntry>();

            if (!AnimationWindowHelper.TryGetAnimationWindowStateUnfocused(out root, out clip, out _))
                return false;
            if (root == null || clip == null)
                return false;

            var animator = AnimationClipSelector.GetAnimatorFromRoot(root);
            var controller = animator != null ? animator.runtimeAnimatorController : null;
            if (controller == null)
                return false;

            var settings = AnimationClipSelector.LoadOrCreateSettings();
            if (settings != null && settings.IsIgnoredClip(clip))
                return false;

            var clipId = clip.GetInstanceID();
            var controllerId = controller.GetInstanceID();
            var generation = AnimationClipSelector.PathConflictCacheGeneration;
            var now = EditorApplication.timeSinceStartup;

            if (generation == _cachedGeneration
                && clipId == _cachedClipId
                && controllerId == _cachedControllerId
                && now < _nextRefreshTime
                && _cachedEntries != null)
            {
                root = _cachedRoot != null ? _cachedRoot : root;
                clip = _cachedClip != null ? _cachedClip : clip;
                entries = _cachedEntries;
                return entries.Length > 0;
            }

            var cache = AnimationClipSelector.BuildPathConflictCache(controller);
            _cachedClipId = clipId;
            _cachedControllerId = controllerId;
            _cachedGeneration = generation;
            _cachedRoot = root;
            _cachedClip = clip;
            _nextRefreshTime = now + 1.0;

            _cachedEntries = cache.TryGetValue(clipId, out var found) && found != null ? found : Array.Empty<ConflictEntry>();
            entries = _cachedEntries;
            return entries.Length > 0;
        }

        private static bool TryFindMatchingConflicts(
            ConflictEntry[] entries,
            string path,
            string propertyName,
            Type animType,
            out List<ConflictEntry> matched)
        {
            matched = new List<ConflictEntry>();
            path = path ?? "";
            propertyName = propertyName ?? "";
            var typeName = animType != null ? animType.Name : "";

            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (entry == null)
                    continue;
                if ((entry.Path ?? "") != path)
                    continue;

                if (!string.IsNullOrEmpty(propertyName))
                {
                    var entryProp = entry.PropertyName ?? "";
                    if (entryProp != propertyName
                        && !(entryProp.StartsWith(propertyName + ".", StringComparison.Ordinal)
                             || propertyName.StartsWith(entryProp + ".", StringComparison.Ordinal)))
                        continue;
                }

                if (!string.IsNullOrEmpty(typeName)
                    && !string.IsNullOrEmpty(entry.TypeName)
                    && !string.Equals(entry.TypeName, typeName, StringComparison.Ordinal))
                    continue;

                matched.Add(entry);
            }

            return matched.Count > 0;
        }
    }
}
#endif
