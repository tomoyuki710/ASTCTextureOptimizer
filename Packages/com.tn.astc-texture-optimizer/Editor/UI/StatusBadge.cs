using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>結果一覧のステータス表示（色付きの見出し）。推奨・現行維持などを一目で区別できるようにする。</summary>
    public static class StatusBadge
    {
        public const float Width = 72f;

        private static GUIStyle _style;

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
                    return "推奨";
                case OptimizationStatus.KeepCurrent:
                    return "現行維持";
                case OptimizationStatus.ReviewRequired:
                    return "要確認";
                case OptimizationStatus.NotApplicable:
                    return "対象外";
                case OptimizationStatus.Compared:
                    return "比較のみ";
                case OptimizationStatus.Cancelled:
                    return "中断";
                case OptimizationStatus.Failed:
                    return "失敗";
                case OptimizationStatus.NotAnalyzed:
                    return "未解析";
                case OptimizationStatus.ImproveQuality:
                    return "画質改善";
                default:
                    return status.ToString();
            }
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
