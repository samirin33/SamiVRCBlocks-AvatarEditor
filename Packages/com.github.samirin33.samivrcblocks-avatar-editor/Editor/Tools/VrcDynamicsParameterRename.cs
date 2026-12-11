using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.Contact.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;
#if SAMIVRCBLOCKS_VRCSDK_CONTACT_ADVANCED_PARAMS
using AdvancedParameter = VRC.Dynamics.ContactReceiver.AdvancedParameter;
#endif

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator パラメーター名の変更に合わせて、シーン上の
    /// VRC PhysBone / Contact Receiver の登録パラメーター（prefix）を書き換える。
    /// </summary>
    internal static class VrcDynamicsParameterRename
    {
        // https://creators.vrchat.com/common-components/physbones/
        private static readonly string[] PhysBoneSuffixes =
        {
            "_IsGrabbed",
            "_IsPosed",
            "_Angle",
            "_Stretch",
            "_Squish",
        };

#if SAMIVRCBLOCKS_VRCSDK_CONTACT_ADVANCED_PARAMS
        // https://creators.vrchat.com/common-components/contacts/#advanced-parameters
        private static readonly string[] ContactAdvancedSuffixes =
        {
            ContactReceiver.PARAM_SENDER_TYPE,
            ContactReceiver.PARAM_SENDER_LOCAL_POSITION_X,
            ContactReceiver.PARAM_SENDER_LOCAL_POSITION_Y,
            ContactReceiver.PARAM_SENDER_LOCAL_POSITION_Z,
            ContactReceiver.PARAM_SENDER_LOSSY_SCALE_X,
            ContactReceiver.PARAM_SENDER_LOSSY_SCALE_Y,
            ContactReceiver.PARAM_SENDER_LOSSY_SCALE_Z,
            ContactReceiver.PARAM_SENDER_VELOCITY_X,
            ContactReceiver.PARAM_SENDER_VELOCITY_Y,
            ContactReceiver.PARAM_SENDER_VELOCITY_Z,
            ContactReceiver.PARAM_SENDER_VELOCITY_MAGNITUDE,
            ContactReceiver.PARAM_POINT_SEPARATION,
            ContactReceiver.PARAM_PROXIMITY_SPEED,
        };
#endif

        /// <summary>
        /// old→new の対応表でシーン内コンポーネントの parameter を更新する。
        /// 一括リネーム時は必ずまとめて渡し、途中状態で prefix がずれないようにする。
        /// </summary>
        public static void ApplyToScene(IReadOnlyDictionary<string, string> renames)
        {
            if (renames == null || renames.Count == 0)
                return;

            var changed = 0;
            changed += ApplyPhysBones(renames);
            changed += ApplyContactReceivers(renames);

            if (changed > 0)
                Debug.Log($"[SamiVRCBlocks] VRC PhysBone / Contact のパラメーター名を {changed} 件更新しました。");
        }

        public static void ApplyToScene(string oldName, string newName)
        {
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) || oldName == newName)
                return;
            ApplyToScene(new Dictionary<string, string>(1, StringComparer.Ordinal) { { oldName, newName } });
        }

        private static int ApplyPhysBones(IReadOnlyDictionary<string, string> renames)
        {
            var count = 0;
            foreach (var pb in FindSceneComponents<VRCPhysBone>())
            {
                if (!TryResolveNewParameter(pb.parameter, renames, PhysBoneSuffixes, out var newParam))
                    continue;
                if (newParam == pb.parameter)
                    continue;

                Undo.RecordObject(pb, "Rename VRC PhysBone Parameter");
                pb.parameter = newParam;
                EditorUtility.SetDirty(pb);
                PrefabUtility.RecordPrefabInstancePropertyModifications(pb);
                count++;
            }

            return count;
        }

        private static int ApplyContactReceivers(IReadOnlyDictionary<string, string> renames)
        {
            var count = 0;
            foreach (var receiver in FindSceneComponents<VRCContactReceiver>())
            {
                var suffixes = CollectContactSuffixes(receiver);
                if (!TryResolveNewParameter(receiver.parameter, renames, suffixes, out var newParam))
                    continue;
                if (newParam == receiver.parameter)
                    continue;

                Undo.RecordObject(receiver, "Rename VRC Contact Parameter");
                receiver.parameter = newParam;
                EditorUtility.SetDirty(receiver);
                PrefabUtility.RecordPrefabInstancePropertyModifications(receiver);
                count++;
            }

            return count;
        }

        private static string[] CollectContactSuffixes(ContactReceiver receiver)
        {
#if SAMIVRCBLOCKS_VRCSDK_CONTACT_ADVANCED_PARAMS
            if (receiver == null)
                return Array.Empty<string>();

            var flags = receiver.advancedParameters;
            var list = new List<string>();
            foreach (var suffix in ContactAdvancedSuffixes)
            {
                // フラグ判定は名前解決時に厳密でなくてよい（renames に無いものは無視される）
                list.Add(suffix);
            }

            if ((flags & AdvancedParameter.CollisionTags) != 0 && receiver.collisionTags != null)
            {
                foreach (var tag in receiver.collisionTags)
                {
                    if (string.IsNullOrWhiteSpace(tag)) continue;
                    list.Add(ContactReceiver.PARAM_COLLISION_TAG_PREFIX + tag);
                }
            }

            return list.ToArray();
#else
            return Array.Empty<string>();
#endif
        }

        /// <summary>
        /// 登録 prefix がそのままリネームされた場合、または prefix+既知サフィックスが
        /// 同じサフィックスを保ったままリネームされた場合に新しい prefix を返す。
        /// 複数サフィックスから矛盾する prefix が出たら更新しない。
        /// </summary>
        private static bool TryResolveNewParameter(
            string registered,
            IReadOnlyDictionary<string, string> renames,
            IReadOnlyList<string> suffixes,
            out string newParam)
        {
            newParam = registered;
            if (string.IsNullOrEmpty(registered))
                return false;

            if (renames.TryGetValue(registered, out var exact))
            {
                newParam = exact;
                return true;
            }

            string agreed = null;
            if (suffixes != null)
            {
                for (var i = 0; i < suffixes.Count; i++)
                {
                    var suffix = suffixes[i];
                    if (string.IsNullOrEmpty(suffix)) continue;
                    if (!TryCandidateFromSuffix(registered, suffix, renames, ref agreed))
                        return false;
                }
            }

            if (agreed == null)
                return false;

            newParam = agreed;
            return true;
        }

        private static bool TryCandidateFromSuffix(
            string registered,
            string suffix,
            IReadOnlyDictionary<string, string> renames,
            ref string agreed)
        {
            var oldFull = registered + suffix;
            if (!renames.TryGetValue(oldFull, out var newFull))
                return true;
            if (!newFull.EndsWith(suffix, StringComparison.Ordinal))
                return false;

            var candidate = newFull.Substring(0, newFull.Length - suffix.Length);
            if (agreed == null)
            {
                agreed = candidate;
                return true;
            }

            return string.Equals(agreed, candidate, StringComparison.Ordinal);
        }

        private static IEnumerable<T> FindSceneComponents<T>() where T : Component
        {
            // 非アクティブ含む。アセット上のプレハブは除外し、開いているシーン上のみ。
            var found = UnityEngine.Object.FindObjectsOfType<T>(true);
            for (var i = 0; i < found.Length; i++)
            {
                var c = found[i];
                if (c == null) continue;
                if (EditorUtility.IsPersistent(c)) continue;
                if (!c.gameObject.scene.IsValid()) continue;
                yield return c;
            }
        }
    }
}
