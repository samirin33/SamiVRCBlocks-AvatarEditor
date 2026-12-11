using System;
using UnityEngine;
using UnityEditor;
using UnityEditor.Animations;

/// <summary>
/// Animator のステートにアタッチされた StateMachineBehaviour を右クリックメニューから
/// コピー・新規ペースト・値のペーストできるようにするエディタ拡張。
/// </summary>
public static class AnimatorBehivaourCopy
{
    private const string EditorPrefsKeyJson = "SamirinEditorTools.AnimatorBehaviourCopy.Json";
    private const string EditorPrefsKeyType = "SamirinEditorTools.AnimatorBehaviourCopy.Type";

    /// <summary>コピーされた Behaviour の JSON（EditorPrefs に保存し、セッションをまたいで使用可能）</summary>
    private static string CopiedJson
    {
        get => EditorPrefs.GetString(EditorPrefsKeyJson, "");
        set => EditorPrefs.SetString(EditorPrefsKeyJson, value ?? "");
    }

    /// <summary>コピーされた Behaviour の型のアセンブリ修飾名</summary>
    private static string CopiedTypeName
    {
        get => EditorPrefs.GetString(EditorPrefsKeyType, "");
        set => EditorPrefs.SetString(EditorPrefsKeyType, value ?? "");
    }

    public static bool HasCopiedBehaviour => !string.IsNullOrEmpty(CopiedTypeName) && !string.IsNullOrEmpty(CopiedJson);

    public static string GetCopiedTypeName() => CopiedTypeName;

    public static bool IsCopiedTypeMatch(Type behaviourType)
    {
        if (behaviourType == null || string.IsNullOrEmpty(CopiedTypeName)) return false;
        return behaviourType.AssemblyQualifiedName == CopiedTypeName;
    }

