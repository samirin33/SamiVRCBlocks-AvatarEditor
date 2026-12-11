using System;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// <see cref="AnimatorPersonalSettings"/> の色 / カーブ変更を Unity の Undo 履歴に載せるための非表示オブジェクト。
    /// 変更前後の値を JSON 文字列として持ち、Undo / Redo でこの文字列が巻き戻ったときに設定側へ反映する。
    /// </summary>
    internal sealed class AnimatorPersonalUndoProxy : ScriptableObject
    {
        [SerializeField] public string state = "";

        /// <summary>設定側へ反映済みの <see cref="state"/>。Undo 対象にしないため非シリアライズ。</summary>
        [NonSerialized] public string applied = "";
    }
}
