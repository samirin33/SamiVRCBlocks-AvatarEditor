using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    public class VRCFaceTrackingParamSetterEditor : AvatarParamSetterWindowBase<VRCFaceTrackingParamSetterEditor>
    {
        const float PreviewSize = 104f;
        static readonly AvatarParamFavoriteStore FavoriteStore = new AvatarParamFavoriteStore("FaceTracking");
        static readonly Dictionary<string, bool> _sectionExpanded = new Dictionary<string, bool>();

        protected override string ReferenceButtonLabel => "VRCFaceTracking Parameters";
        protected override string ReferenceUrl => "https://docs.vrcft.io/docs/tutorial-avatars/tutorial-avatars-extras/parameters";
        protected override string DescriptionHeader => "FaceTrackingパラメータの役割・詳細";
        protected override string UndoLabelPrefix => "Add VRCFT parameter: ";
        protected override AvatarParamFavoriteStore Favorites => FavoriteStore;

        [MenuItem("SBAvatarEditor/Parameter/VRChat FaceTracking Param Setter", false, 7)]
        public static void Open() => OpenWindow("VRCFT Param Setter");

        protected override void DrawParamEntries(AnimatorController controller)
        {
            string currentHeader = null;
            bool isCurrentSectionExpanded = true;

            foreach (var p in VRCFaceTrackingParams.All)
            {
                if (IsHiddenByFavoriteFilter(p, out bool isFavorite))
                    continue;

                string sectionHeader = VRCFaceTrackingCategoryResolver.GetHeader(p.Name);
                if (string.IsNullOrEmpty(sectionHeader))
                    sectionHeader = currentHeader ?? "Other";
                if (sectionHeader != currentHeader)
                {
                    currentHeader = sectionHeader;
                    EditorGUILayout.Space(6);
                    _sectionExpanded.TryGetValue(sectionHeader, out bool expanded);
                    isCurrentSectionExpanded = EditorGUILayout.Foldout(expanded, sectionHeader, true);
                    _sectionExpanded[sectionHeader] = isCurrentSectionExpanded;
                }

                if (isCurrentSectionExpanded)
                    DrawParamRow(controller, p, isFavorite);
            }
        }

        protected override void DrawParamInfo(AvatarParamDef p, bool isFavorite)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.BeginVertical();
            DrawParamSummary(p, isFavorite);
            EditorGUILayout.EndVertical();
            DrawReferenceImagesRight(p.Name);
            EditorGUILayout.EndHorizontal();
        }

        void DrawReferenceImagesRight(string parameterName)
        {
            if (!VRCFaceTrackingReferenceImageResolver.TryGetImageUrls(parameterName, out List<string> urls))
                return;

            EditorGUILayout.BeginVertical(GUILayout.Width(PreviewSize * 2f + 6f));
            EditorGUILayout.BeginHorizontal();
            int maxShow = Mathf.Min(urls.Count, 2);
            for (int i = 0; i < maxShow; i++)
            {
                var texture = EditorImageCache.GetOrRequest(urls[i], this);
                if (texture != null)
                    GUILayout.Label(texture, GUILayout.Width(PreviewSize), GUILayout.Height(PreviewSize));
                else
                    GUILayout.Box("Loading", GUILayout.Width(PreviewSize), GUILayout.Height(PreviewSize));
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
        }
    }
}