    public static void Copy(StateMachineBehaviour behaviour)
    {
        if (behaviour == null) return;
        try
        {
            CopiedTypeName = behaviour.GetType().AssemblyQualifiedName;
            CopiedJson = EditorJsonUtility.ToJson(behaviour);
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
    }

    /// <summary>ステートに、コピーした型の Behaviour を新規追加して値をペースト（型一致不要）</summary>
    public static void PasteAsNew(AnimatorState state, Type behaviourType = null)
    {
        if (state == null || !HasCopiedBehaviour) return;

        var type = behaviourType;
        if (type == null || !IsCopiedTypeMatch(type))
            type = Type.GetType(CopiedTypeName ?? "", false);

        if (type == null || !typeof(StateMachineBehaviour).IsAssignableFrom(type)) return;
        try
        {
            var newBehaviour = state.AddStateMachineBehaviour(type);
            EditorJsonUtility.FromJsonOverwrite(CopiedJson, newBehaviour);
            SetOwningControllerDirty(newBehaviour);
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
    }

    /// <summary>既存の Behaviour に値を上書きペースト</summary>
    public static void PasteValues(StateMachineBehaviour destination)
    {
        if (destination == null || !IsCopiedTypeMatch(destination.GetType())) return;
        try
        {
            Undo.RecordObject(destination, "Paste StateMachineBehaviour Values");
            EditorJsonUtility.FromJsonOverwrite(CopiedJson, destination);
            SetOwningControllerDirty(destination);
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
    }

    /// <summary>Behaviour が付いているステートに、コピーした型の Behaviour を新規ペーストする。</summary>
    internal static void PasteAsNewAtOwningState(StateMachineBehaviour behaviour)
    {
        var context = AnimatorController.FindStateMachineBehaviourContext(behaviour);
        if (context == null || context.Length == 0) return;
        if (!(context[0].animatorObject is AnimatorState state)) return;
        var type = Type.GetType(CopiedTypeName ?? "", false);
        if (type == null) return;
        var controller = context[0].animatorController;
        if (controller != null)
            Undo.RegisterCompleteObjectUndo(controller, "Paste StateMachineBehaviour As New");
        PasteAsNew(state, type);
    }

    private static void SetOwningControllerDirty(StateMachineBehaviour behaviour)
    {
        var context = AnimatorController.FindStateMachineBehaviourContext(behaviour);
        if (context != null && context.Length > 0 && context[0].animatorController != null)
            EditorUtility.SetDirty(context[0].animatorController);
    }

    #region CONTEXT メニュー（コンポーネント右クリック時・VRChat 等の派生型でも表示）

    // CONTEXT/StateMachineBehaviour は派生型（VRCAnimatorLayerControl 等）でも表示される。
    [MenuItem("CONTEXT/StateMachineBehaviour/Copy", false, 300)]
    private static void ContextCopy(MenuCommand command)
    {
        if (command.context is StateMachineBehaviour b) Copy(b);
    }

    [MenuItem("CONTEXT/StateMachineBehaviour/Copy", true)]
    private static bool ContextCopyValidate(MenuCommand command) => command.context is StateMachineBehaviour;

    [MenuItem("CONTEXT/StateMachineBehaviour/Paste as New", false, 301)]
    private static void ContextPasteAsNew(MenuCommand command)
    {
        if (command.context is StateMachineBehaviour b) PasteAsNewAtOwningState(b);
    }

    [MenuItem("CONTEXT/StateMachineBehaviour/Paste as New", true)]
    private static bool ContextPasteAsNewValidate(MenuCommand command) =>
        command.context is StateMachineBehaviour && HasCopiedBehaviour;

    [MenuItem("CONTEXT/StateMachineBehaviour/Paste Values", false, 302)]
    private static void ContextPasteValues(MenuCommand command)
    {
        if (command.context is StateMachineBehaviour b) PasteValues(b);
    }

    [MenuItem("CONTEXT/StateMachineBehaviour/Paste Values", true)]
    private static bool ContextPasteValuesValidate(MenuCommand command) =>
        command.context is StateMachineBehaviour b && HasCopiedBehaviour && IsCopiedTypeMatch(b.GetType());

    #endregion
}

[CustomEditor(typeof(StateMachineBehaviour), true)]
internal sealed class StateMachineBehaviourCopyPasteEditor : Editor
{
    public override void OnInspectorGUI()
    {
        // 右クリック判定用に、描画開始位置から最後のコントロールまでをこの Behaviour の領域とみなす
        var startRect = GUILayoutUtility.GetRect(0, 0);

        DrawDefaultInspector();

        if (Event.current.type != EventType.ContextClick)
            return;

        var endRect = GUILayoutUtility.GetLastRect();
        var fullRect = new Rect(startRect.x, startRect.y, Mathf.Max(startRect.width, endRect.width), Mathf.Max(0, endRect.yMax - startRect.y));
        if (fullRect.height < 1f)
            fullRect = endRect;
        if (fullRect.Contains(Event.current.mousePosition))
        {
            Event.current.Use();
            ShowContextMenu(target as StateMachineBehaviour);
        }
    }

    private static void ShowContextMenu(StateMachineBehaviour behaviour)
    {
        if (behaviour == null) return;

        var menu = new GenericMenu();
        menu.AddItem(new GUIContent("Copy"), false, () => AnimatorBehivaourCopy.Copy(behaviour));

        var hasCopy = AnimatorBehivaourCopy.HasCopiedBehaviour;
        if (hasCopy)
            menu.AddItem(new GUIContent("Paste as New"), false, () => AnimatorBehivaourCopy.PasteAsNewAtOwningState(behaviour));
        else
            menu.AddDisabledItem(new GUIContent("Paste as New"));

        if (hasCopy && AnimatorBehivaourCopy.IsCopiedTypeMatch(behaviour.GetType()))
            menu.AddItem(new GUIContent("Paste Values"), false, () => AnimatorBehivaourCopy.PasteValues(behaviour));
        else
            menu.AddDisabledItem(new GUIContent("Paste Values"));

        menu.ShowAsContext();
    }
}
