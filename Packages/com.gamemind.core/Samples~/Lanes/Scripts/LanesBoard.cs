using System;
using GameMind.Samples.Lanes;
using UnityEngine;

namespace GameMind.Samples.Unity.Lanes
{
    /// <summary>
    /// レーン攻城戦の盤の表示。ユニットに表示用の番号を振って（ロジックの配列は死んだユニットを詰めるので位置が変わる）、
    /// ティックの間を補間して動かし、攻撃・被弾・撃破・呪文・塔の崩壊を演出として描く。席 0（青、あなた）が画面の下。
    /// 演出は固定長の配列に入れて使い回す（毎フレームの割り当てを避ける）。
    /// </summary>
    internal sealed class LanesBoard
    {
        public static readonly Color Blue = Ui.Hex("#4C8DF6");
        public static readonly Color Red = Ui.Hex("#E5534B");

        private const int Max = LaneSiegeState.MaxUnits;
        private const int MaxFx = 160;

        // 表示用のユニットの番号と状態（ロジックの配列と同じ並び）
        private readonly int[] id = new int[Max];
        private readonly float[] fromY = new float[Max];
        private readonly float[] age = new float[Max];
        private readonly float[] flash = new float[Max];

        // 変化の前の写し
        private readonly int[] preId = new int[Max];
        private readonly byte[] preOwner = new byte[Max];
        private readonly byte[] preLane = new byte[Max];
        private readonly CardKind[] preKind = new CardKind[Max];
        private readonly float[] preY = new float[Max];
        private readonly float[] preHp = new float[Max];
        private readonly float[] preCd = new float[Max];
        private readonly float[] preAge = new float[Max];
        private readonly float[] preFlash = new float[Max];
        private readonly float[] preTowerHp = new float[6];
        private readonly float[] preTowerCd = new float[6];
        private readonly float[] towerFlash = new float[6];
        private readonly float[] towerDown = new float[6];
        private readonly int[] order = new int[Max];
        private int preCount;
        private int nextId = 1;

        private readonly Fx[] fx = new Fx[MaxFx];
        private float shake;
        private float time;

        /// <summary>盤の画面上の四角。</summary>
        public Rect Area;

        /// <summary>ティックの間の補間（0〜1）。</summary>
        public float Interp;

        /// <summary>直前に壊れた塔（演出・通知用。−1 なら無し）。<see cref="TakeTowerEvent"/> で取り出す。</summary>
        private int towerEvent = -1;

        private enum FxKind : byte { None, Spawn, Blast, Hit, Death, Shot, Slash, Bolt, TowerFall, Number, Ping }

        private struct Fx
        {
            public FxKind Kind;
            public float T, Dur;
            public float Ax, Ay, Bx, By; // x は盤の幅に対する割合、y はロジックの座標
            public Color C;
            public float V;
        }

        /// <summary>試合の始めに呼ぶ。</summary>
        public void Reset(LaneSiegeState s)
        {
            Array.Clear(fx, 0, fx.Length);
            for (int i = 0; i < s.UnitCount; i++) { id[i] = nextId++; fromY[i] = s.Y[i]; age[i] = 1f; flash[i] = 0f; }
            for (int t = 0; t < 6; t++) { towerFlash[t] = 0f; towerDown[t] = s.TowerHp[t] > 0 ? -1f : 1f; }
            shake = 0f;
            towerEvent = -1;
        }

        /// <summary>壊れた塔の番号（席 × 3 + 塔）を 1 つ取り出す。なければ −1。</summary>
        public int TakeTowerEvent()
        {
            int t = towerEvent;
            towerEvent = -1;
            return t;
        }

        // ------------------------------------------------------------------
        // 座標
        // ------------------------------------------------------------------

        /// <summary>レーンの x（盤の幅に対する割合）。</summary>
        public static float LaneX(int lane) => lane == 0 ? 0.26f : 0.74f;

        /// <summary>ロジックの座標を画面の座標にする。</summary>
        public Vector2 ToScreen(float xFrac, float y) =>
            new Vector2(Area.x + Area.width * xFrac, Area.yMax - Area.height * (y / LaneSiegeRules.Length));

        /// <summary>画面の座標から、近いレーンと y を返す（盤の外なら false）。</summary>
        public bool FromScreen(Vector2 p, out int lane, out float y)
        {
            lane = p.x < Area.center.x ? 0 : 1;
            y = (Area.yMax - p.y) / Area.height * LaneSiegeRules.Length;
            return Area.Contains(p);
        }

