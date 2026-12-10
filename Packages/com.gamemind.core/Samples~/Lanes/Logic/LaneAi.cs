using System;

namespace GameMind.Samples.Lanes
{
    /// <summary>
    /// レーン攻城戦の手書きの方針（ルールベースの基準 AI）。各合法手に点数を付ける：
    /// 攻め込まれているレーンへ守りのユニットを出す、まとまった敵や削れた塔に爆炎、マナが溜まったら攻める、ほかは待つ。
    /// MCTS の事前確率とロールアウトにも使う。
    /// </summary>
    public sealed class LaneHeuristic : IRolloutPolicy<LaneSiegeState, LaneAction>
    {
        private readonly float[] scores = new float[64];

        /// <summary>ロールアウトで点数の何乗に比例して選ぶか（大きいほど貪欲）。</summary>
        public float Sharpness { get; set; } = 2f;

        /// <summary>席 player から見た、レーン lane の脅威（自陣に入った敵ユニットの価値の合計）。</summary>
        public static float Threat(LaneSiegeState s, int player, int lane)
        {
            float t = 0f;
            for (int i = 0; i < s.UnitCount; i++)
            {
                if (s.Owner[i] == player || s.Lane[i] != lane) continue;
                float depth = player == 0 ? s.Y[i] : LaneSiegeRules.Length - s.Y[i];
                if (depth > LaneSiegeRules.Length * 0.5f + 2f) continue;
                var spec = LaneSiegeRules.Spec(s.Kind[i]);
                t += spec.Cost / (float)Math.Max(1, spec.Count) * s.Hp[i] / spec.Hp;
            }
            return t;
        }

        /// <summary>位置 y の周り（半径 r）にいる、席 player の敵ユニットの価値の合計。</summary>
        public static float ClusterValue(LaneSiegeState s, int player, int lane, float y, float r)
        {
            float v = 0f;
            for (int i = 0; i < s.UnitCount; i++)
            {
                if (s.Owner[i] == player || s.Lane[i] != lane || Math.Abs(s.Y[i] - y) > r) continue;
                var spec = LaneSiegeRules.Spec(s.Kind[i]);
                v += spec.Cost / (float)Math.Max(1, spec.Count) * Math.Min(1f, 380f / spec.Hp) * Math.Min(s.Hp[i], 380f) / Math.Min(spec.Hp, 380f);
            }
            return v;
        }

        /// <summary>行動の点数（正の値）。</summary>
        public static float Score(LaneSiegeState s, int player, LaneAction a)
        {
            float mana = s.Mana[player];
            if (a.IsWait) return mana >= 9.5f ? 0.3f : 1f;
            var kind = a.Card;
            var spec = LaneSiegeRules.Spec(kind);
            int lane = a.Lane;
            float threat = Threat(s, player, lane);
            if (spec.IsSpell)
            {
                int e = 1 - player;
                bool atTower = Math.Abs(a.Y - LaneSiegeRules.EnemyTowerY(s, player, lane)) < 0.01f;
                if (atTower)
                {
                    int t = s.TowerHp[e * 3 + lane] > 0 ? e * 3 + lane : e * 3 + 2;
                    float value = ClusterValue(s, player, lane, a.Y, spec.Splash);
                    if (s.TowerHp[t] <= spec.Damage * LaneSiegeRules.SpellTowerFactor) return 4f; // とどめ
                    return 0.05f + value * 0.4f;
                }
                float cluster = ClusterValue(s, player, lane, a.Y, spec.Splash);
                return cluster >= 4f ? 2.5f : cluster >= 2.5f ? 0.8f : 0.05f;
            }
            float depth = player == 0 ? a.Y : LaneSiegeRules.Length - a.Y;
            if (threat > 0.5f)
            {
                if (spec.BuildingsOnly) return 0.15f;
                // 守り：中間に出すのが基本
                float pos = Math.Abs(depth - 9f) < 0.1f ? 1f : Math.Abs(depth - 2f) < 0.1f ? 0.6f : 0.3f;
                return (1.5f + Math.Min(threat, 6f) * 0.25f) * pos;
            }
            if (mana < 8f) return 0.08f;
            // 攻め：塔が弱いレーンを選ぶ
            int en = 1 - player;
            float weak = 1f - Math.Max(0f, s.TowerHp[en * 3 + lane]) / LaneSiegeRules.SideTowerHp;
            float laneBonus = 1f + weak;
            if (kind == CardKind.Colossus) return Math.Abs(depth - 2f) < 0.1f ? 1.8f * laneBonus : 0.2f;
            if (spec.IsBuilding) return 0.1f;
            return (Math.Abs(depth - 15f) < 0.1f ? 1.2f : 0.3f) * laneBonus;
        }

