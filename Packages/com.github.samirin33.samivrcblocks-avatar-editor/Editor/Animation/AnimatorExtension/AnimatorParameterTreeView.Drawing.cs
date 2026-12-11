using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using static Samirin33.AvatarEditor.Tools.Editor.AnimatorParameterPathUtil;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorParameterTreeView
    {
        private static readonly Color ZebraColor = new Color(1f, 1f, 1f, 0.035f);
        /// <summary>コントローラー内で未使用のパラメーター名の文字色（薄い黄色）。</summary>
        private static readonly Color UnusedParamTextColor = new Color(1f, 0.95f, 0.75f);

        private const float GradientBrightness = 0.35f;
        private const float GradientWidthRatio = 0.6f;
        private const float GradientSaturation = 0.5f;

        private static GUIStyle _countStyle;
        private static GUIStyle _nameStyle;
        private static GUIStyle _unusedNameStyle;
        private static GUIStyle _triggerStyle;
        private static GUIContent _folderIcon;
        private static Texture2D _gradientTexture;

        private string _colorKeyPrefixParam;
        private string _colorKeyPrefixFolder;
        private AnimatorController _colorKeyController;

        private static Color DropColor(float alpha) => new Color(0.35f, 0.65f, 1f, alpha);

        private static void DrawZebra(Rect row, int index)
        {
            if (index % 2 == 1)
                EditorGUI.DrawRect(row, ZebraColor);
        }

        private void DrawRow(Rect row, TreeNode node, int index)
        {
            var e = Event.current;
            var selected = IsSelected(node);
            var hasFocus = GUIUtility.keyboardControl == _treeControlId;
            var hasColor = TryGetEffectiveColor(node.Path, node.IsFolder, out var rowColor);
            if (e.type == EventType.Repaint)
            {
                // 下から ゼブラ → 色グラデーション → 選択（半透明で下の色を残す） → 左端のラベル
                DrawZebra(row, index);
                if (hasColor)
                    DrawColorGradient(row, rowColor);
                if (selected)
                    EditorGUI.DrawRect(row, hasFocus ? new Color(0.17f, 0.36f, 0.53f, 0.8f) : new Color(0.3f, 0.3f, 0.3f, 0.8f));
                if (hasColor)
                    EditorGUI.DrawRect(new Rect(row.x, row.y + 1f, 3f, row.height - 2f), new Color(rowColor.r, rowColor.g, rowColor.b, 0.95f));
                EditorGUI.DrawRect(new Rect(row.x, row.yMax - 1f, row.width, 1f), new Color(0f, 0f, 0f, 0.15f));
                if (_dragging && _dragCandidate != null && IsBeingDragged(node))
                    EditorGUI.DrawRect(row, new Color(0f, 0f, 0f, 0.25f));
            }

            var x = row.x + 4f + Mathf.Max(0, node.Depth) * Indent;
            var foldRect = new Rect(x, row.y + 2f, 14f, 16f);
            var iconRect = new Rect(x + 14f, row.y + 2f, 16f, 16f);
            var valueRect = new Rect(row.xMax - ValueWidth - 4f, row.y + 2f, ValueWidth, row.height - 4f);
            var nameRect = Rect.MinMaxRect(x + (node.IsFolder ? 32f : 16f), row.y + 1f, node.IsFolder ? row.xMax - 4f : valueRect.xMin - 4f, row.yMax - 1f);

            if (!node.IsFolder)
                DrawValueField(valueRect, node.Parameter);

            var isRenaming = _renamingPath == node.Path && _renamingIsFolder == node.IsFolder;
            if (isRenaming)
            {
                DrawRenameField(nameRect);
            }
            else if (e.type == EventType.Repaint)
            {
                if (node.IsFolder)
                {
                    EditorStyles.foldout.Draw(foldRect, GUIContent.none, false, false, !Collapsed.Contains(node.Path), false);
                    var prevColor = GUI.color;
                    if (hasColor)
                        GUI.color = Color.Lerp(Color.white, rowColor, 0.75f);
                    GUI.DrawTexture(iconRect, _folderIcon.image, ScaleMode.ScaleToFit);
                    GUI.color = prevColor;
                    var nameWidth = _nameStyle.CalcSize(new GUIContent(node.Name)).x;
                    _nameStyle.Draw(nameRect, node.Name, false, false, selected, hasFocus);
                    GUI.Label(new Rect(nameRect.x + nameWidth + 4f, nameRect.y, 60f, nameRect.height), $"({node.ParameterCount})", _countStyle);
                }
                else
                {
                    var style = IsParameterUnused(node.Path) ? _unusedNameStyle : _nameStyle;
                    style.Draw(nameRect, node.Name, false, false, selected, hasFocus);
                }
            }

            if (_dragging && !_dropAtRootEnd && SameNode(_dropTarget, node) && _dropPosition == DropPosition.Into && e.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(row, DropColor(0.15f));
                DrawDropIndicator(row, x);
            }

            if (e.type == EventType.MouseDown && row.Contains(e.mousePosition) && !isRenaming)
                HandleRowMouseDown(e, node, node.IsFolder && foldRect.Contains(e.mousePosition));
        }

        private void DrawValueField(Rect r, AnimatorControllerParameter p)
        {
            var animator = AnimatorGraphAccess.LiveLink ? AnimatorGraphAccess.PreviewAnimator : null;
            var liveLink = animator != null;
            using (new EditorGUI.DisabledScope(liveLink && animator.IsParameterControlledByCurve(p.name)))
            {
                switch (p.type)
                {
                    case AnimatorControllerParameterType.Float:
                    {
                        EditorGUI.BeginChangeCheck();
                        var v = EditorGUI.FloatField(r, liveLink ? animator.GetFloat(p.name) : p.defaultFloat);
                        if (EditorGUI.EndChangeCheck())
                        {
                            if (liveLink) animator.SetFloat(p.name, v);
                            else SetDefault(p, x => x.defaultFloat = v);
                        }

                        break;
                    }
                    case AnimatorControllerParameterType.Int:
                    {
                        EditorGUI.BeginChangeCheck();
                        var v = EditorGUI.IntField(r, liveLink ? animator.GetInteger(p.name) : p.defaultInt);
                        if (EditorGUI.EndChangeCheck())
                        {
                            if (liveLink) animator.SetInteger(p.name, v);
                            else SetDefault(p, x => x.defaultInt = v);
                        }

                        break;
                    }
                    case AnimatorControllerParameterType.Bool:
                    case AnimatorControllerParameterType.Trigger:
                    {
                        EditorGUI.BeginChangeCheck();
                        var style = p.type == AnimatorControllerParameterType.Trigger ? _triggerStyle : GUI.skin.toggle;
                        var v = GUI.Toggle(new Rect(r.x, r.y, 18f, r.height), liveLink ? animator.GetBool(p.name) : p.defaultBool, "", style);
                        if (EditorGUI.EndChangeCheck())
                        {
                            if (liveLink) animator.SetBool(p.name, v);
                            else SetDefault(p, x => x.defaultBool = v);
                        }

                        break;
                    }
                }
            }
        }

        private void SetDefault(AnimatorControllerParameter target, Action<AnimatorControllerParameter> apply)
        {
            Undo.RegisterCompleteObjectUndo(_controller, "Parameter default value changed");
            var parameters = _controller.parameters;
            // 選択中のパラメーターの値を編集したら、選択中の同じ型のパラメーターすべてへ反映する
            var batch = _selection.Count > 1 && IsParameterSelected(target.name);
            var changed = false;
            foreach (var p in parameters)
            {
                if (p.name != target.name && !(batch && p.type == target.type && IsParameterSelected(p.name)))
                    continue;
                apply(p);
                changed = true;
            }

            if (!changed)
                return;
            _controller.parameters = parameters;
            EditorUtility.SetDirty(_controller);
        }

        private void DrawRenameField(Rect r)
        {
            var e = Event.current;
            if (e.type == EventType.KeyDown && GUI.GetNameOfFocusedControl() == RenameControlName)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    e.Use();
                    CommitRename();
                    return;
                }

                if (e.keyCode == KeyCode.Escape)
                {
                    e.Use();
                    CancelRename();
                    return;
                }
            }

            GUI.SetNextControlName(RenameControlName);
            _renameText = EditorGUI.TextField(r, _renameText);
            if (_renameFocusPending)
            {
                EditorGUI.FocusTextInControl(RenameControlName);
                if (e.type == EventType.Repaint)
                    _renameFocusPending = false;
            }
            else if (e.type == EventType.Repaint && GUI.GetNameOfFocusedControl() != RenameControlName)
            {
                // 他の場所をクリックしてフォーカスが外れたら確定する（Unity 標準の名前変更と同じ）
                EditorApplication.delayCall += CommitRename;
            }
        }

        // ---- ドラッグのプレビュー ----

        /// <summary>移動先に空ける隙間の行番号（フォルダへ入れる場合は隙間なし）。</summary>
        private int GetDropGapIndex()
        {
            if (_dropAtRootEnd)
                return _visibleRows.Count;
            if (_dropTarget == null || _dropPosition == DropPosition.Into)
                return -1;
            var index = _visibleRows.FindIndex(n => SameNode(n, _dropTarget));
            if (index < 0)
                return -1;
            if (_dropPosition == DropPosition.Before)
                return index;
            var end = index + 1;
            while (end < _visibleRows.Count && IsDescendant(_visibleRows[end], _dropTarget))
                end++;
            return end;
        }

        private void DrawDragGhost(Rect row)
        {
            if (Event.current.type != EventType.Repaint || _dragCandidate == null)
                return;
            var depth = !_dropAtRootEnd && _dropTarget != null ? Mathf.Max(0, _dropTarget.Depth) : 0;
            var x = row.x + 4f + depth * Indent;
            EditorGUI.DrawRect(new Rect(x, row.y + 1f, row.xMax - x - 2f, row.height - 2f), DropColor(0.18f));
            EditorGUI.DrawRect(new Rect(x, row.y + 1f, 2f, row.height - 2f), DropColor(1f));
            var prev = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, 0.75f);
            var labelX = x + 6f;
            var dragCount = GetDragSources().Count;
            if (dragCount <= 1 && _dragCandidate.IsFolder)
            {
                GUI.DrawTexture(new Rect(labelX, row.y + 2f, 16f, 16f), _folderIcon.image, ScaleMode.ScaleToFit);
                labelX += 18f;
            }

            var ghostLabel = dragCount > 1 ? $"{dragCount} 項目" : _dragCandidate.Name;
            EditorStyles.label.Draw(new Rect(labelX, row.y + 1f, row.xMax - labelX, row.height - 2f), ghostLabel, false, false, false, false);
            GUI.color = prev;
        }

        private void DrawDropIndicator(Rect row, float x)
        {
            var color = DropColor(1f);
            switch (_dropPosition)
            {
                case DropPosition.Before:
                    EditorGUI.DrawRect(new Rect(x, row.y - 1f, row.xMax - x, 2f), color);
                    break;
                case DropPosition.After:
                    EditorGUI.DrawRect(new Rect(x, row.yMax - 1f, row.xMax - x, 2f), color);
                    break;
                case DropPosition.Into:
                    EditorGUI.DrawRect(new Rect(row.x, row.y, row.width, 1f), color);
                    EditorGUI.DrawRect(new Rect(row.x, row.yMax - 1f, row.width, 1f), color);
                    EditorGUI.DrawRect(new Rect(row.x, row.y, 1f, row.height), color);
                    EditorGUI.DrawRect(new Rect(row.xMax - 1f, row.y, 1f, row.height), color);
                    break;
            }
        }

        // ---- 色（個人設定） ----

        private void UpdateColorKeyPrefixes()
        {
            if (_colorKeyController == _controller && _colorKeyPrefixParam != null)
                return;
            _colorKeyController = _controller;
            var probeP = AnimatorPersonalSettings.GetParameterKey(_controller, "x");
            var probeF = AnimatorPersonalSettings.GetFolderKey(_controller, "x");
            _colorKeyPrefixParam = probeP?.Substring(0, probeP.Length - 1);
            _colorKeyPrefixFolder = probeF?.Substring(0, probeF.Length - 1);
        }

        private string ParamColorKey(string name) => _colorKeyPrefixParam != null ? _colorKeyPrefixParam + name : null;
        private string FolderColorKey(string path) => _colorKeyPrefixFolder != null ? _colorKeyPrefixFolder + path : null;

        /// <summary>自身の色、無ければ最も近い親フォルダの色。</summary>
        private bool TryGetEffectiveColor(string path, bool isFolder, out Color color)
        {
            if (AnimatorPersonalSettings.TryGetColor(isFolder ? FolderColorKey(path) : ParamColorKey(path), out color))
                return true;
            for (var f = GetFolderPath(path); f.Length > 0; f = GetFolderPath(f))
            {
                if (AnimatorPersonalSettings.TryGetColor(FolderColorKey(f), out color))
                    return true;
            }

            return false;
        }

        /// <summary>選択中の項目すべてに同じ色を付けるピッカーを開く。</summary>
        private void OpenColorPicker(Vector2 screenPosition)
        {
            var targets = GetSelectedEntries();
            if (targets.Count == 0)
                return;
            UpdateColorKeyPrefixes();
            Color? current = TryGetEffectiveColor(targets[0].path, targets[0].isFolder, out var c) ? c : (Color?)null;
            AnimatorColorPickerWindow.Show(screenPosition, current, picked =>
            {
                AnimatorPersonalSettings.BeginUndoScope("Change Animator Parameter Color");
                // フォルダを先に処理し、配下の個別色を外してフォルダ全体をそろえてから、選択されている個別項目へ色を付け直す
                foreach (var (path, _) in targets.Where(t => t.isFolder))
                {
                    AnimatorPersonalSettings.ClearColorsWithPrefix(ParamColorKey(path + "/"));
                    AnimatorPersonalSettings.ClearColorsWithPrefix(FolderColorKey(path + "/"));
                    AnimatorPersonalSettings.SetColor(FolderColorKey(path), picked);
                }

                foreach (var (path, _) in targets.Where(t => !t.isFolder))
                    AnimatorPersonalSettings.SetColor(ParamColorKey(path), picked);

                AnimatorPersonalSettings.EndUndoScope();
                AnimatorGraphAccess.RepaintTool();
            });
        }

        private void RemapFolderColorKeys(string oldPath, string newPath)
        {
            foreach (var (prefixOf, isFolderKey) in new (Func<string, string>, bool)[] { (FolderColorKey, true), (ParamColorKey, false) })
            {
                var oldKey = prefixOf(oldPath);
                var newKey = prefixOf(newPath);
                if (oldKey == null || newKey == null)
                    continue;
                if (isFolderKey)
                    AnimatorPersonalSettings.RenameColorKey(oldKey, newKey);
                AnimatorPersonalSettings.RenameColorKeysWithPrefix(oldKey + "/", newKey + "/");
            }
        }

        private static Texture2D GradientTexture
        {
            get
            {
                if (_gradientTexture != null)
                    return _gradientTexture;
                const int width = 64;
                _gradientTexture = new Texture2D(width, 1, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                for (var x = 0; x < width; x++)
                    _gradientTexture.SetPixel(x, 0, new Color(1f, 1f, 1f, 1f - x / (width - 1f)));
                _gradientTexture.Apply();
                return _gradientTexture;
            }
        }

        /// <summary>ラベル色の彩度を 50%・明るさを 35% にした色で、行の左端から 60% の位置へ向かって透明になるグラデーションを描く。</summary>
        private static void DrawColorGradient(Rect row, Color color)
        {
            Color.RGBToHSV(color, out var h, out var s, out var v);
            var tone = Color.HSVToRGB(h, s * GradientSaturation, v * GradientBrightness);
            var prev = GUI.color;
            GUI.color = new Color(tone.r, tone.g, tone.b, 1f);
            GUI.DrawTexture(new Rect(row.x, row.y, row.width * GradientWidthRatio, row.height), GradientTexture, ScaleMode.StretchToFill, true);
            GUI.color = prev;
        }

        private static void EnsureStyles()
        {
            if (_countStyle != null)
                return;
            // パラメーター名は選択・フォーカス時も通常時と同じ文字色のままにする（Unity 標準の focused/onFocused は青系になるため全状態を上書き）
            _nameStyle = WithTextColor(new GUIStyle(EditorStyles.label), EditorStyles.label.normal.textColor);
            _unusedNameStyle = WithTextColor(new GUIStyle(_nameStyle), UnusedParamTextColor);
            _countStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleLeft };
            _countStyle.normal.textColor = new Color(0.6f, 0.6f, 0.6f, 1f);
            _folderIcon = FolderIcon;
            _triggerStyle = new GUIStyle("Radio");
        }

        private static GUIStyle WithTextColor(GUIStyle style, Color color)
        {
            foreach (var s in new[] { style.normal, style.onNormal, style.hover, style.onHover, style.active, style.onActive, style.focused, style.onFocused })
                s.textColor = color;
            return style;
        }
    }
}