        /// <summary>塔の位置（x の割合、y）。</summary>
        public static Vector2 TowerPos(int tower)
        {
            int owner = tower / 3, k = tower % 3;
            float y = k == 2 ? LaneSiegeRules.FromHome(owner, 1.6f) : LaneSiegeRules.FromHome(owner, LaneSiegeRules.SideTowerY);
            return new Vector2(k == 2 ? 0.5f : LaneX(k), y);
        }

        private float UnitRadius(CardKind k)
        {
            float w = Area.width;
            switch (k)
            {
                case CardKind.Colossus: return w * 0.062f;
                case CardKind.Imps: return w * 0.032f;
                case CardKind.Marksman: return w * 0.036f;
                case CardKind.Watchtower: return w * 0.052f;
                default: return w * 0.045f;
            }
        }

        private float UnitOffset(int uid, CardKind k)
        {
            int slot = uid % 3 - 1;
            return slot * (k == CardKind.Colossus ? 0.01f : 0.035f);
        }

        // ------------------------------------------------------------------
        // 変化の追跡
        // ------------------------------------------------------------------

        /// <summary>局面を変える直前に呼ぶ（写しを取る）。</summary>
        public void Snapshot(LaneSiegeState s)
        {
            preCount = s.UnitCount;
            Array.Copy(id, preId, preCount);
            Array.Copy(s.Owner, preOwner, preCount);
            Array.Copy(s.Lane, preLane, preCount);
            Array.Copy(s.Kind, preKind, preCount);
            Array.Copy(s.Y, preY, preCount);
            Array.Copy(s.Hp, preHp, preCount);
            Array.Copy(s.Cooldown, preCd, preCount);
            Array.Copy(age, preAge, preCount);
            Array.Copy(flash, preFlash, preCount);
            Array.Copy(s.TowerHp, preTowerHp, 6);
            Array.Copy(s.TowerCooldown, preTowerCd, 6);
        }

        /// <summary>カードを出した後に呼ぶ（新しいユニットの登場、呪文の爆発）。</summary>
        public void AfterDeploy(LaneSiegeState s, int player, LaneAction a, bool deployed)
        {
            if (!deployed) return;
            var spec = LaneSiegeRules.Spec(a.Card);
            float x = LaneX(a.Lane);
            if (spec.IsSpell)
            {
                Add(FxKind.Blast, x, a.Y, x, a.Y, 0.75f, Ui.Hex("#FF8A3D"), spec.Splash);
                shake = Mathf.Max(shake, 0.35f);
            }
            else Add(FxKind.Ping, x, a.Y, x, a.Y, 0.6f, player == 0 ? Blue : Red, 0f);
        }

        /// <summary>カードを出し終えた後に 1 回呼ぶ（写しと突き合わせる）。</summary>
        public void AfterDeployAll(LaneSiegeState s)
        {
            Match(s, false);
            Towers(s, false);
        }

        /// <summary>1 ティック進めた後に呼ぶ。</summary>
        public void AfterTick(LaneSiegeState s)
        {
            Match(s, true);
            Towers(s, true);
        }

        private void Match(LaneSiegeState s, bool moved)
        {
            int n = s.UnitCount, j = 0;
            float tol = moved ? 0.35f : 0.001f;
            for (int i = 0; i < preCount; i++)
            {
                bool same = j < n && s.Owner[j] == preOwner[i] && s.Lane[j] == preLane[i] && s.Kind[j] == preKind[i] && Math.Abs(s.Y[j] - preY[i]) <= tol;
                if (!same)
                {
                    // 倒れた
                    var c = preOwner[i] == 0 ? Blue : Red;
                    Add(FxKind.Death, LaneX(preLane[i]) + UnitOffset(preId[i], preKind[i]), preY[i], 0f, 0f, 0.55f, c, UnitRadius(preKind[i]) / Mathf.Max(1f, Area.width));
                    continue;
                }
                id[j] = preId[i];
                age[j] = preAge[i];
                flash[j] = preFlash[i];
                fromY[j] = moved ? preY[i] : s.Y[j];
                float dmg = preHp[i] - s.Hp[j];
                var spec = LaneSiegeRules.Spec(s.Kind[j]);
                if (dmg > 0.5f && !(spec.IsBuilding && dmg < spec.Hp / spec.Lifetime * LaneSiegeRules.Dt * 1.5f))
                {
                    flash[j] = 1f;
                    float ux = LaneX(s.Lane[j]) + UnitOffset(id[j], s.Kind[j]);
                    if (dmg >= 40f) Add(FxKind.Number, ux, s.Y[j], 0f, 0f, 0.8f, Color.white, dmg);
                }
                if (moved && s.Cooldown[j] > preCd[i] + 0.05f) Attack(i, j, s);
                j++;
            }
            for (; j < n; j++)
            {
                // 新しく出たユニット
                id[j] = nextId++;
                age[j] = 0f;
                flash[j] = 0f;
                fromY[j] = s.Y[j];
                Add(FxKind.Spawn, LaneX(s.Lane[j]) + UnitOffset(id[j], s.Kind[j]), s.Y[j], 0f, 0f, 0.45f, s.Owner[j] == 0 ? Blue : Red, 0f);
            }
            preCount = 0;
        }