        /// <summary>点数が最大の手（同点は rng で選ぶ）。</summary>
        public int Best(LaneSiegeState s, int player, ActionBuffer<LaneAction> legal, IRng rng)
        {
            int best = 0, ties = 0;
            float bestScore = float.MinValue;
            for (int i = 0; i < legal.Count; i++)
            {
                float sc = Score(s, player, legal[i]);
                if (sc > bestScore + 1e-6f) { bestScore = sc; best = i; ties = 1; }
                else if (Math.Abs(sc - bestScore) <= 1e-6f && rng.NextInt(++ties) == 0) best = i;
            }
            return best;
        }

        /// <summary>点数の <see cref="Sharpness"/> 乗に比例して選ぶ（ロールアウト用）。</summary>
        public int Choose(LaneSiegeState state, int player, ActionBuffer<LaneAction> legal, IRng rng)
        {
            float total = 0f;
            int n = Math.Min(legal.Count, scores.Length);
            for (int i = 0; i < n; i++)
            {
                float sc = Score(state, player, legal[i]);
                sc = Sharpness == 2f ? sc * sc : (float)Math.Pow(sc, Sharpness);
                scores[i] = sc;
                total += sc;
            }
            float r = rng.NextFloat() * total;
            for (int i = 0; i < n; i++)
            {
                r -= scores[i];
                if (r <= 0f) return i;
            }
            return n - 1;
        }
    }

    /// <summary>
    /// レーン攻城戦の評価器：事前確率は <see cref="LaneHeuristic"/> の点数、価値は手書きの方針で
    /// <see cref="RolloutDecisions"/> 周期だけ両者を進めてからの見積もり（短いロールアウト）。
    /// 実装はスレッドごとに作る。
    /// </summary>
    public sealed class LaneEvaluator : IEvaluator<LaneSiegeState, LaneAction>
    {
        private readonly LaneSiegeRules rules = new LaneSiegeRules();
        private readonly LaneHeuristic policy = new LaneHeuristic();
        private readonly ActionBuffer<LaneAction> legal = new ActionBuffer<LaneAction>(64);
        private readonly LaneAction[] joint = new LaneAction[2];
        private readonly float[] values = new float[2];

        /// <param name="rolloutDecisions">ロールアウトの周期数（0 なら局面の見積もりだけ）。</param>
        public LaneEvaluator(int rolloutDecisions = 12)
        {
            RolloutDecisions = rolloutDecisions;
        }

        /// <summary>ロールアウトの周期数。</summary>
        public int RolloutDecisions { get; }

        public void Evaluate(LaneSiegeState state, EvaluationContext<LaneAction> context, IRng rng)
        {
            for (int k = 0; k < context.ActivePlayerCount; k++)
            {
                int p = context.ActivePlayer(k);
                var acts = context.LegalActions(k);
                var pri = context.Priors(k);
                for (int i = 0; i < acts.Count; i++) pri[i] = LaneHeuristic.Score(state, p, acts[i]);
            }
            context.PriorsWritten = context.ActivePlayerCount > 0;
            EvaluateValue(state, context, rng);
        }

        /// <summary>価値だけを書く（事前確率はそのまま）。局面はロールアウトで書き換わる。</summary>
        public void EvaluateValue(LaneSiegeState state, EvaluationContext<LaneAction> context, IRng rng)
        {
            for (int step = 0; step < RolloutDecisions && !rules.IsTerminal(state); step++)
            {
                for (int p = 0; p < 2; p++)
                {
                    legal.Clear();
                    rules.GetLegalActions(state, p, legal);
                    joint[p] = legal[policy.Choose(state, p, legal, rng)];
                }
                rules.Step(state, joint, rng);
            }
            rules.GetReturns(state, values);
            context.Values[0] = values[0];
            context.Values[1] = values[1];
        }
    }

