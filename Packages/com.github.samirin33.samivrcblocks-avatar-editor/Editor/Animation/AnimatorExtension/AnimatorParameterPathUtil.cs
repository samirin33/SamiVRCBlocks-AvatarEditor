using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>'/' 区切りのパラメーター名をフォルダ階層として扱う処理（階層表示とカラム式ピッカーで共有）。</summary>
    internal static class AnimatorParameterPathUtil
    {
        public static string FolderIconName => EditorGUIUtility.isProSkin ? "d_Folder Icon" : "Folder Icon";

        public static GUIContent FolderIcon => EditorGUIUtility.IconContent(FolderIconName);

        public static string GetFolderPath(string name)
        {
            var i = name.LastIndexOf('/');
            return i < 0 ? "" : name.Substring(0, i);
        }

        public static string GetLeaf(string name)
        {
            var i = name.LastIndexOf('/');
            return i < 0 ? name : name.Substring(i + 1);
        }

        public static string Combine(string folder, string name) =>
            string.IsNullOrEmpty(folder) ? name : folder + "/" + name;

        /// <summary>空白区切りの検索語（小文字化済み）。</summary>
        public static string[] SplitSearchTokens(string search) =>
            search.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

        public static bool MatchesAllTokens(string name, string[] tokens)
        {
            var lower = name.ToLowerInvariant();
            return tokens.All(lower.Contains);
        }
    }
}