        /// <summary>写しの i 番目（いまの j 番目）が攻撃した。狙いを写しから求めて弾・斬撃を描く。</summary>
        private void Attack(int i, int j, LaneSiegeState s)
        {
            var spec = LaneSiegeRules.Spec(preKind[i]);
            if (spec.Damage <= 0f) return;
            int me = preOwner[i], lane = preLane[i];
            int target = -1;
            float best = float.MaxValue, sight = Math.Max(LaneSiegeRules.SightRange, spec.Range);
            for (int k = 0; k < preCount; k++)
            {
                if (preOwner[k] == me || preLane[k] != lane || preHp[k] <= 0f) continue;
                if (spec.BuildingsOnly && !LaneSiegeRules.Spec(preKind[k]).IsBuilding) continue;
                float d = Math.Abs(preY[k] - preY[i]);
                if (d <= sight && d < best) { best = d; target = k; }
            }
            int e = 1 - me;
            int tower = preTowerHp[e * 3 + lane] > 0 ? e * 3 + lane : e * 3 + 2;
            var tp = TowerPos(tower);
            bool hitTower = target < 0 || Math.Abs(tp.y - preY[i]) < best;
            float bx = hitTower ? tp.x : LaneX(lane) + UnitOffset(preId[target], preKind[target]);
            float by = hitTower ? tp.y : preY[target];
            float ax = LaneX(lane) + UnitOffset(id[j], preKind[i]);
            var c = me == 0 ? Ui.Hex("#BFE0FF") : Ui.Hex("#FFD0C8");
            if (spec.Range >= 3f)
            {
                var kind = preKind[i] == CardKind.Sorcerer ? Ui.Hex("#C59BFF") : c;
                Add(FxKind.Shot, ax, preY[i], bx, by, 0.22f, kind, spec.Splash);
            }
            else Add(FxKind.Slash, ax, preY[i], bx, by, 0.22f, Color.white, 0f);
        }

        private void Towers(LaneSiegeState s, bool moved)
        {
            for (int t = 0; t < 6; t++)
            {
                float dmg = preTowerHp[t] - s.TowerHp[t];
                if (dmg > 0.5f && preTowerHp[t] > 0f)
                {
                    towerFlash[t] = 1f;
                    var p = TowerPos(t);
                    Add(FxKind.Number, p.x, p.y, 0f, 0f, 0.9f, Ui.Hex("#FFE08A"), dmg);
                }
                if (preTowerHp[t] > 0f && s.TowerHp[t] <= 0f)
                {
                    towerDown[t] = 0f;
                    var p = TowerPos(t);
                    Add(FxKind.TowerFall, p.x, p.y, 0f, 0f, 1.4f, t / 3 == 0 ? Blue : Red, t % 3 == 2 ? 1f : 0f);
                    shake = 1f;
                    towerEvent = t;
                }
                if (moved && s.TowerHp[t] > 0f && s.TowerCooldown[t] > preTowerCd[t] + 0.05f)
                {
                    // 塔の攻撃：写しの中で狙ったユニットを探す
                    int owner = t / 3, k = t % 3;
                    float ty = k == 2 ? LaneSiegeRules.FromHome(owner, LaneSiegeRules.KingTowerY) : LaneSiegeRules.FromHome(owner, LaneSiegeRules.SideTowerY);
                    float range = k == 2 ? LaneSiegeRules.KingRange : LaneSiegeRules.TowerRange;
                    int target = -1;
                    float best = float.MaxValue;
                    for (int u = 0; u < s.UnitCount; u++)
                    {
                        if (s.Owner[u] == owner) continue;
                        if (k != 2 && s.Lane[u] != k) continue;
                        float d = Math.Abs(s.Y[u] - ty);
                        if (d <= range + 0.5f && d < best) { best = d; target = u; }
                    }
                    if (target >= 0)
                    {
                        var p = TowerPos(t);
                        Add(FxKind.Bolt, p.x, p.y, LaneX(s.Lane[target]) + UnitOffset(id[target], s.Kind[target]), s.Y[target], 0.18f,
                            owner == 0 ? Ui.Hex("#9CCBFF") : Ui.Hex("#FFB0A6"), 0f);
                    }
                }
            }
        }

