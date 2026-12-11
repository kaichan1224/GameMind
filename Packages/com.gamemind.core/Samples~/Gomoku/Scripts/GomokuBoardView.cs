using GameMind.Samples.Gomoku;
using UnityEngine;

namespace GameMind.Samples.Unity.GomokuView
{
    /// <summary>
    /// 五目並べの盤の描画（木の盤・線・星・座標・石）と、交点の位置の計算。印（おすすめ・注意・読み筋）は
    /// <see cref="GomokuDemo"/> がこのクラスの道具で重ねる。座標は GUI の座標。
    /// </summary>
    internal sealed class GomokuBoardView
    {
        /// <summary>盤の外枠（正方形）。</summary>
        public Rect Area;

        /// <summary>一辺の路数。</summary>
        public int N = 9;

        /// <summary>石を置いた時刻（落ちてくる動きの計算）。</summary>
        public readonly float[] PlacedAt = new float[GomokuState.Cells];

        public static readonly Color WoodLight = Ui.Hex("#E9C48A");
        public static readonly Color WoodDark = Ui.Hex("#C99A5B");
        public static readonly Color LineColor = new Color(0.27f, 0.17f, 0.07f, 0.85f);
        public static readonly Color BlackStone = Ui.Hex("#15161B");
        public static readonly Color WhiteStone = Ui.Hex("#F5F2EA");

        private float Margin => Area.width * 0.085f;

        /// <summary>交点の間隔。</summary>
        public float Step => (Area.width - Margin * 2f) / (N - 1);

        /// <summary>点 cell の交点の位置。</summary>
        public Vector2 Point(int cell)
        {
            int r = cell / GomokuState.Size, c = cell % GomokuState.Size;
            return new Vector2(Area.x + Margin + c * Step, Area.y + Margin + r * Step);
        }

        /// <summary>画面の位置 p に最も近い交点（交点の間隔の半分より遠ければ −1）。</summary>
        public int Hit(Vector2 p)
        {
            float step = Step;
            int c = Mathf.RoundToInt((p.x - Area.x - Margin) / step);
            int r = Mathf.RoundToInt((p.y - Area.y - Margin) / step);
            if (r < 0 || r >= N || c < 0 || c >= N) return -1;
            int cell = GomokuState.Index(r, c);
            return (Point(cell) - p).magnitude <= step * 0.55f ? cell : -1;
        }

        /// <summary>木の盤・線・星・座標を描く。</summary>
        public void DrawBoard()
        {
            var a = Area;
            float rad = Ui.Px(14f);
            Ui.Box(new Rect(a.x + Ui.Px(4f), a.y + Ui.Px(10f), a.width, a.height), new Color(0f, 0f, 0f, 0.4f), rad);
            Ui.Box(a, WoodDark, rad);
            Ui.Gradient(new Rect(a.x + Ui.Px(3f), a.y + Ui.Px(3f), a.width - Ui.Px(6f), a.height - Ui.Px(6f)), WoodLight, Color.Lerp(WoodLight, WoodDark, 0.55f));
            // 木目
            for (int i = 0; i < 9; i++)
            {
                float y = a.y + a.height * (0.08f + i * 0.11f) + Mathf.Sin(i * 1.7f) * Ui.Px(6f);
                Ui.Box(new Rect(a.x + Ui.Px(6f), y, a.width - Ui.Px(12f), Ui.Px(1.5f)), new Color(0.55f, 0.36f, 0.15f, 0.08f));
            }
            Ui.Frame(a, new Color(0.35f, 0.2f, 0.08f, 0.6f), Ui.Px(2f), rad);
            float w = Mathf.Max(1f, Ui.Px(1.6f));
            var first = Point(0);
            float len = Step * (N - 1);
            for (int i = 0; i < N; i++)
            {
                float t = i * Step;
                float lw = i == 0 || i == N - 1 ? w * 1.6f : w;
                Ui.Box(new Rect(first.x - lw * 0.5f, first.y + t - lw * 0.5f, len + lw, lw), LineColor);
                Ui.Box(new Rect(first.x + t - lw * 0.5f, first.y - lw * 0.5f, lw, len + lw), LineColor);
            }
            if (N == 9)
            {
                int[] stars = { GomokuState.Index(2, 2), GomokuState.Index(2, 6), GomokuState.Index(6, 2), GomokuState.Index(6, 6), GomokuState.Index(4, 4) };
                foreach (int s in stars) Ui.Circle(Point(s), Ui.Px(3.6f), LineColor);
            }
            float label = Mathf.Clamp(Step * 0.3f, 9f, 18f) / Ui.S;
            var ink = new Color(0.3f, 0.18f, 0.06f, 0.9f);
            for (int i = 0; i < N; i++)
            {
                var top = Point(GomokuState.Index(0, i));
                Ui.Text(Ui.Centered(new Vector2(top.x, a.y + Margin * 0.45f), Step, Margin * 0.8f), ((char)('A' + i)).ToString(), label, ink, TextAnchor.MiddleCenter);
                var left = Point(GomokuState.Index(i, 0));
                Ui.Text(Ui.Centered(new Vector2(a.x + Margin * 0.45f, left.y), Margin * 0.8f, Step), (i + 1).ToString(), label, ink, TextAnchor.MiddleCenter);
            }
        }

