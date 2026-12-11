using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    public class AvatarParamFavoriteStore
    {
        readonly string _prefsKey;
        HashSet<string> _favorites;

        [Serializable]
        class Wrapper { public List<string> names = new List<string>(); }

        public AvatarParamFavoriteStore(string profileKey)
        {
            _prefsKey = $"VRCAvatarParamSetter_Favorites_{profileKey}_{Application.dataPath}";
        }

        HashSet<string> GetFavoriteSet()
        {
            if (_favorites != null)
                return _favorites;

            try
            {
                var list = JsonUtility.FromJson<Wrapper>(EditorPrefs.GetString(_prefsKey, "[]"));
                _favorites = list?.names != null ? new HashSet<string>(list.names) : new HashSet<string>();
            }
            catch
            {
                _favorites = new HashSet<string>();
            }

            return _favorites;
        }

        public bool IsFavorite(string parameterName) => GetFavoriteSet().Contains(parameterName);

        public void SetFavorite(string parameterName, bool favorite)
        {
            var set = GetFavoriteSet();
            if (favorite)
                set.Add(parameterName);
            else
                set.Remove(parameterName);
            EditorPrefs.SetString(_prefsKey, JsonUtility.ToJson(new Wrapper { names = new List<string>(set) }));
        }
    }
}