        private void Add(FxKind kind, float ax, float ay, float bx, float by, float dur, Color c, float v)
        {
            int slot = -1;
            float oldest = -1f;
            for (int i = 0; i < MaxFx; i++)
            {
                if (fx[i].Kind == FxKind.None) { slot = i; break; }
                float progress = fx[i].T / fx[i].Dur;
                if (progress > oldest) { oldest = progress; slot = i; }
            }
            fx[slot] = new Fx { Kind = kind, T = 0f, Dur = dur, Ax = ax, Ay = ay, Bx = bx, By = by, C = c, V = v };
        }

        /// <summary>時間を進める（演出の経過、フラッシュの減衰）。</summary>
        public void Update(float dt, int unitCount)
        {
            time += dt;
            for (int i = 0; i < MaxFx; i++)
            {
                if (fx[i].Kind == FxKind.None) continue;
                fx[i].T += dt;
                if (fx[i].T >= fx[i].Dur) fx[i].Kind = FxKind.None;
            }
            for (int i = 0; i < unitCount; i++)
            {
                age[i] += dt;
                flash[i] = Mathf.Max(0f, flash[i] - dt * 5f);
            }
            for (int t = 0; t < 6; t++)
            {
                towerFlash[t] = Mathf.Max(0f, towerFlash[t] - dt * 4f);
                if (towerDown[t] >= 0f) towerDown[t] += dt;
            }
            shake = Mathf.Max(0f, shake - dt * 2.2f);
        }

        /// <summary>画面の揺れ（ピクセル）。</summary>
        public Vector2 Shake => shake <= 0f ? Vector2.zero
            : new Vector2(Mathf.Sin(time * 61f), Mathf.Cos(time * 47f)) * Ui.Px(9f) * shake * shake;

        // ------------------------------------------------------------------
        // 描画
        // ------------------------------------------------------------------

