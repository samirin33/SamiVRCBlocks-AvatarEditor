#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Samirin33.Editor;

namespace Samirin33.SamirinVRCUtility.AvatarEditor
{
    static class AnimationClipSelectorSettingsProvider
    {
        const string SettingsPath = "Preferences/Samirin Editor Tools/Animation Clip Selector";

        [SettingsProvider]
        public static SettingsProvider Create()
        {
            return new SettingsProvider(SettingsPath, SettingsScope.User)
            {
                label = "Animation Clip Selector",
                keywords = new HashSet<string>(new[] { "Animation", "Clip", "Selector", "競合", "GUID", "ignore", "無視" }),
                guiHandler = OnGUI
            };
        }

        static void OnGUI(string searchContext)
        {
            SamirinEditorStyleHelper.DrawWithBlueBackgroundForSettingsGui(() =>
            {
                // Preferences から初回作成した場合はアセット既定値のまま（Selector 用の初期値は入れない）
                var settings = AnimationClipSelector.LoadOrCreateSettings(applySelectorDefaults: false);
                if (settings == null)
                {
                    SamirinUi.Message("設定アセットを読み込めませんでした。", MessageType.Warning);
                    return;
                }

                var so = new SerializedObject(settings);
                var ignoreClipsProp = so.FindProperty("_ignoreClips");
                if (ignoreClipsProp == null)
                {
                    SamirinUi.Message("IgnoreClips プロパティが見つかりません。", MessageType.Warning);
                    return;
                }

                EditorGUILayout.Space(4);
                EditorGUI.BeginChangeCheck();
                var replaceDropdown = EditorGUILayout.ToggleLeft(
                    new GUIContent(
                        "Animation ウィンドウの Clip ドロップダウンを置き換える",
                        "有効時、Animation ウィンドウの Clip 選択を Animation Clip Selector と同じ一覧 UI に差し替えます（Harmony）。"),
                    AnimationClipSelector.ReplaceAnimationWindowDropdown);
                if (EditorGUI.EndChangeCheck())
                    AnimationClipSelector.ReplaceAnimationWindowDropdown = replaceDropdown;

                EditorGUILayout.Space(8);
                const float helpBoxHeight = 52f;
                var helpRect = EditorGUILayout.GetControlRect(false, helpBoxHeight);
                SamirinUi.Message(helpRect,
                    "ここに登録した AnimationClip は、レイヤー間の競合警告の対象外になります。\n" +
                    "（例: 意図的に複数レイヤーで使うクリップを追加）",
                    MessageType.Info);
                EditorGUILayout.Space(4);

                so.Update();
                EditorGUILayout.PropertyField(ignoreClipsProp, new GUIContent("競合警告を無視する AnimationClip 一覧"), true);
                so.ApplyModifiedProperties();

                if (GUI.changed)
                {
                    EditorUtility.SetDirty(settings);
                    AssetDatabase.SaveAssets();
                    AnimationClipSelector.InvalidatePathConflictCache();
                }

                EditorGUILayout.Space(8);
                EditorGUILayout.LabelField("無視しているコンフリクト", EditorStyles.boldLabel);
                SamirinUi.Message(
                    "競合詳細ウィンドウの「このコンフリクトを無視する」で追加したパス＋属性です。戻すと警告が再表示されます。",
                    MessageType.Info);

                var ignored = settings.IgnoredConflicts;
                if (ignored == null || ignored.Count == 0)
                {
                    EditorGUILayout.LabelField("なし", EditorStyles.miniLabel);
                }
                else
                {
                    var removeIndex = -1;
                    for (int i = 0; i < ignored.Count; i++)
                    {
                        var entry = ignored[i];
                        if (entry == null) continue;

                        EditorGUILayout.BeginHorizontal();
                        EditorGUILayout.LabelField(new GUIContent(FormatIgnoredConflict(entry), entry.controllerPath + "\n" + entry.path), GUILayout.MinWidth(80));
                        if (SamirinUi.IconButton(SamirinUi.Icons.Refresh, "戻す", 28f))
                            removeIndex = i;
                        EditorGUILayout.EndHorizontal();
                    }

                    if (removeIndex >= 0)
                    {
                        Undo.RecordObject(settings, "無視したコンフリクトを戻す");
                        if (settings.RemoveIgnoredConflictAt(removeIndex))
                        {
                            AnimationClipSelectorStateManager.SetSettingsInstance(settings);
                            AnimationClipSelectorStateManager.RequestSave();
                            AnimationClipSelector.InvalidatePathConflictCache();
                            AnimationClipSelector.RefreshOpenConflictDetailsWindows();
                        }
                    }
                }

                EditorGUILayout.Space(4);
                if (GUILayout.Button("Animation Clip Selector を開く", GUILayout.Height(22)))
                    AnimationClipSelector.Open();
            });
        }

        static string FormatIgnoredConflict(IgnoredConflictEntry entry)
        {
            var controllerName = string.IsNullOrEmpty(entry.controllerPath)
                ? "(Controller 不明)"
                : Path.GetFileNameWithoutExtension(entry.controllerPath);
            var target = string.IsNullOrEmpty(entry.path) ? "(ルート)" : entry.path;
            if (!string.IsNullOrEmpty(entry.propertyName))
                target += "." + entry.propertyName;
            if (!string.IsNullOrEmpty(entry.typeName))
                target += " [" + entry.typeName + "]";
            return controllerName + ": " + target;
        }
    }
}
#endif