        /// <summary>盤の石をすべて描く（置いたばかりの石は少し弾ませる）。</summary>
        public void DrawStones(GomokuState state)
        {
            for (int r = 0; r < N; r++)
            {
                for (int c = 0; c < N; c++)
                {
                    int cell = GomokuState.Index(r, c);
                    byte v = state.At(cell);
                    if (v != 1 && v != 2) continue;
                    float t = (Time.time - PlacedAt[cell]) / 0.28f;
                    float scale = t >= 1f ? 1f : Mathf.Lerp(1.35f, 1f, Ui.EaseOutBack(t));
                    float alpha = t >= 1f ? 1f : Mathf.Clamp01(t * 3f);
                    Stone(Point(cell), v - 1, alpha, scale);
                }
            }
        }

        /// <summary>石を 1 つ描く（color 0 = 黒、1 = 白）。</summary>
        public void Stone(Vector2 p, int color, float alpha = 1f, float scale = 1f)
        {
            float rad = Step * 0.45f * scale;
            Ui.Ellipse(p + new Vector2(Ui.Px(1.5f), rad * 0.18f), rad * 1.02f, rad * 1.0f, new Color(0f, 0f, 0f, 0.35f * alpha));
            if (color == 0)
            {
                Ui.Circle(p, rad, Ui.A(BlackStone, alpha));
                Ui.Glow(p + new Vector2(-rad * 0.32f, -rad * 0.36f), rad * 0.7f, new Color(1f, 1f, 1f, 0.22f * alpha));
            }
            else
            {
                Ui.Circle(p, rad, Ui.A(Ui.Hex("#CFC8BA"), alpha));
                Ui.Circle(p, rad * 0.94f, Ui.A(WhiteStone, alpha));
                Ui.Glow(p + new Vector2(-rad * 0.3f, -rad * 0.34f), rad * 0.8f, new Color(1f, 1f, 1f, 0.7f * alpha));
            }
        }

        /// <summary>石の上に小さな文字（手数・読み筋の番号）を書く。</summary>
        public void StoneLabel(Vector2 p, int color, string text, float alpha = 1f)
        {
            float size = Mathf.Clamp(Step * 0.36f, 9f, 22f) / Ui.S;
            Ui.Text(Ui.Centered(p, Step, Step), text, size, color == 0 ? new Color(1f, 1f, 1f, alpha) : new Color(0.1f, 0.1f, 0.12f, alpha), TextAnchor.MiddleCenter, true);
        }
    }
}