        /// <summary>地形（芝・道・川・橋）を描く。</summary>
        public void DrawField()
        {
            var a = Area;
            float r = Ui.Px(18f);
            Ui.Box(new Rect(a.x - Ui.Px(6f), a.y - Ui.Px(6f), a.width + Ui.Px(12f), a.height + Ui.Px(12f)), Ui.Hex("#2B3A2A"), r + Ui.Px(4f));
            Ui.Box(a, Ui.Hex("#5C9A4C"), r);
            // 芝の縞
            int rows = 16;
            float rh = a.height / rows;
            for (int i = 0; i < rows; i += 2)
                Ui.Box(new Rect(a.x, a.y + i * rh, a.width, rh), new Color(1f, 1f, 1f, 0.035f), i == 0 || i == rows - 1 ? r : 0f);
            // 陣地の色
            Ui.Box(new Rect(a.x, a.y, a.width, a.height * 0.5f), Ui.A(Red, 0.07f), r);
            Ui.Box(new Rect(a.x, a.center.y, a.width, a.height * 0.5f), Ui.A(Blue, 0.07f), r);
            // 道
            for (int lane = 0; lane < 2; lane++)
            {
                float x = a.x + a.width * LaneX(lane), w = a.width * 0.15f;
                var top = ToScreen(0f, LaneSiegeRules.Length - 2.2f).y;
                var bottom = ToScreen(0f, 2.2f).y;
                Ui.Box(new Rect(x - w * 0.5f, top, w, bottom - top), Ui.Hex("#C9B27E", 0.55f), w * 0.5f);
                Ui.Box(new Rect(x - w * 0.32f, top, w * 0.64f, bottom - top), Ui.Hex("#D9C695", 0.35f), w * 0.3f);
            }
            for (int side = 0; side < 2; side++)
            {
                float y = ToScreen(0f, LaneSiegeRules.FromHome(side, 2.2f)).y;
                float h = a.height * 0.045f;
                Ui.Box(new Rect(a.x + a.width * (LaneX(0) - 0.07f), y - h * 0.5f, a.width * (LaneX(1) - LaneX(0) + 0.14f), h), Ui.Hex("#C9B27E", 0.55f), h * 0.5f);
            }
            // 川
            float ry0 = ToScreen(0f, 17.1f).y, ry1 = ToScreen(0f, 14.9f).y;
            var river = new Rect(a.x, ry0, a.width, ry1 - ry0);
            Ui.Gradient(river, Ui.Hex("#3E8FD0"), Ui.Hex("#2C6FAF"));
            for (int k = 0; k < 7; k++)
            {
                float phase = (time * 0.12f + k * 0.37f) % 1f;
                float x = a.x + a.width * phase;
                float yy = river.y + river.height * (0.25f + 0.5f * ((k * 0.618f) % 1f));
                Ui.Box(new Rect(x - Ui.Px(14f), yy, Ui.Px(28f), Ui.Px(2.5f)), new Color(1f, 1f, 1f, 0.28f), Ui.Px(1.2f));
            }
            Ui.Box(new Rect(river.x, river.y - Ui.Px(2f), river.width, Ui.Px(3f)), new Color(0f, 0f, 0f, 0.15f));
            // 橋
            for (int lane = 0; lane < 2; lane++)
            {
                float x = a.x + a.width * LaneX(lane), w = a.width * 0.2f;
                var b = new Rect(x - w * 0.5f, river.y - Ui.Px(8f), w, river.height + Ui.Px(16f));
                Ui.Box(new Rect(b.x, b.y + Ui.Px(4f), b.width, b.height), new Color(0f, 0f, 0f, 0.25f), Ui.Px(6f));
                Ui.Box(b, Ui.Hex("#9A6B42"), Ui.Px(6f));
                int planks = 6;
                for (int k = 1; k < planks; k++)
                    Ui.Box(new Rect(b.x + Ui.Px(3f), b.y + b.height * k / planks, b.width - Ui.Px(6f), Ui.Px(2f)), new Color(0f, 0f, 0f, 0.22f));
                Ui.Box(new Rect(b.x, b.y, Ui.Px(4f), b.height), Ui.Hex("#6E4A2C"), Ui.Px(2f));
                Ui.Box(new Rect(b.xMax - Ui.Px(4f), b.y, Ui.Px(4f), b.height), Ui.Hex("#6E4A2C"), Ui.Px(2f));
            }
        }

        /// <summary>カードを出せる範囲を描く（ユニットは自陣、呪文は両レーン全体）。</summary>
        public void DrawZone(bool spell, float pulse)
        {
            var a = Area;
            float alpha = 0.10f + 0.06f * pulse;
            if (spell)
            {
                for (int lane = 0; lane < 2; lane++)
                {
                    float x = a.x + a.width * LaneX(lane), w = a.width * 0.36f;
                    Ui.Box(new Rect(x - w * 0.5f, a.y, w, a.height), new Color(1f, 0.6f, 0.3f, alpha), Ui.Px(14f));
                    Ui.Frame(new Rect(x - w * 0.5f, a.y, w, a.height), new Color(1f, 0.75f, 0.45f, 0.5f), Ui.Px(2f), Ui.Px(14f));
                }
                return;
            }
            var own = new Rect(a.x, a.center.y, a.width, a.height * 0.5f);
            Ui.Box(new Rect(a.x, a.y, a.width, a.height * 0.5f), new Color(0f, 0f, 0f, 0.22f), Ui.Px(18f));
            Ui.Box(own, new Color(0.75f, 1f, 0.8f, alpha), Ui.Px(18f));
            Ui.Frame(own, new Color(0.85f, 1f, 0.9f, 0.55f), Ui.Px(2.5f), Ui.Px(18f));
        }

