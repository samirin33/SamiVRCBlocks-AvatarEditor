using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Graphs;
using UnityEngine;
using GraphNode = UnityEditor.Graphs.Node;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>Play モード中の再生位置（ノードのバー表示・ハイライト・自己遷移・再生中の遷移）。</summary>
    internal static partial class AnimatorGraphPatch
    {
        private static readonly Color LiveProgressColor = new Color(0.25f, 0.65f, 1f, 0.5f);
        private static readonly Color LiveNextProgressColor = new Color(1f, 0.65f, 0.25f, 0.4f);
        private static readonly Color LiveGlowColor = new Color(0.4f, 0.8f, 1f, 1f);
        private static readonly Color LiveNextGlowColor = new Color(1f, 0.7f, 0.25f, 1f);
        private static readonly Color LiveEdgeColor = new Color(1f, 0.7f, 0.25f, 1f);
        private static readonly Color LiveEdgeProgressColor = new Color(1f, 0.95f, 0.6f, 1f);
        private const double SelfLoopMinLinger = 0.8;
        private const double SelfLoopMaxLinger = 5.0;

        private static PropertyInfo _liveCurrentStateProp;
        private static PropertyInfo _liveNextStateProp;
        private static PropertyInfo _liveCurrentTimeProp;
        private static PropertyInfo _liveNextTimeProp;
        private static PropertyInfo _liveCurrentLoopProp;
        private static PropertyInfo _liveNextLoopProp;
        private static PropertyInfo _liveTransitionInfoProp;

        // 直近に読み取ったライブリンク情報
        private static AnimatorState _liveCurrent;
        private static AnimatorState _liveNext;
        private static float _liveCurrentProgress;
        private static float _liveNextProgress;
        private static float _liveCurrentRawTime;
        private static bool _liveTransitioning;
        private static float _liveTransitionProgress;
        private static bool _liveDirectEdgeExists;

        // 入場バウンス / 自己遷移ループの検出用
        private static string _prevLiveCurrentKey;
        private static string _prevLiveNextKey;
        private static float _prevLiveCurrentRawTime;
        private static bool _prevLiveSelfTransition;
        private static readonly Dictionary<string, double> SelfLoopUntil = new Dictionary<string, double>();
        private static readonly Dictionary<string, double> SelfLoopLastEvent = new Dictionary<string, double>();
        private static readonly Dictionary<string, double> SelfLoopLinger = new Dictionary<string, double>();
        private static FieldInfo _liveLinkInfoField;
        private static bool _liveLinkInfoResolved;
        private static object _liveLinkInfoDefault;
        private static object _savedLiveLinkInfo;
        private static object _savedLiveLinkHost;

        /// <summary>
        /// Play モード中、Unity 標準はステート内の細いシークバーを Clip 名の行に重ねて描く。
        /// 代わりにそのステートの現在値を取り出してノード全体をバー状に塗り、標準のバーは見えないよう
        /// このノードの描画の間だけライブリンク情報を空にする（<see cref="StateNodeUIFinalizer"/> で戻す）。
        /// </summary>
        private static void StateNodeUIPrefix(GraphNode __instance, UnityEditor.Graphs.GraphGUI __0)
        {
            _savedLiveLinkHost = null;
            _savedLiveLinkInfo = null;
            ArmSubStateDefaultContextMenu(__instance);
            HandleStateTitleClick(__instance, __0);
            if (!Application.isPlaying || __0 == null || !AnimatorGraphAccess.IsStateMachineGraphGUI(__0))
                return;
            var state = AnimatorGraphAccess.GetState(__instance);
            if (state == null)
                return;
            if (!ReadLiveInfo(__0, out var info))
                return;
            if (!ReferenceEquals(_liveCurrent, state) && !ReferenceEquals(_liveNext, state))
                return;

            if (Event.current.type == EventType.Repaint)
                DrawLiveNodeOverlay(state, LocalRect(__instance), Now);

            _savedLiveLinkHost = __0;
            _savedLiveLinkInfo = info;
            _liveLinkInfoField.SetValue(__0, _liveLinkInfoDefault);
        }

        private static Exception StateNodeUIFinalizer(Exception __exception)
        {
            if (_savedLiveLinkHost != null && _liveLinkInfoField != null)
                _liveLinkInfoField.SetValue(_savedLiveLinkHost, _savedLiveLinkInfo);
            _savedLiveLinkHost = null;
            _savedLiveLinkInfo = null;
            // ShowAsContext まで届かなかった ContextClick 用の残りフラグを捨てる
            _pendingSubStateDefaultMenuState = null;
            return __exception;
        }

        /// <summary>
        /// ライブリンク情報（再生中のステートと遷移）を読み取って <c>_live*</c> に保持する。
        /// Unity の <c>GraphGUI.m_LiveLinkInfo</c> は内部型の構造体なので、リフレクションで値を取り出す。
        /// </summary>
        private static bool ReadLiveInfo(UnityEditor.Graphs.GraphGUI gui, out object info)
        {
            info = null;
            if (!_liveLinkInfoResolved)
            {
                _liveLinkInfoResolved = true;
                _liveLinkInfoField = AccessTools.Field(AnimatorGraphAccess.SmGraphGUIType, "m_LiveLinkInfo");
                if (_liveLinkInfoField != null)
                {
                    _liveLinkInfoDefault = Activator.CreateInstance(_liveLinkInfoField.FieldType);
                    var t = _liveLinkInfoField.FieldType;
                    _liveCurrentStateProp = AccessTools.Property(t, "currentState");
                    _liveNextStateProp = AccessTools.Property(t, "nextState");
                    _liveCurrentTimeProp = AccessTools.Property(t, "currentStateNormalizedTime");
                    _liveNextTimeProp = AccessTools.Property(t, "nextStateNormalizedTime");
                    _liveCurrentLoopProp = AccessTools.Property(t, "currentStateLoopTime");
                    _liveNextLoopProp = AccessTools.Property(t, "nextStateLoopTime");
                    _liveTransitionInfoProp = AccessTools.Property(t, "transitionInfo");
                }
            }

            if (_liveLinkInfoField == null || gui == null || !AnimatorGraphAccess.IsStateMachineGraphGUI(gui))
                return false;
            info = _liveLinkInfoField.GetValue(gui);
            if (info == null)
                return false;

            _liveCurrent = _liveCurrentStateProp?.GetValue(info) as AnimatorState;
            _liveNext = _liveNextStateProp?.GetValue(info) as AnimatorState;
            var currentTime = _liveCurrentTimeProp?.GetValue(info) is float ct ? ct : 0f;
            var nextTime = _liveNextTimeProp?.GetValue(info) is float nt ? nt : 0f;
            var currentLoop = _liveCurrentLoopProp?.GetValue(info) is bool cl && cl;
            var nextLoop = _liveNextLoopProp?.GetValue(info) is bool nl && nl;
            _liveCurrentRawTime = currentTime;
            _liveCurrentProgress = currentLoop ? Mathf.Repeat(currentTime, 1f) : Mathf.Clamp01(currentTime);
            _liveNextProgress = nextLoop ? Mathf.Repeat(nextTime, 1f) : Mathf.Clamp01(nextTime);
            // 遷移中だけ nextState が入る
            _liveTransitioning = _liveCurrent != null && _liveNext != null;
            _liveTransitionProgress = _liveTransitioning && _liveTransitionInfoProp?.GetValue(info) is AnimatorTransitionInfo ti
                ? Mathf.Clamp01(ti.normalizedTime)
                : 0f;
            return true;
        }

        private static bool IsSelfLoopActive(string key, double now) =>
            key != null && SelfLoopUntil.TryGetValue(key, out var until) && now < until;

        /// <summary>
        /// 再生中のステートの上乗せ描画（ノード全体のバー状の塗り・ハイライト・自己遷移中の光の帯）。
        /// <paramref name="rect"/> はノード矩形（ウィンドウ内描画なら原点 0、グラフ座標で描くならノード位置）。
        /// </summary>
        private static void DrawLiveNodeOverlay(AnimatorState state, Rect rect, double now)
        {
            if (state == null)
                return;
            var isCurrent = ReferenceEquals(state, _liveCurrent);
            var isNext = !isCurrent && ReferenceEquals(state, _liveNext);
            if (!isCurrent && !isNext)
                return;

            var inner = new Rect(rect.x + 2f, rect.y + 2f, Mathf.Max(0f, rect.width - 4f), Mathf.Max(0f, rect.height - 4f));
            var progress = isCurrent ? _liveCurrentProgress : _liveNextProgress;
            var fill = inner;
            fill.width *= progress;
            if (fill.width >= 1f)
                GUI.DrawTexture(fill, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f,
                    isCurrent ? LiveProgressColor : LiveNextProgressColor, 0f, 4f);

            var selfLoop = IsSelfLoopActive(AnimatorPersonalSettings.GetObjectKey(state), now);
            var pulsing = isNext || _liveTransitioning || selfLoop;
            var alpha = pulsing ? 0.7f + 0.3f * Mathf.Sin((float)now * (selfLoop ? 9f : 6f)) : 0.75f;
            var previous = GUI.color;
            GUI.color = new Color(previous.r, previous.g, previous.b, previous.a * alpha);
            AnimatorNodeGlow.Draw(rect, isNext ? LiveNextGlowColor : LiveGlowColor, 0f);
            GUI.color = previous;

            if (!selfLoop)
                return;
            // 自己遷移を繰り返している間は、光の帯がノードを左から右へ流れ続ける
            var phase = (float)(now * 0.9 % 1.0);
            var centerX = inner.x + inner.width * phase;
            var xMin = Mathf.Max(inner.xMin, centerX - 14f);
            var xMax = Mathf.Min(inner.xMax, centerX + 14f);
            if (xMax - xMin >= 1f)
                GUI.DrawTexture(new Rect(xMin, inner.y, xMax - xMin, inner.height), Texture2D.whiteTexture,
                    ScaleMode.StretchToFill, true, 0f, new Color(1f, 1f, 1f, 0.2f), 0f, 0f);
        }

        /// <summary>
        /// 描画後に再生中の状態を調べる。新しく入ってきたステートはバウンスさせ、
        /// 自己遷移（遷移元と遷移先が同じ、または遷移なしで頭出しされ直した）が続いている間は <see cref="SelfLoopUntil"/> に登録する。
        /// </summary>
        private static void TrackLiveState(UnityEditor.Graphs.GraphGUI gui)
        {
            if (!Application.isPlaying || !ReadLiveInfo(gui, out _))
            {
                ClearLiveState();
                return;
            }

            var now = Now;
            var currentKey = AnimatorPersonalSettings.GetObjectKey(_liveCurrent);
            var nextKey = AnimatorPersonalSettings.GetObjectKey(_liveNext);
            var selfTransition = _liveTransitioning && currentKey != null && currentKey == nextKey;

            // MotionTime / 速度パラメーター駆動のステートは時間が戻るのが普通なので、頭出し判定の対象外にする
            var restarted = !_liveTransitioning && currentKey != null && currentKey == _prevLiveCurrentKey
                            && !_liveCurrent.timeParameterActive && !_liveCurrent.speedParameterActive && _liveCurrent.speed > 0f
                            && _liveCurrentRawTime < _prevLiveCurrentRawTime - 0.001f;

            if (selfTransition && !_prevLiveSelfTransition || restarted)
                RegisterSelfLoopEvent(currentKey, now);
            if (selfTransition && SelfLoopLinger.TryGetValue(currentKey, out var linger))
                SelfLoopUntil[currentKey] = now + linger;

            if (nextKey != null && nextKey != _prevLiveNextKey)
                NodeBounceStarts[nextKey] = now;
            else if (restarted)
                NodeBounceStarts[currentKey] = now;
            if (currentKey != null && currentKey != _prevLiveCurrentKey && currentKey != _prevLiveNextKey)
                NodeBounceStarts[currentKey] = now;

            _prevLiveCurrentKey = currentKey;
            _prevLiveNextKey = nextKey;
            _prevLiveCurrentRawTime = _liveCurrentRawTime;
            _prevLiveSelfTransition = selfTransition;

            RemoveExpired(SelfLoopUntil, until => until, now, 0.0);

            if (_liveTransitioning || SelfLoopUntil.Count > 0)
                AnimatorGraphAccess.RepaintTool();
        }

        /// <summary>自己遷移の発生を記録する。前回との間隔から「続いている」とみなす猶予を決める（間隔の 1.5 倍）。</summary>
        private static void RegisterSelfLoopEvent(string key, double now)
        {
            var linger = SelfLoopMinLinger;
            if (SelfLoopLastEvent.TryGetValue(key, out var last))
                linger = Math.Min(SelfLoopMaxLinger, Math.Max(SelfLoopMinLinger, (now - last) * 1.5));
            SelfLoopLastEvent[key] = now;
            SelfLoopLinger[key] = linger;
            SelfLoopUntil[key] = now + linger;
        }

        private static void ClearLiveState()
        {
            _liveCurrent = null;
            _liveNext = null;
            _liveTransitioning = false;
            _liveDirectEdgeExists = false;
            _prevLiveCurrentKey = null;
            _prevLiveNextKey = null;
            _prevLiveSelfTransition = false;
            SelfLoopUntil.Clear();
            SelfLoopLastEvent.Clear();
            SelfLoopLinger.Clear();
        }

        /// <summary>遷移元（現在のステート）と遷移先を直接結ぶ遷移がグラフにあるか。無ければ Any State からの遷移を強調する。</summary>
        private static void UpdateLiveEdgeCache(UnityEditor.Graphs.GraphGUI gui)
        {
            _liveDirectEdgeExists = false;
            if (!_liveTransitioning || gui?.graph == null || ReferenceEquals(_liveCurrent, _liveNext))
                return;
            foreach (var edge in gui.graph.edges)
            {
                if (edge?.fromSlot?.node == null || edge.toSlot?.node == null)
                    continue;
                if (ReferenceEquals(AnimatorGraphAccess.GetState(edge.fromSlot.node), _liveCurrent)
                    && ReferenceEquals(AnimatorGraphAccess.GetState(edge.toSlot.node), _liveNext))
                {
                    _liveDirectEdgeExists = true;
                    return;
                }
            }
        }

        private static bool IsLiveTransitionEdge(Edge edge)
        {
            if (!Application.isPlaying || !_liveTransitioning || edge?.fromSlot?.node == null || edge.toSlot?.node == null)
                return false;
            if (ReferenceEquals(_liveCurrent, _liveNext) || !ReferenceEquals(AnimatorGraphAccess.GetState(edge.toSlot.node), _liveNext))
                return false;
            var from = edge.fromSlot.node;
            if (ReferenceEquals(AnimatorGraphAccess.GetState(from), _liveCurrent))
                return true;
            return !_liveDirectEdgeExists && AnimatorGraphAccess.IsAnyStateNode(from);
        }

        /// <summary>再生中の遷移を、脈打つ色で描き、遷移の進み具合ぶんだけ明るい線と光点を遷移元から伸ばす。</summary>
        private static void DrawLiveEdge(Edge edge, Texture2D tex, object info, float zoom)
        {
            var pulse = 0.75f + 0.25f * Mathf.Sin((float)Now * 6f);
            var color = new Color(LiveEdgeColor.r, LiveEdgeColor.g, LiveEdgeColor.b, pulse);
            DrawCurvedEdge(edge, tex, color, info, zoom);

            var sizeMul = SizeMul(zoom);
            var pts = GetEdgePolyline(edge, zoom, out _);
            var partial = TruncatePolyline(pts, _liveTransitionProgress, out var head);
            if (partial.Length >= 2)
            {
                Handles.color = LiveEdgeProgressColor;
                Handles.DrawAAPolyLine(tex, 5f * sizeMul, partial);
            }

            Handles.color = new Color(LiveEdgeProgressColor.r, LiveEdgeProgressColor.g, LiveEdgeProgressColor.b, 0.6f + 0.4f * pulse);
            Handles.DrawSolidDisc(head, Vector3.forward, 6f * sizeMul);
        }
    }
}
