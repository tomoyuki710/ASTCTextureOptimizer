using System;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>結果一覧のステータス表示（色付きの見出し）。推奨・現行維持などを一目で区別できるようにする。</summary>
    public static class StatusBadge
    {
        /// <summary>日本語のときの幅。</summary>
        private const float JapaneseWidth = 72f;

        /// <summary>英語のときに、最も長いラベルの左右に足す余白（合計）。</summary>
        private const float EnglishPadding = 12f;

        private static GUIStyle _style;

        /// <summary>英語のときの幅（最も長いラベルに合わせる。初めて使うときに測る）。</summary>
        private static float _englishWidth;

        /// <summary>バッジの幅。英語はラベルが長いので、最も長いラベルが切れない幅にする。</summary>
        public static float Width => Loc.IsEnglish ? GetEnglishWidth() : JapaneseWidth;

        private static GUIStyle Style
        {
            get
            {
                if (_style == null)
                {
                    _style = new GUIStyle(EditorStyles.boldLabel)
                    {
                        alignment = TextAnchor.MiddleCenter,
                        padding = new RectOffset(0, 0, 0, 0),
                        margin = new RectOffset(0, 0, 0, 0),
                    };

                    // クリックできると誤解されないよう、マウスを乗せても見た目を変えない（全状態を同じにする）。
                    GUIStyleState state = new GUIStyleState { textColor = Color.white, background = null };
                    _style.normal = state;
                    _style.hover = state;
                    _style.active = state;
                    _style.focused = state;
                    _style.onNormal = state;
                    _style.onHover = state;
                    _style.onActive = state;
                    _style.onFocused = state;
                }

                return _style;
            }
        }

        /// <summary>
        /// レイアウトに 1 つ分の幅を確保して描画する。同じ行の「比較」ボタンと上下の位置がそろうよう、
        /// ボタンのスタイル（余白・高さ）で領域を取る。
        /// </summary>
        public static void DrawLayout(OptimizationStatus status)
        {
            Rect rect = GUILayoutUtility.GetRect(GUIContent.none, GUI.skin.button, GUILayout.Width(Width));
            Draw(rect, status);
        }

        public static void Draw(Rect rect, OptimizationStatus status)
        {
            EditorGUI.DrawRect(rect, GetColor(status));
            GUI.Label(rect, GetLabel(status), Style);
        }

        public static string GetLabel(OptimizationStatus status)
        {
            switch (status)
            {
                case OptimizationStatus.Recommend:
                    return Loc.T("推奨", "Recommended");
                case OptimizationStatus.KeepCurrent:
                    return Loc.T("現行維持", "Keep current");
                case OptimizationStatus.ReviewRequired:
                    return Loc.T("要確認", "Check needed");
                case OptimizationStatus.NotApplicable:
                    return Loc.T("対象外", "Not applicable");
                case OptimizationStatus.Compared:
                    return Loc.T("比較のみ", "Compare only");
                case OptimizationStatus.Cancelled:
                    return Loc.T("中断", "Interrupted");
                case OptimizationStatus.Failed:
                    return Loc.T("失敗", "Failed");
                case OptimizationStatus.NotAnalyzed:
                    return Loc.T("未解析", "Not analyzed");
                case OptimizationStatus.ImproveQuality:
                    return Loc.T("画質改善", "Improve quality");
                default:
                    return status.ToString();
            }
        }

        /// <summary>
        /// 英語のラベルのうち最も長いものの幅に余白を足す（日本語の幅より狭くはしない）。
        /// 英語で表示しているときだけ呼ぶこと（ラベルは今の言語で測る）。GUI の描画中に呼ぶこと。
        /// </summary>
        private static float GetEnglishWidth()
        {
            if (_englishWidth > 0f)
            {
                return _englishWidth;
            }

            float width = JapaneseWidth;
            foreach (OptimizationStatus status in (OptimizationStatus[])Enum.GetValues(typeof(OptimizationStatus)))
            {
                width = Mathf.Max(width, Style.CalcSize(new GUIContent(GetLabel(status))).x + EnglishPadding);
            }

            _englishWidth = Mathf.Ceil(width);
            return _englishWidth;
        }

        private static Color GetColor(OptimizationStatus status)
        {
            switch (status)
            {
                case OptimizationStatus.Recommend:
                    return new Color(0.16f, 0.55f, 0.24f);
                case OptimizationStatus.KeepCurrent:
                    return new Color(0.38f, 0.38f, 0.38f);
                case OptimizationStatus.ReviewRequired:
                    return new Color(0.75f, 0.5f, 0.05f);
                case OptimizationStatus.Failed:
                    return new Color(0.7f, 0.18f, 0.18f);
                case OptimizationStatus.ImproveQuality:
                    return new Color(0.15f, 0.42f, 0.8f);
                case OptimizationStatus.Compared:
                    return new Color(0.42f, 0.3f, 0.62f);
                default:
                    // 対象外・中断・未解析は控えめにする。
                    return new Color(0.24f, 0.24f, 0.24f);
            }
        }
    }
}