        /// <summary>塔を描く。</summary>
        public void DrawTowers(LaneSiegeState s)
        {
            for (int t = 0; t < 6; t++)
            {
                var p = TowerPos(t);
                var c = ToScreen(p.x, p.y);
                bool king = t % 3 == 2;
                float size = Area.width * (king ? 0.19f : 0.14f);
                var team = t / 3 == 0 ? Blue : Red;
                float hp = Mathf.Max(0f, s.TowerHp[t]);
                float max = king ? LaneSiegeRules.KingTowerHp : LaneSiegeRules.SideTowerHp;
                if (hp <= 0f)
                {
                    // がれき
                    float fade = Mathf.Clamp01(towerDown[t] / 0.6f);
                    Ui.Ellipse(c + new Vector2(0f, size * 0.25f), size * 0.55f, size * 0.22f, new Color(0f, 0f, 0f, 0.3f));
                    for (int k = 0; k < 6; k++)
                    {
                        float ang = k * 1.7f + t;
                        var q = c + new Vector2(Mathf.Cos(ang) * size * 0.28f, Mathf.Sin(ang) * size * 0.16f + size * 0.08f);
                        Ui.Circle(q, size * (0.09f + 0.03f * (k % 3)), new Color(0.45f, 0.45f, 0.48f, fade));
                    }
                    continue;
                }
                float f = towerFlash[t];
                Ui.Ellipse(c + new Vector2(0f, size * 0.42f), size * 0.55f, size * 0.2f, new Color(0f, 0f, 0f, 0.3f));
                var baseRect = Ui.Centered(c + new Vector2(0f, size * 0.08f), size * 0.86f, size * 0.78f);
                Ui.Box(baseRect, Ui.Hex("#7D808C"), Ui.Px(8f));
                Ui.Box(new Rect(baseRect.x, baseRect.y, baseRect.width, baseRect.height * 0.3f), Ui.Hex("#9A9DAA"), Ui.Px(8f));
                for (int k = 0; k < 3; k++)
                    Ui.Box(new Rect(baseRect.x + baseRect.width * (0.12f + 0.3f * k), baseRect.y - size * 0.1f, baseRect.width * 0.18f, size * 0.14f), Ui.Hex("#9A9DAA"), Ui.Px(3f));
                Ui.Circle(c, size * 0.27f, Color.Lerp(team, Color.white, 0.1f));
                Ui.Ring(c, size * 0.27f, Ui.Px(2.5f), new Color(1f, 1f, 1f, 0.7f));
                Ui.Text(Ui.Centered(c, size, size), king ? "王" : "砦", king ? 22f : 17f, Color.white, TextAnchor.MiddleCenter, true, false, 1.2f);
                if (f > 0f) Ui.Box(baseRect, new Color(1f, 1f, 1f, 0.45f * f), Ui.Px(8f));
                // 体力
                float bw = size * 0.95f, bh = Ui.Px(9f);
                float by = t / 3 == 0 ? baseRect.yMax + Ui.Px(5f) : baseRect.y - size * 0.1f - bh - Ui.Px(6f);
                var bar = new Rect(c.x - bw * 0.5f, by, bw, bh);
                Ui.Box(bar, new Color(0f, 0f, 0f, 0.55f), bh * 0.5f);
                Ui.Box(new Rect(bar.x + 1f, bar.y + 1f, (bar.width - 2f) * hp / max, bar.height - 2f), team, bh * 0.5f);
                if (hp < max) Ui.Text(new Rect(bar.x, bar.y - Ui.Px(1f), bar.width, bar.height), ((int)hp).ToString(), 12f, Color.white, TextAnchor.MiddleCenter, false, false, 1f);
            }
        }

