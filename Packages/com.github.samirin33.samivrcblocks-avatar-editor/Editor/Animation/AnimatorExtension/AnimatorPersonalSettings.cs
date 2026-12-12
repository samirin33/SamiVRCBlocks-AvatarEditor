using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator 拡張の開発補助情報（ステート / パラメーターの色、遷移のカーブ、ステート名と Clip 名のリンク）。
    /// 情報は AnimatorController アセット内の非表示 TextAsset（サブアセット）に内包する。
    /// JSON をそのまま書くと <c>{}</c> が Unity YAML パーサーの「Expected closing '}'」を誘発するため、
    /// ディスク上は <c>b64.</c> 接頭辞付き Base64 で保持する（旧プレーン JSON も読み取り時に移行する）。
    /// TextAsset は Unity 標準の型なので、このツールが無い環境でもエラーや警告は出ず、単に無視される。
    /// 書き込めないコントローラー（読み取り専用パッケージ内など）の分は、そのセッション中だけメモリに保持する。
    /// この TextAsset はどこからも参照されないため、アバターのビルド（アセットバンドル）には含まれない。
    /// </summary>
    internal static class AnimatorPersonalSettings
    {
        /// <summary>コントローラーに内包する TextAsset の名前（これで自分の分を見分ける）。</summary>
        private const string EmbeddedAssetName = "SamiVRCBlocks.AnimatorPersonal";

        /// <summary>内包データ内でコントローラーの GUID を置き換えるトークン（コントローラーを複製しても復元できるようにする）。</summary>
        private const string GuidToken = "{guid}";

        /// <summary>
        /// TextAsset 本文が Base64 化された JSON であることを示す接頭辞。
        /// コロンは使わない（YAML がキー区切りと誤認しないようにする）。
        /// </summary>
        private const string Base64Prefix = "b64.";

        private const string ControllerExtension = ".controller";

        private static readonly Regex OwnerGuidRegex = new Regex(
            @"GlobalObjectId_V1-\d+-(?<g>[0-9a-f]{32})-|^[pf]:(?<g>[0-9a-f]{32})/", RegexOptions.Compiled);

        [Serializable]
        private struct ColorEntry
        {
            public string key;
            public Color color;
        }

        [Serializable]
        private struct VectorEntry
        {
            public string key;
            public Vector2 value;
        }

        [Serializable]
        private sealed class Data
        {
            public int version = 1;
            public List<ColorEntry> colors = new List<ColorEntry>();
            public List<VectorEntry> curves = new List<VectorEntry>();
            public List<string> linkedStates = new List<string>();
            public List<string> unlinkedStates = new List<string>();
        }

        private static Dictionary<string, Color> _colors;
        private static Dictionary<string, Vector2> _curves;
        private static HashSet<string> _linkedStates;
        private static HashSet<string> _unlinkedStates;
        private static readonly HashSet<string> LoadedGuids = new HashSet<string>();
        private static readonly HashSet<string> DirtyGuids = new HashSet<string>();
        private static readonly Dictionary<int, string> ObjectKeyCache = new Dictionary<int, string>();
        private static bool _saveQueued;

        public static event Action Changed;

        // ---- キー ----

        /// <summary>アセット内オブジェクトのセッションをまたいで安定したキー（未保存オブジェクトは null）。</summary>
        public static string GetObjectKey(Object obj)
        {
            if (obj == null)
                return null;
            var id = obj.GetInstanceID();
            if (ObjectKeyCache.TryGetValue(id, out var cached))
                return cached;
            var gid = GlobalObjectId.GetGlobalObjectIdSlow(obj);
            if (gid.targetObjectId == 0)
                return null;
            var key = gid.ToString();
            EnsureControllerLoaded(gid.assetGUID.ToString());
            ObjectKeyCache[id] = key;
            return key;
        }

        public static string GetParameterKey(Object controller, string parameterName) =>
            controller != null && !string.IsNullOrEmpty(parameterName) && GetAssetGuid(controller) is { } guid
                ? "p:" + guid + "/" + parameterName
                : null;

        public static string GetFolderKey(Object controller, string folderPath) =>
            controller != null && !string.IsNullOrEmpty(folderPath) && GetAssetGuid(controller) is { } guid
                ? "f:" + guid + "/" + folderPath
                : null;

        private static string GetAssetGuid(Object asset)
        {
            var path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path))
                return null;
            var guid = AssetDatabase.AssetPathToGUID(path);
            EnsureControllerLoaded(guid);
            return guid;
        }

        /// <summary>キーが属するコントローラーの GUID（解釈できなければ null）。</summary>
        private static string GetOwnerGuid(string key)
        {
            if (string.IsNullOrEmpty(key))
                return null;
            var m = OwnerGuidRegex.Match(key);
            return m.Success ? m.Groups["g"].Value : null;
        }

        private static string StripGuid(string key, string guid) => key.Replace(guid, GuidToken);

        private static string RestoreGuid(string key, string guid) => key.Replace(GuidToken, guid);

        // ---- 色 ----

        public static bool TryGetColor(string key, out Color color)
        {
            Load();
            color = default;
            return key != null && _colors.TryGetValue(key, out color);
        }

        public static bool TryGetObjectColor(Object obj, out Color color) => TryGetColor(GetObjectKey(obj), out color);

        public static void SetColor(string key, Color? color)
        {
            if (key == null)
                return;
            Load();
            var unchanged = color.HasValue
                ? _colors.TryGetValue(key, out var current) && current == color.Value
                : !_colors.ContainsKey(key);
            if (unchanged)
                return;
            BeginUndoScope("Change Animator Color");
            TouchForUndo(key, false);
            SetOrRemove(_colors, key, color.HasValue, color.GetValueOrDefault());
            MarkDirty(key);
            EndUndoScope();
        }

        public static void SetObjectColor(Object obj, Color? color) => SetColor(GetObjectKey(obj), color);

        /// <summary>指定プレフィックスで始まるキーの色をすべて消す（フォルダ配下の一括変更用）。</summary>
        public static void ClearColorsWithPrefix(string prefix)
        {
            if (string.IsNullOrEmpty(prefix))
                return;
            Load();
            var targets = new List<string>();
            foreach (var k in _colors.Keys)
            {
                if (k.StartsWith(prefix, StringComparison.Ordinal))
                    targets.Add(k);
            }

            if (targets.Count == 0)
                return;
            BeginUndoScope("Change Animator Color");
            foreach (var k in targets)
            {
                TouchForUndo(k, false);
                _colors.Remove(k);
            }

            MarkDirty(prefix);
            EndUndoScope();
        }

        public static void RenameColorKey(string oldKey, string newKey)
        {
            if (oldKey == null || newKey == null || oldKey == newKey)
                return;
            Load();
            if (!_colors.TryGetValue(oldKey, out var c))
                return;
            _colors.Remove(oldKey);
            _colors[newKey] = c;
            MarkDirty(oldKey, newKey);
        }

        public static void RenameColorKeysWithPrefix(string oldPrefix, string newPrefix)
        {
            if (string.IsNullOrEmpty(oldPrefix) || newPrefix == null || oldPrefix == newPrefix)
                return;
            Load();
            var moved = false;
            foreach (var k in new List<string>(_colors.Keys))
            {
                if (!k.StartsWith(oldPrefix, StringComparison.Ordinal))
                    continue;
                var c = _colors[k];
                _colors.Remove(k);
                _colors[newPrefix + k.Substring(oldPrefix.Length)] = c;
                moved = true;
            }

            if (moved)
                MarkDirty(oldPrefix, newPrefix);
        }

        // ---- 遷移のカーブ ----

        public static bool TryGetCurve(string key, out Vector2 offset)
        {
            Load();
            offset = default;
            return key != null && _curves.TryGetValue(key, out offset);
        }

        /// <param name="save">false のときは変更だけ記録し、保存は後で <see cref="Save"/> を呼んだときに行う（ドラッグ中用）。</param>
        public static void SetCurve(string key, Vector2? offset, bool save = true)
        {
            if (key == null)
                return;
            Load();
            var unchanged = offset.HasValue
                ? _curves.TryGetValue(key, out var current) && current == offset.Value
                : !_curves.ContainsKey(key);
            if (unchanged)
                return;
            BeginUndoScope("Change Animator Transition Curve");
            TouchForUndo(key, true);
            SetOrRemove(_curves, key, offset.HasValue, offset.GetValueOrDefault());
            if (save)
                MarkDirty(key);
            else
                TrackDirtyOwner(key);
            EndUndoScope();
        }

        // ---- Undo ----

        [Serializable]
        private struct UndoEntry
        {
            public string key;
            public bool isCurve;
            public bool present;
            public Color color;
            public Vector2 vector;
        }

        [Serializable]
        private sealed class UndoState
        {
            public List<UndoEntry> entries = new List<UndoEntry>();
        }

        private static int _undoDepth;
        private static string _undoName;
        private static readonly Dictionary<string, UndoEntry> UndoPre = new Dictionary<string, UndoEntry>();
        private static AnimatorPersonalUndoProxy _undoProxy;
        private static readonly List<AnimatorPersonalUndoProxy> UndoProxies = new List<AnimatorPersonalUndoProxy>();

        /// <summary>
        /// 色 / カーブの変更をひとまとめにして 1 つの Undo ステップにする。<see cref="EndUndoScope"/> と対で呼ぶ（入れ子可）。
        /// 個々の Set 系メソッドは単独でも自動でスコープを開くので、複数の変更や連続ドラッグをまとめたいときだけ使う。
        /// </summary>
        public static void BeginUndoScope(string name)
        {
            if (_undoDepth == 0)
            {
                _undoName = name;
                UndoPre.Clear();
            }

            _undoDepth++;
        }

        public static void EndUndoScope()
        {
            if (_undoDepth == 0)
                return;
            if (--_undoDepth == 0)
                CommitUndo();
        }

        /// <summary>変更前の値を、スコープ内で最初に触ったときだけ記録する。</summary>
        private static void TouchForUndo(string key, bool isCurve)
        {
            var id = (isCurve ? "c:" : "k:") + key;
            if (!UndoPre.ContainsKey(id))
                UndoPre[id] = CaptureUndoEntry(key, isCurve);
        }

        private static UndoEntry CaptureUndoEntry(string key, bool isCurve)
        {
            var e = new UndoEntry { key = key, isCurve = isCurve };
            if (isCurve)
                e.present = _curves.TryGetValue(key, out e.vector);
            else
                e.present = _colors.TryGetValue(key, out e.color);
            return e;
        }

        private static void CommitUndo()
        {
            if (UndoPre.Count == 0)
                return;
            var pre = new UndoState();
            var post = new UndoState();
            var changed = false;
            foreach (var before in UndoPre.Values)
            {
                var after = CaptureUndoEntry(before.key, before.isCurve);
                pre.entries.Add(before);
                post.entries.Add(after);
                changed |= before.present != after.present
                           || (after.present && (before.isCurve ? before.vector != after.vector : before.color != after.color));
            }

            UndoPre.Clear();
            if (!changed)
                return;

            if (_undoProxy == null)
            {
                _undoProxy = ScriptableObject.CreateInstance<AnimatorPersonalUndoProxy>();
                _undoProxy.hideFlags = HideFlags.HideAndDontSave;
                UndoProxies.Add(_undoProxy);
            }

            Undo.FlushUndoRecordObjects();
            _undoProxy.state = JsonUtility.ToJson(pre);
            Undo.RecordObject(_undoProxy, _undoName);
            _undoProxy.state = _undoProxy.applied = JsonUtility.ToJson(post);
            EditorUtility.SetDirty(_undoProxy);
        }

        /// <summary>
        /// ドメインリロードを越えて残っている Undo 用オブジェクトを拾い直す（Undo 履歴もリロードを越えて残るため）。
        /// Undo / Redo の検知は undoRedoPerformed だけに頼らない。他のエディター拡張がそのイベント内で例外を投げると、
        /// 後続のハンドラーが呼ばれなくなるため、毎フレーム state の変化も確認する。
        /// </summary>
        [InitializeOnLoadMethod]
        private static void InitializeUndo()
        {
            foreach (var o in Resources.FindObjectsOfTypeAll<AnimatorPersonalUndoProxy>())
            {
                o.applied = o.state;
                UndoProxies.Add(o);
                _undoProxy ??= o;
            }

            Undo.undoRedoPerformed += PollUndoProxies;
            EditorApplication.update += PollUndoProxies;
        }

        private static void PollUndoProxies()
        {
            for (var i = 0; i < UndoProxies.Count; i++)
            {
                var proxy = UndoProxies[i];
                if (proxy == null)
                {
                    UndoProxies.RemoveAt(i--);
                    continue;
                }

                if (proxy.state != proxy.applied)
                    ApplyUndoState(proxy);
            }
        }

        private static void ApplyUndoState(AnimatorPersonalUndoProxy proxy)
        {
            var json = proxy.state;
            proxy.applied = json;
            if (string.IsNullOrEmpty(json))
                return;

            UndoState state;
            try
            {
                state = JsonUtility.FromJson<UndoState>(json);
            }
            catch
            {
                return;
            }

            if (state?.entries == null)
                return;
            Load();
            foreach (var e in state.entries)
            {
                if (string.IsNullOrEmpty(e.key))
                    continue;
                if (e.isCurve)
                    SetOrRemove(_curves, e.key, e.present, e.vector);
                else
                    SetOrRemove(_colors, e.key, e.present, e.color);
                TrackDirtyOwner(e.key);
            }

            Changed?.Invoke();
            QueueSave();
        }

        // ---- ステート名と Clip 名のリンク ----

        /// <summary>明示的に設定されたリンク状態（未設定なら null）。</summary>
        public static bool? GetStateLinkOverride(Object state)
        {
            Load();
            var key = GetObjectKey(state);
            if (key == null)
                return null;
            if (_linkedStates.Contains(key))
                return true;
            if (_unlinkedStates.Contains(key))
                return false;
            return null;
        }

        public static void SetStateLinked(Object state, bool linked)
        {
            var key = GetObjectKey(state);
            if (key == null)
                return;
            Load();
            var changed = linked ? _linkedStates.Add(key) | _unlinkedStates.Remove(key) : _unlinkedStates.Add(key) | _linkedStates.Remove(key);
            if (changed)
                MarkDirty(key);
        }

        // ---- 保存 ----

        public static void Save()
        {
            if (_colors == null || DirtyGuids.Count == 0)
                return;
            var guids = new List<string>(DirtyGuids);
            DirtyGuids.Clear();
            var wrote = false;
            foreach (var guid in guids)
            {
                try
                {
                    if (WriteEmbedded(guid))
                        wrote = true;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[SamiVRCBlocks] Animator 補助情報のコントローラーへの書き込みに失敗しました ({ex.GetType().Name}: {ex.Message})");
                }
            }

            // Base64 移行や色変更をディスクへ確定し、再インポート時の YAML 警告を止める
            if (wrote)
                AssetDatabase.SaveAssets();
        }

        private static void MarkDirty(params string[] keys)
        {
            foreach (var k in keys)
                TrackDirtyOwner(k);
            Changed?.Invoke();
            QueueSave();
        }

        private static void SetOrRemove<T>(Dictionary<string, T> table, string key, bool present, T value)
        {
            if (present)
                table[key] = value;
            else
                table.Remove(key);
        }

        private static void TrackDirtyOwner(string key)
        {
            var guid = GetOwnerGuid(key);
            if (guid != null)
                DirtyGuids.Add(guid);
        }

        private static void QueueSave()
        {
            if (_saveQueued)
                return;
            _saveQueued = true;
            EditorApplication.delayCall += () =>
            {
                _saveQueued = false;
                Save();
            };
        }

        // ---- コントローラーへの内包 ----

        /// <summary>内包できるのは Assets 内、または編集可能（Embedded / Local）パッケージ内の .controller のみ。</summary>
        private static bool CanEmbed(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(ControllerExtension, StringComparison.OrdinalIgnoreCase))
                return false;
            if (path.StartsWith("Assets/", StringComparison.Ordinal))
                return true;
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
            return package != null
                   && (package.source == UnityEditor.PackageManager.PackageSource.Embedded
                       || package.source == UnityEditor.PackageManager.PackageSource.Local);
        }

        private static TextAsset FindEmbeddedAsset(string path)
        {
            // 非表示（HideInHierarchy）のサブアセットは LoadAllAssetRepresentationsAtPath には含まれない
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (o is TextAsset text && text.name == EmbeddedAssetName)
                    return text;
            }

            return null;
        }

        /// <summary>コントローラーごとに 1 回、内包データを読み込んでメモリへ反映する。</summary>
        private static void EnsureControllerLoaded(string guid)
        {
            if (string.IsNullOrEmpty(guid) || LoadedGuids.Contains(guid))
                return;
            Load();
            LoadedGuids.Add(guid);

            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(ControllerExtension, StringComparison.OrdinalIgnoreCase))
                return;

            Data data = null;
            var needsBase64Rewrite = false;
            try
            {
                var asset = FindEmbeddedAsset(path);
                if (asset != null)
                {
                    var raw = new SerializedObject(asset).FindProperty("m_Script")?.stringValue;
                    if (string.IsNullOrEmpty(raw))
                    {
                        data = new Data();
                    }
                    else
                    {
                        needsBase64Rewrite = !IsBase64Payload(raw);
                        var json = DecodePayload(raw);
                        data = string.IsNullOrEmpty(json) ? new Data() : JsonUtility.FromJson<Data>(json);
                    }
                }
            }
            catch
            {
                // 内包データが壊れている場合も黙って無視する
                return;
            }

            if (data == null)
            {
                // 内包データが無い。書き込めるコントローラーなら補助情報は無いものとして扱う
                if (CanEmbed(path))
                    RemoveEntries(guid);
                return;
            }

            RemoveEntries(guid);
            foreach (var e in data.colors ?? new List<ColorEntry>())
            {
                if (!string.IsNullOrEmpty(e.key))
                    _colors[RestoreGuid(e.key, guid)] = e.color;
            }

            foreach (var e in data.curves ?? new List<VectorEntry>())
            {
                if (!string.IsNullOrEmpty(e.key))
                    _curves[RestoreGuid(e.key, guid)] = e.value;
            }

            RestoreKeys(data.linkedStates, _linkedStates, guid);
            RestoreKeys(data.unlinkedStates, _unlinkedStates, guid);

            // 旧プレーン JSON は YAML パーサー警告の原因なので、書き込み可能な場合は Base64 へ移行する
            if (needsBase64Rewrite && CanEmbed(path))
            {
                DirtyGuids.Add(guid);
                QueueSave();
            }
        }

        private static void RestoreKeys(List<string> source, HashSet<string> target, string guid)
        {
            if (source == null)
                return;
            foreach (var k in source)
            {
                if (!string.IsNullOrEmpty(k))
                    target.Add(RestoreGuid(k, guid));
            }
        }

        private static bool IsOwnedBy(string key, string guid) => GetOwnerGuid(key) == guid;

        private static bool IsBase64Payload(string raw) =>
            !string.IsNullOrEmpty(raw) && raw.StartsWith(Base64Prefix, StringComparison.Ordinal);

        private static string EncodePayload(string json) =>
            Base64Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json ?? string.Empty));

        /// <summary>Base64 本文、または互換用の旧プレーン JSON をデコードする。</summary>
        private static string DecodePayload(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return null;
            if (!IsBase64Payload(raw))
                return raw;
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(raw.Substring(Base64Prefix.Length)));
            }
            catch
            {
                return null;
            }
        }

        private static void RemoveEntries(string guid)
        {
            foreach (var k in _colors.Keys.Where(k => IsOwnedBy(k, guid)).ToList())
                _colors.Remove(k);
            foreach (var k in _curves.Keys.Where(k => IsOwnedBy(k, guid)).ToList())
                _curves.Remove(k);
            _linkedStates.RemoveWhere(k => IsOwnedBy(k, guid));
            _unlinkedStates.RemoveWhere(k => IsOwnedBy(k, guid));
        }

        private static IEnumerable<(string key, T value)> OwnedEntries<T>(IEnumerable<KeyValuePair<string, T>> table, string guid) =>
            table.Where(kv => IsOwnedBy(kv.Key, guid))
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => (StripGuid(kv.Key, guid), kv.Value));

        private static IEnumerable<string> OwnedKeys(IEnumerable<string> keys, string guid) =>
            keys.Where(k => IsOwnedBy(k, guid)).OrderBy(k => k, StringComparer.Ordinal).Select(k => StripGuid(k, guid));

        /// <returns>ディスク上の TextAsset を更新したら true。</returns>
        private static bool WriteEmbedded(string guid)
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (!CanEmbed(path))
                return false;

            var data = new Data();
            data.colors.AddRange(OwnedEntries(_colors, guid).Select(e => new ColorEntry { key = e.key, color = e.value }));
            data.curves.AddRange(OwnedEntries(_curves, guid).Select(e => new VectorEntry { key = e.key, value = e.value }));
            data.linkedStates.AddRange(OwnedKeys(_linkedStates, guid));
            data.unlinkedStates.AddRange(OwnedKeys(_unlinkedStates, guid));

            var payload = EncodePayload(JsonUtility.ToJson(data));
            var existing = FindEmbeddedAsset(path);
            if (existing != null)
            {
                var so = new SerializedObject(existing);
                var prop = so.FindProperty("m_Script");
                if (prop == null || prop.stringValue == payload)
                    return false;
                prop.stringValue = payload;
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(existing);
                return true;
            }

            var isEmpty = data.colors.Count == 0 && data.curves.Count == 0
                          && data.linkedStates.Count == 0 && data.unlinkedStates.Count == 0;
            if (isEmpty)
                return false;
            var controller = AssetDatabase.LoadMainAssetAtPath(path);
            if (controller == null)
                return false;
            var created = new TextAsset(payload) { name = EmbeddedAssetName, hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(created, controller);
            EditorUtility.SetDirty(controller);
            return true;
        }

        /// <summary>コントローラーが再インポートされた（外部更新・取得）ときに、内包データを読み直す。</summary>
        internal static void OnAssetsImported(string[] importedPaths)
        {
            if (LoadedGuids.Count == 0)
                return;
            List<string> reload = null;
            foreach (var p in importedPaths)
            {
                if (!p.EndsWith(ControllerExtension, StringComparison.OrdinalIgnoreCase))
                    continue;
                var guid = AssetDatabase.AssetPathToGUID(p);
                if (LoadedGuids.Contains(guid) && !DirtyGuids.Contains(guid))
                    (reload ??= new List<string>()).Add(guid);
            }

            if (reload == null)
                return;
            EditorApplication.delayCall += () =>
            {
                foreach (var guid in reload)
                {
                    if (DirtyGuids.Contains(guid))
                        continue;
                    LoadedGuids.Remove(guid);
                    EnsureControllerLoaded(guid);
                }

                Changed?.Invoke();
            };
        }

        // ---- メモリ上のテーブル ----

        private static void Load()
        {
            if (_colors != null)
                return;
            _colors = new Dictionary<string, Color>();
            _curves = new Dictionary<string, Vector2>();
            _linkedStates = new HashSet<string>();
            _unlinkedStates = new HashSet<string>();
        }
    }

    /// <summary>AnimatorController の再インポートを <see cref="AnimatorPersonalSettings"/> へ通知する。</summary>
    internal sealed class AnimatorPersonalSettingsPostprocessor : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            AnimatorPersonalSettings.OnAssetsImported(importedAssets);
        }
    }
}
