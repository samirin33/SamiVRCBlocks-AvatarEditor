#if UNITY_EDITOR
using System;
using System.Reflection;
using HarmonyLib;
using UnityEditor;
using UnityEngine;
using Samirin33.AvatarEditor.Animation.Editor;
using Samirin33.AvatarEditor.Patching.Editor;

namespace Samirin33.SamirinVRCUtility.AvatarEditor
{
    /// <summary>
    /// Animation ウィンドウの Clip 選択ドロップダウンを差し替える。
    /// 有効時は DoClipPopup 全体を置き換え、標準の DisplayCustomMenu を出さない。
    /// </summary>
    [InitializeOnLoad]
    internal static class AnimationWindowClipDropdownPatch
    {
        private const BindingFlags Flags =
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static Type _clipPopupType;
        private static Type _callbackInfoType;
        private static FieldInfo _stateField;
        private static FieldInfo _callbackInstanceField;
        private static FieldInfo _clipPopupHashField;
        private static ConstructorInfo _callbackCtor;
        private static MethodInfo _getSelectedClipMethod;
        private static MethodInfo _setSelectedClipMethod;
        private static MethodInfo _sendEventMethod;
        private static MethodInfo _getClipNameMethod;
        private static PropertyInfo _activeRootProp;
        private static PropertyInfo _selectionProp;
        private static PropertyInfo _canCreateClipsProp;
        private static PropertyInfo _activeAnimationPlayerProp;

        static AnimationWindowClipDropdownPatch()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            CacheReflection();

            // DoClipPopup を丸ごと差し替え（標準メニューの一瞬の描画を防ぐ）
            var doClipPopup = AccessTools.DeclaredMethod(
                _clipPopupType,
                "DoClipPopup",
                new[] { typeof(AnimationClip), typeof(GUIStyle) });
            if (doClipPopup == null)
                throw new MissingMethodException(_clipPopupType.FullName, "DoClipPopup");

            var prefix = AccessTools.Method(typeof(AnimationWindowClipDropdownPatch), nameof(DoClipPopupPrefix));
            harmony.Patch(doClipPopup, prefix: new HarmonyMethod(prefix));
        }

        private static void CacheReflection()
        {
            _clipPopupType = typeof(EditorWindow).Assembly.GetType("UnityEditor.AnimationWindowClipPopup")
                             ?? throw new TypeLoadException("UnityEditor.AnimationWindowClipPopup");

            _callbackInfoType = _clipPopupType.GetNestedType("ClipPopupCallbackInfo", Flags)
                                ?? throw new TypeLoadException("AnimationWindowClipPopup.ClipPopupCallbackInfo");

            _stateField = AccessTools.Field(_clipPopupType, "state")
                          ?? throw new MissingFieldException(_clipPopupType.FullName, "state");

            _callbackInstanceField = AccessTools.Field(_callbackInfoType, "instance")
                                     ?? throw new MissingFieldException(_callbackInfoType.FullName, "instance");

            _clipPopupHashField = AccessTools.Field(_clipPopupType, "s_ClipPopupHash");

            _callbackCtor = AccessTools.Constructor(_callbackInfoType, new[] { typeof(int) })
                            ?? throw new MissingMethodException(_callbackInfoType.FullName, ".ctor(int)");

            _getSelectedClipMethod = AccessTools.Method(
                                         _callbackInfoType,
                                         "GetSelectedClipForControl",
                                         new[] { typeof(int), typeof(AnimationClip) })
                                     ?? throw new MissingMethodException(_callbackInfoType.FullName, "GetSelectedClipForControl");

            _setSelectedClipMethod = AccessTools.Method(_callbackInfoType, "SetSelectedClip", new[] { typeof(AnimationClip) })
                                     ?? throw new MissingMethodException(_callbackInfoType.FullName, "SetSelectedClip");

            _sendEventMethod = AccessTools.Method(_callbackInfoType, "SendEvent", Type.EmptyTypes)
                               ?? throw new MissingMethodException(_callbackInfoType.FullName, "SendEvent");

            var curveUtility = typeof(EditorWindow).Assembly.GetType("UnityEditorInternal.CurveUtility")
                               ?? typeof(EditorWindow).Assembly.GetType("UnityEditor.CurveUtility");
            _getClipNameMethod = curveUtility != null
                ? AccessTools.Method(curveUtility, "GetClipName", new[] { typeof(AnimationClip) })
                : null;
        }