        /// <summary>ユニットを描く（奥＝画面の上から順に）。</summary>
        public void DrawUnits(LaneSiegeState s)
        {
            int n = s.UnitCount;
            for (int i = 0; i < n; i++) order[i] = i;
            // 画面の上（y が大きい）から描く：挿入ソート（ユニットは最大 64）
            for (int i = 1; i < n; i++)
            {
                int v = order[i];
                float key = RenderY(s, v);
                int k = i - 1;
                while (k >= 0 && RenderY(s, order[k]) < key) { order[k + 1] = order[k]; k--; }
                order[k + 1] = v;
            }
            for (int oi = 0; oi < n; oi++)
            {
                int i = order[oi];
                var kind = s.Kind[i];
                var spec = LaneSiegeRules.Spec(kind);
                var team = s.Owner[i] == 0 ? Blue : Red;
                var c = ToScreen(LaneX(s.Lane[i]) + UnitOffset(id[i], kind), RenderY(s, i));
                float rad = UnitRadius(kind);
                float pop = Ui.EaseOutBack(age[i] / 0.35f);
                rad *= Mathf.Lerp(0.2f, 1f, pop);
                // 歩くときの上下
                bool walking = spec.Speed > 0f && Mathf.Abs(s.Y[i] - fromY[i]) > 0.001f;
                float bob = walking ? Mathf.Abs(Mathf.Sin(time * 9f + id[i])) * Ui.Px(2.5f) : 0f;
                Ui.Ellipse(c + new Vector2(0f, rad * 0.78f), rad * 0.85f, rad * 0.32f, new Color(0f, 0f, 0f, 0.28f));
                var body = c - new Vector2(0f, bob);
                if (spec.IsBuilding)
                {
                    var r = Ui.Centered(body, rad * 1.8f, rad * 1.8f);
                    Ui.Box(r, Color.Lerp(team, Color.black, 0.25f), Ui.Px(6f));
                    Ui.Box(new Rect(r.x + Ui.Px(3f), r.y + Ui.Px(3f), r.width - Ui.Px(6f), r.height * 0.45f), Ui.A(Color.white, 0.18f), Ui.Px(5f));
                    Ui.Frame(r, new Color(1f, 1f, 1f, 0.8f), Ui.Px(2f), Ui.Px(6f));
                }
                else
                {
                    Ui.Circle(body, rad, Color.Lerp(team, Color.black, 0.2f));
                    Ui.Circle(body - new Vector2(0f, rad * 0.12f), rad * 0.86f, team);
                    Ui.Circle(body - new Vector2(rad * 0.3f, rad * 0.38f), rad * 0.25f, new Color(1f, 1f, 1f, 0.28f));
                    Ui.Ring(body, rad, Ui.Px(2f), new Color(1f, 1f, 1f, 0.85f));
                }
                if (rad > Ui.Px(8f))
                    Ui.Text(Ui.Centered(body, rad * 2f, rad * 2f), LanesCards.Glyph[(int)kind], kind == CardKind.Colossus ? 21f : kind == CardKind.Imps ? 11f : 15f,
                        Color.white, TextAnchor.MiddleCenter, true, false, 1f, new Color(0f, 0f, 0f, 0.6f));
                if (flash[i] > 0f) Ui.Circle(body, rad, new Color(1f, 1f, 1f, 0.7f * flash[i]));
                // 体力（減っていれば）
                float frac = Mathf.Clamp01(s.Hp[i] / spec.Hp);
                if (frac < 0.999f)
                {
                    float bw = Mathf.Max(rad * 1.8f, Ui.Px(18f)), bh = Ui.Px(5f);
                    var bar = new Rect(body.x - bw * 0.5f, body.y - rad - bh - Ui.Px(4f), bw, bh);
                    Ui.Box(bar, new Color(0f, 0f, 0f, 0.6f), bh * 0.5f);
                    Ui.Box(new Rect(bar.x + 1f, bar.y + 1f, (bar.width - 2f) * frac, bar.height - 2f), frac > 0.35f ? Ui.Hex("#7CE38B") : Ui.Hex("#FFB04A"), bh * 0.5f);
                }
            }
        }

        private float RenderY(LaneSiegeState s, int i) => Mathf.Lerp(fromY[i], s.Y[i], Interp);