    /// <summary>
    /// 混合評価器：事前確率は学習済みのネット（など別の評価器）から取り、価値はネットの見積もりと
    /// 手書きの方針でのロールアウトの結果を <see cref="NetValueWeight"/> で混ぜる。
    /// ネットの方策は読む手を絞るのに役立つが、価値の見積もりはロールアウトより粗い、という場合に使う。実装はスレッドごとに作る。
    /// </summary>
    public sealed class MixedLaneEvaluator : IEvaluator<LaneSiegeState, LaneAction>
    {
        private readonly IEvaluator<LaneSiegeState, LaneAction> net;
        private readonly LaneEvaluator rollout;
        private readonly float[] netValues = new float[2];

        /// <param name="net">事前確率（と価値）を書く評価器。局面を書き換えないこと。</param>
        /// <param name="rolloutDecisions">ロールアウトの周期数。</param>
        /// <param name="netValueWeight">価値に占めるネットの見積もりの重み（0 ならロールアウトだけ、1 ならネットだけ）。</param>
        /// <param name="priorTemperature">ネットの事前確率をならす度合い T（1 でそのまま。大きいほど平らにして、確率の低い手も読ませる）。</param>
        /// <param name="heuristicPriorWeight">事前確率に占める <see cref="LaneHeuristic"/> の点数の重み（0 ならネットだけ）。</param>
        public MixedLaneEvaluator(IEvaluator<LaneSiegeState, LaneAction> net, int rolloutDecisions = 30, float netValueWeight = 0f,
            float priorTemperature = 1f, float heuristicPriorWeight = 0f)
        {
            this.net = net ?? throw new ArgumentNullException(nameof(net));
            if (netValueWeight < 0f || netValueWeight > 1f) throw new ArgumentOutOfRangeException(nameof(netValueWeight));
            if (!(priorTemperature > 0f)) throw new ArgumentOutOfRangeException(nameof(priorTemperature));
            if (heuristicPriorWeight < 0f || heuristicPriorWeight > 1f) throw new ArgumentOutOfRangeException(nameof(heuristicPriorWeight));
            rollout = new LaneEvaluator(rolloutDecisions);
            NetValueWeight = netValueWeight;
            PriorTemperature = priorTemperature;
            HeuristicPriorWeight = heuristicPriorWeight;
        }

        /// <summary>ネットの事前確率をならす度合い T。</summary>
        public float PriorTemperature { get; }

        /// <summary>事前確率に占める手書きの点数の重み。</summary>
        public float HeuristicPriorWeight { get; }

        /// <summary>価値に占めるネットの見積もりの重み。</summary>
        public float NetValueWeight { get; }

        /// <summary>ロールアウトの周期数。</summary>
        public int RolloutDecisions => rollout.RolloutDecisions;

        public void Evaluate(LaneSiegeState state, EvaluationContext<LaneAction> context, IRng rng)
        {
            net.Evaluate(state, context, rng);
            netValues[0] = context.Values[0];
            netValues[1] = context.Values[1];
            if (context.PriorsWritten && (PriorTemperature != 1f || HeuristicPriorWeight > 0f)) ReshapePriors(state, context);
            if (NetValueWeight >= 1f) return;
            rollout.EvaluateValue(state, context, rng);
            float w = NetValueWeight;
            context.Values[0] = w * netValues[0] + (1f - w) * context.Values[0];
            context.Values[1] = w * netValues[1] + (1f - w) * context.Values[1];
        }

