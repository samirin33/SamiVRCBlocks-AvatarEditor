using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    public static class VRCAvatarParamSetterCore
    {
        public static bool HasParameter(AnimatorController controller, string parameterName)
        {
            var parameters = controller.parameters;
            for (int i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].name == parameterName)
                    return true;
            }
            return false;
        }
    }

    /// <summary>パラメーター定義の一覧を表示し、Animator Controller へ追加するウィンドウの共通部分。</summary>
    /// <remarks>折りたたみ・スクロール・お気に入りフィルターはウィンドウ種別ごとに static で保持するため、TSelf で型を分けている。</remarks>
    public abstract class AvatarParamSetterWindowBase<TSelf> : EditorWindow where TSelf : AvatarParamSetterWindowBase<TSelf>
    {
        static bool s_showParamDescriptions = true;
        static Vector2 s_paramDescriptionScroll;
        static bool s_showFavoritesOnly;

        RuntimeAnimatorController _animatorController;

        protected abstract string ReferenceButtonLabel { get; }
        protected abstract string ReferenceUrl { get; }
        protected abstract string DescriptionHeader { get; }
        protected abstract string UndoLabelPrefix { get; }
        protected abstract AvatarParamFavoriteStore Favorites { get; }

        protected abstract void DrawParamEntries(AnimatorController controller);

        static GUIStyle WrappedLabelStyle => new GUIStyle(EditorStyles.label) { wordWrap = true };

        protected static void OpenWindow(string title)
        {
            var w = GetWindow<TSelf>();
            w.titleContent = new GUIContent(title);
            w.AssignAnimatorFromEditorWindow();
        }

        protected void OnEnable()
        {
            if (_animatorController == null)
                AssignAnimatorFromEditorWindow();
        }

        void AssignAnimatorFromEditorWindow()
        {
            var controller = Samirin33.AvatarEditor.Tools.Editor.AnimatorGraphAccess.EditingController;
            if (controller != null)
                _animatorController = controller;
        }

        protected void OnGUI()
        {
            SamirinEditorStyleHelper.DrawWithBlueBackground(() =>
            {
                EditorGUILayout.Space(4);
                DrawToolbarButton(() =>
                {
                    if (GUILayout.Button(ReferenceButtonLabel, GUILayout.Height(22)))
                        Application.OpenURL(ReferenceUrl);
                });
                _animatorController = (RuntimeAnimatorController)EditorGUILayout.ObjectField(
                    "Animator Controller",
                    _animatorController,
                    typeof(RuntimeAnimatorController),
                    false);

                EditorGUILayout.Space(4);

                // パラメーターの説明は Animator が未設定でも表示する
                DrawParamDescriptionSection();
                DrawToolbarButton(() =>
                    s_showFavoritesOnly = GUILayout.Toggle(s_showFavoritesOnly, "お気に入りのみ表示", "Button", GUILayout.Height(22)));

                if (_animatorController == null)
                    SamirinUi.Message("Animator Controller を指定してください。", MessageType.Info);
                else if (!(_animatorController is AnimatorController))
                    SamirinUi.Message("Animator Controller アセット（.controller）を指定してください。", MessageType.Warning);
            }, new Rect(0, 0, position.width, position.height));
        }

        static void DrawToolbarButton(System.Action draw)
        {
            EditorGUILayout.BeginHorizontal();
            draw();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(4);
        }

        void DrawParamDescriptionSection()
        {
            s_showParamDescriptions = EditorGUILayout.BeginFoldoutHeaderGroup(s_showParamDescriptions, DescriptionHeader);
            if (s_showParamDescriptions)
            {
                EditorGUILayout.Space(2);
                s_paramDescriptionScroll = EditorGUILayout.BeginScrollView(s_paramDescriptionScroll, GUILayout.ExpandHeight(true));
                DrawParamEntries(_animatorController as AnimatorController);
                EditorGUILayout.EndScrollView();
            }
            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        protected bool IsHiddenByFavoriteFilter(AvatarParamDef p, out bool isFavorite)
        {
            isFavorite = Favorites.IsFavorite(p.Name);
            return s_showFavoritesOnly && !isFavorite;
        }

        protected void DrawParamRow(AnimatorController controller, AvatarParamDef p, bool isFavorite)
        {
            SamirinUi.BeginSection();
            DrawParamInfo(p, isFavorite);

            EditorGUILayout.Space(2);
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();

            if (SamirinUi.IconButton(SamirinUi.Icons.TextCopy, "名前をコピー", 28f))
                EditorGUIUtility.systemCopyBuffer = p.Name;

            bool hasParam = controller != null && VRCAvatarParamSetterCore.HasParameter(controller, p.Name);
            using (new EditorGUI.DisabledScope(controller == null || hasParam))
            {
                if (GUILayout.Button(hasParam ? "追加済み" : "Animatorへ追加", GUILayout.Width(120)))
                {
                    Undo.RecordObject(controller, UndoLabelPrefix + p.Name);
                    controller.AddParameter(p.Name, p.Type);
                    EditorUtility.SetDirty(controller);
                    AssetDatabase.SaveAssetIfDirty(controller);
                }
            }

            EditorGUILayout.EndHorizontal();
            SamirinUi.EndSection();
            EditorGUILayout.Space(2);
        }

        protected virtual void DrawParamInfo(AvatarParamDef p, bool isFavorite) => DrawParamSummary(p, isFavorite);

        protected void DrawParamSummary(AvatarParamDef p, bool isFavorite)
        {
            EditorGUILayout.BeginHorizontal();
            bool newFavorite = GUILayout.Toggle(isFavorite, isFavorite ? "★" : "☆", "Button", GUILayout.Width(30));
            if (newFavorite != isFavorite)
                Favorites.SetFavorite(p.Name, newFavorite);
            EditorGUILayout.LabelField($"{p.Name} ({p.Type})", EditorStyles.label);
            EditorGUILayout.EndHorizontal();

            var wrapped = WrappedLabelStyle;
            if (!string.IsNullOrEmpty(p.Description))
                EditorGUILayout.LabelField(p.Description, wrapped);
            EditorGUILayout.LabelField("可動範囲: " + AvatarParamRangeResolver.GetRangeText(p), wrapped);
        }
    }
}