        /// <summary>演出を描く。</summary>
        public void DrawEffects()
        {
            for (int i = 0; i < MaxFx; i++)
            {
                var e = fx[i];
                if (e.Kind == FxKind.None) continue;
                float p = Mathf.Clamp01(e.T / e.Dur);
                var a = ToScreen(e.Ax, e.Ay);
                switch (e.Kind)
                {
                    case FxKind.Spawn:
                        Ui.Ring(a, Area.width * (0.03f + 0.07f * Ui.EaseOut(p)), Ui.Px(3f) * (1f - p) + 1f, Ui.A(e.C, 1f - p));
                        Ui.Glow(a, Area.width * 0.08f, Ui.A(Color.white, 0.5f * (1f - p)));
                        break;
                    case FxKind.Ping:
                        Ui.Ring(a, Area.width * (0.05f + 0.1f * Ui.EaseOut(p)), Ui.Px(4f) * (1f - p) + 1f, Ui.A(e.C, 0.9f * (1f - p)));
                        break;
                    case FxKind.Blast:
                    {
                        float rad = Area.height * (e.V / LaneSiegeRules.Length) * Ui.EaseOut(p * 1.6f);
                        Ui.Glow(a, rad * 1.8f, Ui.A(Ui.Hex("#FFB347"), 0.9f * (1f - p)));
                        Ui.Circle(a, rad * 0.75f * (1f - p * 0.6f), Ui.A(Ui.Hex("#FFF1C9"), 0.8f * (1f - p)));
                        Ui.Ring(a, rad, Ui.Px(5f) * (1f - p) + 1f, Ui.A(Ui.Hex("#FF6A2B"), 1f - p));
                        for (int k = 0; k < 8; k++)
                        {
                            float ang = k * Mathf.PI / 4f + 0.3f;
                            var q = a + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * rad * (0.6f + 0.7f * p);
                            Ui.Circle(q, Ui.Px(5f) * (1f - p), Ui.A(Ui.Hex("#FFD27A"), 1f - p));
                        }
                        break;
                    }
                    case FxKind.Death:
                    {
                        float rad = Area.width * Mathf.Max(0.03f, e.V);
                        for (int k = 0; k < 6; k++)
                        {
                            float ang = k * Mathf.PI / 3f;
                            var q = a + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * rad * (0.3f + 1.1f * Ui.EaseOut(p));
                            Ui.Circle(q, rad * 0.35f * (1f - p), Ui.A(Color.Lerp(e.C, Color.white, 0.5f), 1f - p));
                        }
                        Ui.Glow(a, rad * 2f, Ui.A(Color.white, 0.6f * (1f - p)));
                        break;
                    }
                    case FxKind.Shot:
                    {
                        var b = ToScreen(e.Bx, e.By);
                        var q = Vector2.Lerp(a, b, p);
                        var tail = Vector2.Lerp(a, b, Mathf.Max(0f, p - 0.25f));
                        Ui.Line(tail, q, Ui.Px(3.5f), Ui.A(e.C, 0.9f));
                        Ui.Glow(q, Ui.Px(e.V > 0f ? 14f : 9f), Ui.A(e.C, 0.9f));
                        if (p > 0.85f && e.V > 0f) Ui.Ring(b, Area.width * 0.06f, Ui.Px(3f), Ui.A(e.C, 0.7f));
                        break;
                    }
                    case FxKind.Slash:
                    {
                        var b = ToScreen(e.Bx, e.By);
                        var mid = Vector2.Lerp(a, b, 0.6f);
                        float s = Area.width * 0.05f;
                        Ui.Line(mid + new Vector2(-s, -s) * (1f - p), mid + new Vector2(s, s) * (1f - p) , Ui.Px(3f), new Color(1f, 1f, 1f, 1f - p));
                        Ui.Line(mid + new Vector2(s, -s) * (1f - p) * 0.7f, mid + new Vector2(-s, s) * (1f - p) * 0.7f, Ui.Px(2f), new Color(1f, 1f, 1f, 0.8f * (1f - p)));
                        break;
                    }
                    case FxKind.Bolt:
                    {
                        var b = ToScreen(e.Bx, e.By);
                        var q = Vector2.Lerp(a, b, Ui.EaseOut(p));
                        Ui.Line(Vector2.Lerp(a, b, Mathf.Max(0f, Ui.EaseOut(p) - 0.3f)), q, Ui.Px(4f), Ui.A(e.C, 0.95f));
                        Ui.Glow(q, Ui.Px(10f), Ui.A(e.C, 1f));
                        break;
                    }
                    case FxKind.TowerFall:
                    {
                        float rad = Area.width * (e.V > 0f ? 0.4f : 0.28f) * Ui.EaseOut(p);
                        Ui.Glow(a, rad * 1.5f, Ui.A(Ui.Hex("#FFDFA0"), 0.9f * (1f - p)));
                        Ui.Ring(a, rad, Ui.Px(6f) * (1f - p) + 1f, Ui.A(e.C, 1f - p));
                        for (int k = 0; k < 10; k++)
                        {
                            float ang = k * Mathf.PI / 5f;
                            var q = a + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang) - 0.6f * p) * rad;
                            Ui.Box(Ui.Centered(q, Ui.Px(8f) * (1f - p) + 1f, Ui.Px(8f) * (1f - p) + 1f), Ui.A(Ui.Hex("#8E8F99"), 1f - p), Ui.Px(2f));
                        }
                        break;
                    }
                    case FxKind.Number:
                    {
                        var q = a + new Vector2(0f, -Ui.Px(18f) - Ui.Px(30f) * Ui.EaseOut(p));
                        float alpha = p < 0.7f ? 1f : 1f - (p - 0.7f) / 0.3f;
                        Ui.Text(Ui.Centered(q, Ui.Px(80f), Ui.Px(30f)), "-" + Mathf.RoundToInt(e.V), 17f, Ui.A(e.C, alpha), TextAnchor.MiddleCenter, true, false, 1.5f);
                        break;
                    }
                }
            }
        }
    }
}