        private void ReshapePriors(LaneSiegeState state, EvaluationContext<LaneAction> context)
        {
            float invT = 1f / PriorTemperature, h = HeuristicPriorWeight;
            for (int k = 0; k < context.ActivePlayerCount; k++)
            {
                int p = context.ActivePlayer(k);
                var acts = context.LegalActions(k);
                var pri = context.Priors(k);
                float sumNet = 0f, sumHeu = 0f;
                for (int i = 0; i < pri.Length; i++)
                {
                    float v = pri[i] > 0f ? (float)Math.Pow(pri[i], invT) : 0f;
                    pri[i] = v;
                    sumNet += v;
                    if (h > 0f) sumHeu += LaneHeuristic.Score(state, p, acts[i]);
                }
                if (sumNet <= 0f) sumNet = 1f;
                if (sumHeu <= 0f) sumHeu = 1f;
                for (int i = 0; i < pri.Length; i++)
                {
                    float net01 = pri[i] / sumNet;
                    pri[i] = h > 0f ? (1f - h) * net01 + h * LaneHeuristic.Score(state, p, acts[i]) / sumHeu : net01;
                }
            }
        }
    }

    /// <summary>試合の中で 1 席を操作するもの。毎ティック呼ばれ、このティックに出す行動を返す（出さなければ待つ）。</summary>
    public interface ILaneController
    {
        /// <summary>表示名。</summary>
        string Name { get; }

        /// <summary>試合の始めに呼ぶ。</summary>
        void Reset(int player, ulong seed);

        /// <summary>毎ティック呼ぶ。state は変更しない。</summary>
        LaneAction Tick(LaneSiegeState state);
    }

    /// <summary>周期の頭（<see cref="LaneSiegeRules.TicksPerDecision"/> ティックごと）に、その場の局面を見て即座に決める基準 AI。反応遅延なし。</summary>
    public sealed class InstantController : ILaneController
    {
        private readonly bool random;
        private readonly LaneSiegeRules rules = new LaneSiegeRules();
        private readonly LaneHeuristic heuristic = new LaneHeuristic();
        private readonly ActionBuffer<LaneAction> legal = new ActionBuffer<LaneAction>(64);
        private Xoshiro256 rng;
        private int player;

        private InstantController(bool random, string name)
        {
            this.random = random;
            Name = name;
        }

        /// <summary>合法手から一様に選ぶ。</summary>
        public static InstantController Random() => new InstantController(true, "random");

        /// <summary>手書きの方針で最善の手を選ぶ。</summary>
        public static InstantController Heuristic() => new InstantController(false, "heuristic");

        public string Name { get; }

        public void Reset(int player, ulong seed)
        {
            this.player = player;
            rng = new Xoshiro256(seed);
        }

        public LaneAction Tick(LaneSiegeState state)
        {
            if (state.Tick % LaneSiegeRules.TicksPerDecision != 0) return LaneAction.Wait;
            legal.Clear();
            rules.GetLegalActions(state, player, legal);
            int i = random ? rng.NextInt(legal.Count) : heuristic.Best(state, player, legal, rng);
            return legal[i];
        }
    }

    /// <summary>
    /// MCTS の AI。<see cref="RealtimeController{TState,TAction}"/> で毎ティック少しずつ読み、
    /// <see cref="RealtimeOptions.ThinkFrames"/> ティックごとに決める（決定点の局面に対して判断するので、その分の反応遅延がある）。
    /// 判断が出たティックに 1 回だけカードを出す。その時点で出せなくなっていれば（マナ不足など）古い判断として捨てる。
    /// <para>
    /// 評価器は既定で手書きの方針のロールアウト（<see cref="LaneEvaluator"/>）。学習済みのネット（<c>NeuralEvaluator</c>）も渡せる。
    /// 1 ティックの読みを <c>slicesPerTick</c> 回に分けると、ゲームループはティックの合間の描画フレームで <see cref="Slice"/> を呼んで
    /// 思考の負荷をならせる（ブラウザのような 1 スレッドの環境向け）。分けても判断の中身（局面・回数・シード）とタイミングは変わらない。
    /// </para>
    /// </summary>
    public sealed class MctsLaneController : ILaneController
    {
        private readonly SearchConfig config;
        private readonly int simulationsPerTick;
        private readonly int thinkTicks;
        private readonly int slicesPerTick;
        private readonly bool predict;
        private RealtimeController<LaneSiegeState, LaneAction> controller;
        private LaneAction pending;
        private bool hasPending;
        private int slicesDone;

