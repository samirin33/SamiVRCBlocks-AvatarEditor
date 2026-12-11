using UnityEditor;
using UnityEditor.Animations;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    public class VRCAvatarParamSetterEditor : AvatarParamSetterWindowBase<VRCAvatarParamSetterEditor>
    {
        static readonly AvatarParamFavoriteStore FavoriteStore = new AvatarParamFavoriteStore("Builtin");

        protected override string ReferenceButtonLabel => "VRChat Parameters";
        protected override string ReferenceUrl => "https://creators.vrchat.com/avatars/animator-parameters/";
        protected override string DescriptionHeader => "ビルトインパラメータの役割・詳細";
        protected override string UndoLabelPrefix => "Add VRChat parameter: ";
        protected override AvatarParamFavoriteStore Favorites => FavoriteStore;

        [MenuItem("SBAvatarEditor/Parameter/VRChat Avatar Param Setter", false, 6)]
        public static void Open() => OpenWindow("VRChat Param Setter");

        protected override void DrawParamEntries(AnimatorController controller)
        {
            foreach (var p in VRChatBuiltInParams.All)
            {
                if (!IsHiddenByFavoriteFilter(p, out bool isFavorite))
                    DrawParamRow(controller, p, isFavorite);
            }
        }
    }
}
