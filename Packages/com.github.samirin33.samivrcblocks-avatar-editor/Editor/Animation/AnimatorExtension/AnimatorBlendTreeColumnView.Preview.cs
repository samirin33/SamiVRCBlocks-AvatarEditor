using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>パラメーターのプレビュー（再生中の値との同期、重みの計算、スライダー）。</summary>
    internal static partial class AnimatorBlendTreeColumnView
    {
        private static readonly List<string> FloatParams = new List<string>();
        private static readonly Dictionary<string, AnimatorControllerParameterType> ParamTypes = new Dictionary<string, AnimatorControllerParameterType>();
        private static readonly Dictionary<string, float> ParamDefaults = new Dictionary<string, float>();
        private static readonly Dictionary<string, float> ParamValues = new Dictionary<string, float>();
        private static readonly Dictionary<int, float[]> LocalWeights = new Dictionary<int, float[]>();
        private static readonly Dictionary<int, float[]> TotalWeights = new Dictionary<int, float[]>();
        private static readonly Dictionary<int, float> IncomingWeights = new Dictionary<int, float>();
        private static AnimatorController _paramController;

        private static void PrepareParameters()
        {
            FloatParams.Clear();
            ParamTypes.Clear();
            ParamDefaults.Clear();
            var controller = AnimatorGraphAccess.ActiveController;
            if (controller != _paramController)
            {
                _paramController = controller;
                ParamValues.Clear();
            }

            if (controller == null)
                return;
            foreach (var p in controller.parameters)
            {
                if (p == null || string.IsNullOrEmpty(p.name))
                    continue;
                ParamTypes[p.name] = p.type;
                switch (p.type)
                {
                    case AnimatorControllerParameterType.Float:
                        FloatParams.Add(p.name);
                        ParamDefaults[p.name] = p.defaultFloat;
                        break;
                    case AnimatorControllerParameterType.Int:
                        ParamDefaults[p.name] = p.defaultInt;
                        break;
                    case AnimatorControllerParameterType.Bool:
                        ParamDefaults[p.name] = p.defaultBool ? 1f : 0f;
                        break;
                }
            }
        }

        private static AnimatorControllerParameterType? ResolveParamType(string name) =>
            name != null && ParamTypes.TryGetValue(name, out var t) ? t : (AnimatorControllerParameterType?)null;

        private static float GetParamValue(string name)
        {
            if (string.IsNullOrEmpty(name))
                return 0f;
            if (LiveValues.TryGetValue(name, out var live))
                return live;
            if (ParamValues.TryGetValue(name, out var v))
                return v;
            return ParamDefaults.TryGetValue(name, out var d) ? d : 0f;
        }

        private static void SetParamValue(string name, float value)
        {
            if (!TryWriteLive(name, value))
                ParamValues[name] = value;
            RepaintOverlay();
        }

        /// <summary>Animator の初期値へ戻す（プレビュー値を捨てる）。再生中は実際の Animator の値を初期値に戻す。</summary>
        private static void ResetParamValue(string name)
        {
            if (HasLive && ParamDefaults.TryGetValue(name, out var def) && TryWriteLive(name, def))
            {
                RepaintOverlay();
                return;
            }

            if (ParamValues.Remove(name))
                RepaintOverlay();
        }

        // ---- 再生中のパラメーターとの同期 ----

        private static Animator _liveAnimator;
        private static Component _liveRuntime;
        private static readonly Dictionary<string, AnimatorControllerParameterType> LiveTypes = new Dictionary<string, AnimatorControllerParameterType>();
        private static readonly Dictionary<string, float> LiveValues = new Dictionary<string, float>();

        // Av3Emulator（Lyuma）は Animator ではなく PlayableGraph で動かすため Animator.GetFloat では値が取れない。
        // 代わりにエミュレーター側が持つ Floats / Ints / Bools（名前と値の一覧）を読む。アセンブリには依存せずリフレクションで触る。
        private static readonly Type LyumaRuntimeType = AccessTools.TypeByName("Lyuma.Av3Emulator.Runtime.LyumaAv3Runtime");
        private static readonly Dictionary<Type, FieldInfo[]> LyumaItemFields = new Dictionary<Type, FieldInfo[]>();
        private static Component _lyumaCache;

        private static bool HasLive => _liveAnimator != null || _liveRuntime != null;

        /// <summary>再生中のパラメーターの出所（プレビュー中の Animator か Av3Emulator）を決め、現在値を控える。なければ何もしない。</summary>
        private static void RefreshLive()
        {
            _liveAnimator = null;
            _liveRuntime = null;
            LiveTypes.Clear();
            LiveValues.Clear();
            if (!Application.isPlaying)
                return;

            var animator = AnimatorGraphAccess.PreviewAnimator;
            if (animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null && animator.isInitialized)
            {
                _liveAnimator = animator;
                foreach (var p in animator.parameters)
                {
                    LiveTypes[p.name] = p.type;
                    switch (p.type)
                    {
                        case AnimatorControllerParameterType.Float: LiveValues[p.name] = animator.GetFloat(p.name); break;
                        case AnimatorControllerParameterType.Int: LiveValues[p.name] = animator.GetInteger(p.name); break;
                        case AnimatorControllerParameterType.Bool: LiveValues[p.name] = animator.GetBool(p.name) ? 1f : 0f; break;
                    }
                }

                return;
            }

            var runtime = FindLyumaRuntime();
            if (runtime == null)
                return;
            _liveRuntime = runtime;
            ReadLyumaList(runtime, "Floats", AnimatorControllerParameterType.Float);
            ReadLyumaList(runtime, "Ints", AnimatorControllerParameterType.Int);
            ReadLyumaList(runtime, "Bools", AnimatorControllerParameterType.Bool);
        }

        /// <summary>選択中のオブジェクトの Av3Emulator ランタイム。なければ最初に見つかった本体（クローンは除く）。</summary>
        private static Component FindLyumaRuntime()
        {
            if (LyumaRuntimeType == null)
                return null;
            var selected = Selection.activeGameObject != null ? Selection.activeGameObject.GetComponentInParent(LyumaRuntimeType) : null;
            if (selected != null)
                return _lyumaCache = selected;
            if (_lyumaCache != null && _lyumaCache.gameObject.activeInHierarchy)
                return _lyumaCache;

            _lyumaCache = null;
            foreach (var o in Object.FindObjectsOfType(LyumaRuntimeType))
            {
                var c = o as Component;
                if (c == null || !c.gameObject.activeInHierarchy)
                    continue;
                var n = c.gameObject.name;
                if (n.Contains("(ShadowClone)") || n.Contains("(MirrorReflection)"))
                    continue;
                _lyumaCache = c;
                break;
            }

            return _lyumaCache;
        }

        private static IList LyumaList(Component runtime, string field) =>
            runtime.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public)?.GetValue(runtime) as IList;

        /// <summary>Av3Emulator のパラメーター要素から name と value フィールドを取り出す。</summary>
        private static bool TryGetLyumaItem(object item, out string name, out FieldInfo valueField)
        {
            name = null;
            valueField = null;
            if (item == null)
                return false;
            var type = item.GetType();
            if (!LyumaItemFields.TryGetValue(type, out var f))
                LyumaItemFields[type] = f = new[] { type.GetField("name"), type.GetField("value") };
            if (f[0] == null || f[1] == null)
                return false;
            name = f[0].GetValue(item) as string;
            valueField = f[1];
            return true;
        }

        private static void ReadLyumaList(Component runtime, string field, AnimatorControllerParameterType type)
        {
            var list = LyumaList(runtime, field);
            if (list == null)
                return;
            foreach (var item in list)
            {
                if (!TryGetLyumaItem(item, out var n, out var valueField) || string.IsNullOrEmpty(n))
                    continue;
                float v;
                switch (valueField.GetValue(item))
                {
                    case float fv: v = fv; break;
                    case int iv: v = iv; break;
                    case bool bv: v = bv ? 1f : 0f; break;
                    default: continue;
                }

                LiveTypes[n] = type;
                LiveValues[n] = v;
            }
        }

        private static void WriteLyuma(Component runtime, string field, string name, object value)
        {
            var list = LyumaList(runtime, field);
            if (list == null)
                return;
            foreach (var item in list)
            {
                if (TryGetLyumaItem(item, out var n, out var valueField) && name.Equals(n))
                {
                    valueField.SetValue(item, value);
                    return;
                }
            }
        }

        /// <summary>再生中のパラメーターなら、その値を実際の Animator / Av3Emulator へ書く。</summary>
        private static bool TryWriteLive(string name, float value)
        {
            if (!HasLive || !LiveTypes.TryGetValue(name, out var type))
                return false;
            switch (type)
            {
                case AnimatorControllerParameterType.Float:
                    if (_liveAnimator != null) _liveAnimator.SetFloat(name, value);
                    else WriteLyuma(_liveRuntime, "Floats", name, value);
                    break;
                case AnimatorControllerParameterType.Int:
                    if (_liveAnimator != null) _liveAnimator.SetInteger(name, Mathf.RoundToInt(value));
                    else WriteLyuma(_liveRuntime, "Ints", name, Mathf.RoundToInt(value));
                    break;
                case AnimatorControllerParameterType.Bool:
                    if (_liveAnimator != null) _liveAnimator.SetBool(name, value > 0.5f);
                    else WriteLyuma(_liveRuntime, "Bools", name, value > 0.5f);
                    break;
                default:
                    return false;
            }

            LiveValues[name] = value;
            return true;
        }

        // ---- 重みの計算 ----

        private static void ComputeWeights(BlendTree root)
        {
            LocalWeights.Clear();
            TotalWeights.Clear();
            IncomingWeights.Clear();
            TreePath.Clear();
            WalkWeights(root, 1f, 0);
            TreePath.Clear();
        }

        private static void WalkWeights(BlendTree tree, float incoming, int depth)
        {
            var id = tree.GetInstanceID();
            if (depth > MaxDepth || TreePath.Contains(id))
                return;

            TreePath.Add(id);
            var kids = GetKids(tree);
            var local = CalcLocalWeights(tree, kids);
            var contribution = new float[kids.Length];
            for (var i = 0; i < contribution.Length; i++)
                contribution[i] = local[i] * incoming;
            LocalWeights[id] = local;
            // 複数の親から参照される（リンクされた）BlendTree は、参照元ごとの寄与を足し合わせる
            var total = contribution;
            if (TotalWeights.TryGetValue(id, out var before) && before.Length == contribution.Length)
            {
                total = new float[contribution.Length];
                for (var i = 0; i < total.Length; i++)
                    total[i] = before[i] + contribution[i];
            }

            TotalWeights[id] = total;
            IncomingWeights[id] = IncomingWeights.TryGetValue(id, out var beforeIncoming) ? beforeIncoming + incoming : incoming;

            for (var i = 0; i < kids.Length; i++)
            {
                if (kids[i].motion is BlendTree sub)
                    WalkWeights(sub, contribution[i], depth + 1);
            }

            TreePath.RemoveAt(TreePath.Count - 1);
        }

        private static float[] CalcLocalWeights(BlendTree tree, ChildMotion[] kids)
        {
            var w = new float[kids.Length];
            if (kids.Length == 0)
                return w;
            switch (tree.blendType)
            {
                case BlendTreeType.Simple1D:
                    Calc1D(w, kids, GetParamValue(tree.blendParameter));
                    break;
                case BlendTreeType.Direct:
                    CalcDirect(w, tree, kids);
                    break;
                default:
                    var p = new Vector2(GetParamValue(tree.blendParameter), GetParamValue(tree.blendParameterY));
                    if (tree.blendType == BlendTreeType.SimpleDirectional2D)
                        CalcSimpleDirectional(w, kids, p);
                    else if (tree.blendType == BlendTreeType.FreeformDirectional2D)
                        CalcFreeformDirectional(w, kids, p);
                    else
                        CalcFreeformCartesian(w, kids, p);
                    break;
            }

            return w;
        }

        private static void Calc1D(float[] w, ChildMotion[] kids, float v)
        {
            var n = kids.Length;
            if (n == 1)
            {
                w[0] = 1f;
                return;
            }

            var order = Enumerable.Range(0, n).OrderBy(i => kids[i].threshold).ToArray();
            if (v <= kids[order[0]].threshold)
            {
                w[order[0]] = 1f;
                return;
            }

            if (v >= kids[order[n - 1]].threshold)
            {
                w[order[n - 1]] = 1f;
                return;
            }

            for (var k = 0; k < n - 1; k++)
            {
                var a = order[k];
                var b = order[k + 1];
                var ta = kids[a].threshold;
                var tb = kids[b].threshold;
                if (v < ta || v > tb)
                    continue;
                var span = tb - ta;
                var t = span > 1e-6f ? (v - ta) / span : 1f;
                w[a] = 1f - t;
                w[b] = t;
                return;
            }
        }

        private static void CalcDirect(float[] w, BlendTree tree, ChildMotion[] kids)
        {
            var sum = 0f;
            for (var i = 0; i < kids.Length; i++)
            {
                w[i] = GetParamValue(kids[i].directBlendParameter);
                sum += w[i];
            }

            if (sum > 0f && IsNormalized(tree))
            {
                for (var i = 0; i < w.Length; i++)
                    w[i] /= sum;
            }
        }

        private static bool IsNormalized(BlendTree tree)
        {
            using (var so = new SerializedObject(tree))
            {
                var p = so.FindProperty("m_NormalizedBlendValues");
                return p != null && p.propertyType == SerializedPropertyType.Boolean && p.boolValue;
            }
        }

        private static void NormalizeWeights(float[] w)
        {
            var sum = 0f;
            foreach (var v in w)
                sum += v;
            if (sum <= 1e-6f)
                return;
            for (var i = 0; i < w.Length; i++)
                w[i] /= sum;
        }

        private static void CalcFreeformCartesian(float[] w, ChildMotion[] kids, Vector2 p)
        {
            for (var i = 0; i < kids.Length; i++)
            {
                var pi = kids[i].position;
                var min = 1f;
                for (var j = 0; j < kids.Length; j++)
                {
                    if (j == i)
                        continue;
                    var d = kids[j].position - pi;
                    var l2 = d.sqrMagnitude;
                    if (l2 < 1e-8f)
                        continue;
                    min = Mathf.Min(min, Mathf.Max(0f, 1f - Vector2.Dot(p - pi, d) / l2));
                }

                w[i] = min;
            }

            NormalizeWeights(w);
        }

        private static float SignedAngleRad(Vector2 a, Vector2 b) =>
            a.sqrMagnitude < 1e-8f || b.sqrMagnitude < 1e-8f ? 0f : Vector2.SignedAngle(a, b) * Mathf.Deg2Rad;

        private static void CalcFreeformDirectional(float[] w, ChildMotion[] kids, Vector2 p)
        {
            var lenP = p.magnitude;
            for (var i = 0; i < kids.Length; i++)
            {
                var pi = kids[i].position;
                var lenI = pi.magnitude;
                var min = 1f;
                for (var j = 0; j < kids.Length; j++)
                {
                    if (j == i)
                        continue;
                    var pj = kids[j].position;
                    var lenJ = pj.magnitude;
                    var avg = (lenI + lenJ) * 0.5f;
                    var ij = new Vector2(avg > 1e-6f ? (lenJ - lenI) / avg : 0f, SignedAngleRad(pi, pj));
                    var ip = new Vector2(avg > 1e-6f ? (lenP - lenI) / avg : 0f, SignedAngleRad(pi, p));
                    var l2 = ij.sqrMagnitude;
                    if (l2 < 1e-8f)
                        continue;
                    min = Mathf.Min(min, Mathf.Max(0f, 1f - Vector2.Dot(ip, ij) / l2));
                }

                w[i] = min;
            }

            NormalizeWeights(w);
        }

        private static float AngleOf(Vector2 v) => Mathf.Atan2(v.y, v.x);

        private static void CalcSimpleDirectional(float[] w, ChildMotion[] kids, Vector2 p)
        {
            var center = -1;
            var others = new List<int>();
            for (var i = 0; i < kids.Length; i++)
            {
                if (center < 0 && kids[i].position.sqrMagnitude < 1e-8f)
                    center = i;
                else
                    others.Add(i);
            }

            if (others.Count == 0)
            {
                if (center >= 0)
                    w[center] = 1f;
                return;
            }

            if (p.sqrMagnitude < 1e-8f)
            {
                if (center >= 0)
                    w[center] = 1f;
                else
                    foreach (var o in others)
                        w[o] = 1f / others.Count;
                return;
            }

            if (others.Count == 1)
            {
                var d = kids[others[0]].position;
                var t = Mathf.Clamp01(Vector2.Dot(p, d) / d.sqrMagnitude);
                w[others[0]] = center >= 0 ? t : 1f;
                if (center >= 0)
                    w[center] = 1f - t;
                return;
            }

            others.Sort((a, b) => AngleOf(kids[a].position).CompareTo(AngleOf(kids[b].position)));
            var ap = AngleOf(p);
            var ia = others[0];
            var ib = others[0];
            var m = others.Count;
            const float TwoPi = Mathf.PI * 2f;
            for (var k = 0; k < m; k++)
            {
                var a = others[k];
                var b = others[(k + 1) % m];
                var a0 = AngleOf(kids[a].position);
                var a1 = AngleOf(kids[b].position);
                if (k == m - 1)
                    a1 += TwoPi;
                var x = ap < a0 ? ap + TwoPi : ap;
                if (x < a0 || x > a1)
                    continue;
                ia = a;
                ib = b;
                break;
            }

            var pa = kids[ia].position;
            var pb = kids[ib].position;
            var det = pa.x * pb.y - pa.y * pb.x;
            if (Mathf.Abs(det) < 1e-8f)
            {
                w[ia] = 0.5f;
                w[ib] = 0.5f;
                return;
            }

            var u = Mathf.Max(0f, (p.x * pb.y - p.y * pb.x) / det);
            var v = Mathf.Max(0f, (pa.x * p.y - pa.y * p.x) / det);
            w[ia] = u;
            w[ib] = v;
            if (center >= 0)
                w[center] = Mathf.Max(0f, 1f - u - v);
            NormalizeWeights(w);
        }

        private static float WeightOf(Dictionary<int, float[]> source, int treeId, int index) =>
            source.TryGetValue(treeId, out var arr) && index >= 0 && index < arr.Length ? arr[index] : 0f;

        // ---- プレビュー用スライダー ----

        private const string SliderTooltip = "ドラッグで値を変更 / 右クリックで Animator の初期値に戻す";

        private static float WeightAt(float[] weights, int i) => weights != null && i < weights.Length ? weights[i] : 0f;

        /// <summary>子の目盛り / 点の色。重みがあれば重みの色、なければ薄い白。</summary>
        private static Color MarkerColor(float weight, float dim)
        {
            var col = weight > 0.0005f ? HeatColor(weight) : new Color(1f, 1f, 1f, 0.45f);
            col.a *= dim;
            return col;
        }

        /// <summary>スライダー共通の入力。左ドラッグで <paramref name="set"/>、右クリックで <paramref name="reset"/>。このコントロールから見たイベントの種類を返す。</summary>
        private static EventType HandleSliderInput(Rect r, bool enabled, Action set, Action reset)
        {
            var id = GUIUtility.GetControlID(FocusType.Passive);
            var e = Event.current;
            var type = e.GetTypeForControl(id);
            switch (type)
            {
                case EventType.MouseDown:
                    if (enabled && r.Contains(e.mousePosition))
                    {
                        if (e.button == 0)
                        {
                            GUIUtility.hotControl = id;
                            set();
                        }
                        else if (e.button == 1)
                        {
                            reset();
                        }

                        e.Use();
                    }

                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        set();
                        e.Use();
                    }

                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        e.Use();
                    }

                    break;
            }

            return type;
        }

        private static void SliderTooltipLabel(Rect r, bool enabled) =>
            GUI.Label(r, new GUIContent(string.Empty, enabled ? SliderTooltip : "パラメーターが未設定です"));

        /// <summary>
        /// パラメーターのプレビュー値を操作する横スライダー。<paramref name="kids"/> を渡すと、各子のしきい値の位置に目盛り（重みに応じた色）を描く。
        /// 右クリックでコントローラーの既定値に戻す。
        /// </summary>
        private static void DrawValueSlider(Rect r, string param, float min, float max, ChildMotion[] kids, float[] weights, bool showValue)
        {
            var e = Event.current;
            var enabled = !string.IsNullOrEmpty(param);
            if (max - min < 1e-4f)
                max = min + 1f;
            var labelW = showValue ? 34f : 0f;
            var track = new Rect(r.x + 4f, r.y, Mathf.Max(8f, r.width - labelW - 8f), r.height);
            float FromMouse() => Mathf.Lerp(min, max, Mathf.InverseLerp(track.x, track.xMax, e.mousePosition.x));

            if (HandleSliderInput(r, enabled, () => SetParamValue(param, FromMouse()), () => ResetParamValue(param)) == EventType.Repaint)
            {
                var cy = r.y + r.height * 0.5f;
                var dim = enabled ? 1f : 0.4f;
                EditorGUI.DrawRect(new Rect(track.x, cy - 1f, track.width, 2f), new Color(1f, 1f, 1f, 0.22f * dim));
                if (kids != null)
                {
                    for (var i = 0; i < kids.Length; i++)
                    {
                        var x = track.x + Mathf.InverseLerp(min, max, kids[i].threshold) * track.width;
                        EditorGUI.DrawRect(new Rect(x - 1f, r.y + 3f, 2f, r.height - 6f), MarkerColor(WeightAt(weights, i), dim));
                    }
                }

                if (enabled)
                {
                    var kx = track.x + Mathf.InverseLerp(min, max, GetParamValue(param)) * track.width;
                    EditorGUI.DrawRect(new Rect(kx - 3f, r.y + 2f, 6f, r.height - 4f), Color.white);
                }
            }

            if (showValue)
                GUI.Label(new Rect(track.xMax + 4f, r.y, labelW, r.height), enabled ? GetParamValue(param).ToString("0.00") : "–", _miniLabel);
            SliderTooltipLabel(r, enabled);
        }

        /// <summary>2D の BlendTree 用の 2 次元スライダー。子の Position を点で描き（重みに応じた色と大きさ）、現在値を十字で示す。</summary>
        private static void DrawPad2D(Rect r, BlendTree tree, ChildMotion[] kids, float[] weights)
        {
            var e = Event.current;
            var px = tree.blendParameter;
            var py = tree.blendParameterY;
            var enabledX = !string.IsNullOrEmpty(px);
            var enabledY = !string.IsNullOrEmpty(py);
            var enabled = enabledX || enabledY;

            var minX = 0f;
            var maxX = 1f;
            var minY = 0f;
            var maxY = 1f;
            if (kids.Length > 0)
            {
                minX = kids.Min(k => k.position.x);
                maxX = kids.Max(k => k.position.x);
                minY = kids.Min(k => k.position.y);
                maxY = kids.Max(k => k.position.y);
            }

            // 端の点が枠に貼りつかないよう少し余白を取る
            var padX = Mathf.Max(0.1f, (maxX - minX) * 0.1f);
            var padY = Mathf.Max(0.1f, (maxY - minY) * 0.1f);
            minX -= padX;
            maxX += padX;
            minY -= padY;
            maxY += padY;

            Vector2 ToPad(float x, float y) => new Vector2(
                r.x + Mathf.InverseLerp(minX, maxX, x) * r.width,
                r.yMax - Mathf.InverseLerp(minY, maxY, y) * r.height);

            void Set()
            {
                if (enabledX)
                    SetParamValue(px, Mathf.Lerp(minX, maxX, Mathf.InverseLerp(r.x, r.xMax, e.mousePosition.x)));
                if (enabledY)
                    SetParamValue(py, Mathf.Lerp(minY, maxY, Mathf.InverseLerp(r.yMax, r.y, e.mousePosition.y)));
            }

            void Reset()
            {
                if (enabledX)
                    ResetParamValue(px);
                if (enabledY)
                    ResetParamValue(py);
            }

            if (HandleSliderInput(r, enabled, Set, Reset) == EventType.Repaint)
            {
                var dim = enabled ? 1f : 0.4f;
                EditorGUI.DrawRect(r, new Color(0f, 0f, 0f, 0.35f));
                var line = new Color(1f, 1f, 1f, 0.12f);
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), line);
                EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), line);
                EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), line);
                EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), line);
                var origin = ToPad(0f, 0f);
                if (minX < 0f && maxX > 0f)
                    EditorGUI.DrawRect(new Rect(origin.x, r.y, 1f, r.height), line);
                if (minY < 0f && maxY > 0f)
                    EditorGUI.DrawRect(new Rect(r.x, origin.y, r.width, 1f), line);

                for (var i = 0; i < kids.Length; i++)
                {
                    var kp = ToPad(kids[i].position.x, kids[i].position.y);
                    var w = WeightAt(weights, i);
                    var size = 4f + Mathf.Clamp01(w) * 5f;
                    EditorGUI.DrawRect(new Rect(kp.x - size * 0.5f, kp.y - size * 0.5f, size, size), MarkerColor(w, dim));
                }

                if (enabled)
                {
                    var cur = ToPad(GetParamValue(px), GetParamValue(py));
                    var cross = new Color(1f, 1f, 1f, 0.8f);
                    EditorGUI.DrawRect(new Rect(cur.x, r.y, 1f, r.height), cross);
                    EditorGUI.DrawRect(new Rect(r.x, cur.y, r.width, 1f), cross);
                    EditorGUI.DrawRect(new Rect(cur.x - 2.5f, cur.y - 2.5f, 5f, 5f), Color.white);
                }
            }

            SliderTooltipLabel(r, enabled);
        }
    }
}