        /// <param name="simulationsPerTick">1 ティックあたりのシミュレーション回数。</param>
        /// <param name="thinkTicks">1 回の判断にかけるティック数（= 反応遅延）。</param>
        /// <param name="predict">反応遅延の間の局面を予測して補償するか（双方が待つと仮定して進める）。</param>
        /// <param name="rolloutDecisions">評価器のロールアウトの周期数。</param>
        public MctsLaneController(int simulationsPerTick = 40, int thinkTicks = LaneSiegeRules.TicksPerDecision, bool predict = true, int rolloutDecisions = 30)
            : this(new LaneEvaluator(rolloutDecisions), simulationsPerTick, thinkTicks, predict, 1, $"mcts({simulationsPerTick * thinkTicks}/decision)")
        {
        }

        /// <summary>評価器を指定して作る（学習済みのネットで読むときなど）。</summary>
        /// <param name="evaluator">評価器（1 つのコントローラーで専有する）。</param>
        /// <param name="simulationsPerTick">1 ティックあたりのシミュレーション回数。</param>
        /// <param name="thinkTicks">1 回の判断にかけるティック数（= 反応遅延）。</param>
        /// <param name="predict">反応遅延の間の局面を予測して補償するか。</param>
        /// <param name="slicesPerTick">1 ティックの読みを何回に分けるか（1 以上。<see cref="Slice"/> の説明を参照）。</param>
        /// <param name="name">表示名（null なら回数から作る）。</param>
        public MctsLaneController(IEvaluator<LaneSiegeState, LaneAction> evaluator, int simulationsPerTick, int thinkTicks = LaneSiegeRules.TicksPerDecision,
            bool predict = true, int slicesPerTick = 1, string name = null)
        {
            if (simulationsPerTick < 1) throw new ArgumentOutOfRangeException(nameof(simulationsPerTick));
            if (thinkTicks < 1) throw new ArgumentOutOfRangeException(nameof(thinkTicks));
            if (slicesPerTick < 1 || slicesPerTick > simulationsPerTick) throw new ArgumentOutOfRangeException(nameof(slicesPerTick));
            Evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
            this.simulationsPerTick = simulationsPerTick;
            this.thinkTicks = thinkTicks;
            this.slicesPerTick = slicesPerTick;
            this.predict = predict;
            config = new SearchConfig
            {
                Budget = SearchBudget.Simulations(simulationsPerTick * thinkTicks),
                MaxDepth = 24,
                // 同時手番でも事前確率（手書きの方針やネット）を使う。Regret Matching より強い（20 戦で 20 勝 対 16 勝）
                SimultaneousSelection = SimultaneousSelection.DecoupledPuct,
            };
            Name = name ?? $"mcts({simulationsPerTick * thinkTicks}/decision)";
        }

        /// <summary>評価器。</summary>
        public IEvaluator<LaneSiegeState, LaneAction> Evaluator { get; }

        /// <summary>探索設定。</summary>
        public SearchConfig Config => config;

        public string Name { get; }

        /// <summary>判断の回数。</summary>
        public int Decisions => controller?.Decisions ?? 0;

        /// <summary>出せなくなっていて捨てた判断の数。</summary>
        public int Dropped { get; private set; }

        /// <summary>考え中か。</summary>
        public bool IsThinking => controller != null && controller.IsThinking;

        /// <summary>直前の判断の探索結果。</summary>
        public SearchResult<LaneAction> LastResult => controller?.LastResult;

        /// <summary>判断が出たティックに、その時点の局面（カードを出す前）と探索結果を受け取る（表示・説明用。null 可）。</summary>
        public Action<LaneSiegeState, SearchResult<LaneAction>> Thought { get; set; }

        public void Reset(int player, ulong seed)
        {
            var rules = new LaneSiegeRules();
            int perSlice = Math.Max(1, simulationsPerTick / slicesPerTick);
            controller = new RealtimeController<LaneSiegeState, LaneAction>(rules, Evaluator, config,
                new RealtimeOptions { Player = player, ThinkFrames = thinkTicks * slicesPerTick, SimulationsPerFrame = perSlice, Seed = seed },
                LaneAction.Wait);
            if (predict)
                controller.PredictState = s =>
                {
                    // 局面を取ったティックから数えて thinkTicks − 1 ティック後に判断が出て、そのティックにカードを出す
                    for (int t = 0; t < thinkTicks - 1 && !rules.IsTerminal(s); t++) LaneSiegeRules.AdvanceTick(s);
                    return s;
                };
            controller.Decided += r =>
            {
                if (!r.HasAction || r.BestAction.IsWait) return;
                pending = r.BestAction;
                hasPending = true;
            };
            hasPending = false;
            slicesDone = 0;
            Dropped = 0;
        }