        // Harmony prefix: false で元の DoClipPopup（DisplayClipMenu 含む）を完全スキップ
        private static bool DoClipPopupPrefix(
            object __instance,
            AnimationClip clip,
            GUIStyle style,
            ref AnimationClip __result)
        {
            if (!AnimationClipSelector.ReplaceAnimationWindowDropdown)
                return true;

            try
            {
                var position = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight, style);
                int hash = _clipPopupHashField != null
                    ? (int)_clipPopupHashField.GetValue(null)
                    : "s_ClipPopupHash".GetHashCode();
                int controlID = GUIUtility.GetControlID(hash, FocusType.Keyboard, position);

                clip = (AnimationClip)_getSelectedClipMethod.Invoke(null, new object[] { controlID, clip });

                var evt = Event.current;
                if (evt != null)
                {
                    switch (evt.type)
                    {
                        case EventType.Repaint:
                            DrawClipPopupButton(position, style, controlID, clip);
                            break;

                        case EventType.MouseDown:
                            if (evt.button == 0 && position.Contains(evt.mousePosition))
                            {
                                OpenSelectorPopup(__instance, position, controlID);
                                GUIUtility.keyboardControl = controlID;
                                evt.Use();
                            }
                            break;

                        case EventType.KeyDown:
                            if (GUIUtility.keyboardControl == controlID
                                && (evt.keyCode == KeyCode.Return
                                    || evt.keyCode == KeyCode.KeypadEnter
                                    || evt.keyCode == KeyCode.Space))
                            {
                                OpenSelectorPopup(__instance, position, controlID);
                                evt.Use();
                            }
                            break;
                    }
                }

                __result = clip;
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogWarning(
                    $"[SamiVRCBlocks] AnimationWindow Clip ドロップダウン置換に失敗したため標準処理に戻します ({ex.GetType().Name}: {ex.Message})");
                return true;
            }
        }

        private static void DrawClipPopupButton(Rect position, GUIStyle style, int controlID, AnimationClip clip)
        {
            string clipName = GetClipName(clip);
            var buttonContent = new GUIContent(clipName, clip != null ? AssetDatabase.GetAssetPath(clip) : string.Empty);
            style.Draw(position, buttonContent, controlID, false);
        }

        private static string GetClipName(AnimationClip clip)
        {
            if (clip == null)
                return "(None)";
            if (_getClipNameMethod != null)
            {
                try
                {
                    return _getClipNameMethod.Invoke(null, new object[] { clip }) as string ?? clip.name;
                }
                catch
                {
                }
            }

            return clip.name;
        }

        private static void OpenSelectorPopup(object clipPopupInstance, Rect position, int controlID)
        {
            var state = _stateField.GetValue(clipPopupInstance);
            if (state == null)
                return;

            EnsureStateReflection(state.GetType());

            // 標準 DisplayClipMenu は呼ばない。コールバックだけ用意して Selector から選択を返す。
            var callback = _callbackCtor.Invoke(new object[] { controlID });
            _callbackInstanceField.SetValue(null, callback);

            var canCreate = false;
            if (_selectionProp != null && _canCreateClipsProp != null)
            {
                var selection = _selectionProp.GetValue(state);
                if (selection != null)
                    canCreate = (bool)_canCreateClipsProp.GetValue(selection);
            }

            AnimationClipSelectorPopup.Show(
                position,
                // ClipPopupCallbackInfo 経由だと activeAnimationClip setter → OnSelectionChanged で
                // 再生/記録が落ち、かつ復元フックが無い。Helper 経由で状態を維持する。
                onClipChosen: AnimationWindowHelper.SetAnimationWindowClip,
                canCreateClip: canCreate,
                onCreateNewClip: () => TryCreateNewClip(state, controlID));
        }

        private static void EnsureStateReflection(Type stateType)
        {
            _activeRootProp ??= AccessTools.Property(stateType, "activeRootGameObject");
            _selectionProp ??= AccessTools.Property(stateType, "selection");
            if (_selectionProp != null)
                _canCreateClipsProp ??= AccessTools.Property(_selectionProp.PropertyType, "canCreateClips");
            _activeAnimationPlayerProp ??= AccessTools.Property(stateType, "activeAnimationPlayer");
        }

        private static void TryCreateNewClip(object state, int controlID)
        {
            try
            {
                if (state == null)
                    return;

                EnsureStateReflection(state.GetType());
                var root = _activeRootProp?.GetValue(state) as GameObject;
                if (root == null)
                {
                    Debug.LogWarning("[SamiVRCBlocks] Create New Clip: activeRootGameObject がありません。");
                    return;
                }

                // Unity 標準と同じく AnimationWindowUtility.CreateNewClip → AddClipToAnimationPlayerComponent
                var utilityType = typeof(EditorWindow).Assembly.GetType("UnityEditorInternal.AnimationWindowUtility")
                                  ?? typeof(EditorWindow).Assembly.GetType("UnityEditor.AnimationWindowUtility");
                if (utilityType == null)
                {
                    Debug.LogWarning("[SamiVRCBlocks] Create New Clip: AnimationWindowUtility が見つかりません。");
                    return;
                }

                var createMethod = AccessTools.Method(utilityType, "CreateNewClip", new[] { typeof(string) });
                var addMethod = AccessTools.Method(
                    utilityType,
                    "AddClipToAnimationPlayerComponent",
                    new[] { typeof(Component), typeof(AnimationClip) });
                if (createMethod == null || addMethod == null)
                {
                    Debug.LogWarning("[SamiVRCBlocks] Create New Clip: CreateNewClip / AddClip API が見つかりません。");
                    return;
                }

                var newClip = createMethod.Invoke(null, new object[] { root.name }) as AnimationClip;
                if (newClip == null)
                    return; // キャンセル

                AnimationMode.StopAnimationMode();

                var player = _activeAnimationPlayerProp?.GetValue(state) as Component;
                if (player != null)
                    addMethod.Invoke(null, new object[] { player, newClip });

                EnsureCallbackAlive(controlID);
                _setSelectedClipMethod.Invoke(null, new object[] { newClip });
                _sendEventMethod.Invoke(null, null);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] Create New Clip に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        private static void EnsureCallbackAlive(int controlID)
        {
            if (_callbackInstanceField == null || _callbackCtor == null)
                return;
            if (_callbackInstanceField.GetValue(null) != null)
                return;
            _callbackInstanceField.SetValue(null, _callbackCtor.Invoke(new object[] { controlID }));
        }
    }
}
#endif