        /// <summary>
        /// ティックの合間（前のティックを進めた後、次の <see cref="Tick"/> の前）に呼ぶと、次のティックの読みを 1 回分だけ先に進める。
        /// 1 ティックに <c>slicesPerTick − 1</c> 回まで効き、それ以上は何もしない。呼ばれなかった分は <see cref="Tick"/> がまとめて読む。
        /// 判断は常に <see cref="Tick"/> の中で出る。state は変更しない。
        /// </summary>
        public void Slice(LaneSiegeState state)
        {
            if (controller == null || slicesDone >= slicesPerTick - 1) return;
            slicesDone++;
            controller.Update(state);
        }

        public LaneAction Tick(LaneSiegeState state)
        {
            int before = controller.Decisions;
            for (; slicesDone < slicesPerTick; slicesDone++) controller.Update(state);
            slicesDone = 0;
            if (controller.Decisions != before) Thought?.Invoke(state, controller.LastResult);
            if (!hasPending) return LaneAction.Wait;
            hasPending = false;
            if (!LaneSiegeRules.CanApply(state, controller.Options.Player, pending))
            {
                Dropped++;
                return LaneAction.Wait;
            }
            return pending;
        }
    }

    /// <summary>試合の結果。</summary>
    public sealed class LaneMatchResult
    {
        /// <summary>勝者（0, 1、引き分けは −1）。</summary>
        public int Winner;
        /// <summary>席ごとの王冠（壊した塔の数）。</summary>
        public int Crowns0, Crowns1;
        /// <summary>終わったティック。</summary>
        public int Ticks;
        /// <summary>席ごとに出したカードの枚数。</summary>
        public int Played0, Played1;
    }

    /// <summary>1 ティックに起きたこと（記録・表示用）。</summary>
    public struct LaneTickEvent
    {
        /// <summary>両者が返した行動。</summary>
        public LaneAction Action0, Action1;
        /// <summary>実際に出したか（出せなければ false）。</summary>
        public bool Deployed0, Deployed1;
        /// <summary>出したカード（Deployed のときだけ意味がある）。</summary>
        public CardKind Card0, Card1;
    }

    /// <summary>ティック単位で試合を進める。</summary>
    public static class LaneMatch
    {
        /// <summary>
        /// 1 試合を行う。onTick は各ティックの後に呼ばれる（記録・表示用。null 可）。
        /// mirror なら両者の山札の順番を同じにする（席の有利不利を減らす）。
        /// </summary>
        public static LaneMatchResult Play(ILaneController p0, ILaneController p1, ulong seed,
            Action<LaneSiegeState, LaneTickEvent> onTick = null, bool mirror = true)
        {
            var rules = new LaneSiegeRules();
            var s = LaneSiegeState.Initial(new Xoshiro256(seed), mirror);
            p0.Reset(0, seed * 2 + 1);
            p1.Reset(1, seed * 2 + 2);
            while (!rules.IsTerminal(s))
            {
                var e = new LaneTickEvent { Action0 = p0.Tick(s), Action1 = p1.Tick(s) };
                e.Card0 = e.Action0.Card;
                e.Card1 = e.Action1.Card;
                LaneSiegeRules.DeployBoth(s, e.Action0, e.Action1, out e.Deployed0, out e.Deployed1);
                LaneSiegeRules.AdvanceTick(s);
                onTick?.Invoke(s, e);
            }
            Span<float> ret = stackalloc float[2];
            rules.GetReturns(s, ret);
            return new LaneMatchResult
            {
                Winner = ret[0] > 0 ? 0 : ret[0] < 0 ? 1 : -1,
                Crowns0 = s.Crowns(0),
                Crowns1 = s.Crowns(1),
                Ticks = s.Tick,
                Played0 = s.Played[0],
                Played1 = s.Played[1],
            };
        }
    }
}
