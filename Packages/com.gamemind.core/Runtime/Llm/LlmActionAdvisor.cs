using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GameMind.Neural;

namespace GameMind.Llm
{
    /// <summary>
    /// 局面と行動を LLM 向けの文章にする（ゲームごとに実装する）。合法性の判定はルールの仕事で、LLM には任せない。
    /// </summary>
    public interface IActionCodec<TState, TAction>
    {
        /// <summary>player から見た局面の説明（隠し情報は player に見えるものだけ）。</summary>
        string DescribeState(TState state, int player);

        /// <summary>行動の短い表記（<see cref="TryParseAction"/> で読み戻せる形。例："e4"、"angle=38.5 power=0.72"）。</summary>
        string FormatAction(TAction action);

        /// <summary>LLM が書いた行動を読む。state で player に合法な手として読めたときだけ true。</summary>
        bool TryParseAction(TState state, int player, string text, out TAction action);
    }

    /// <summary>重みつきの行動。</summary>
    public readonly struct WeightedAction<TAction>
    {
        public WeightedAction(TAction action, float weight)
        {
            Action = action;
            Weight = weight;
        }

        /// <summary>行動。</summary>
        public TAction Action { get; }

        /// <summary>重み（助言の中で合計 1）。</summary>
        public float Weight { get; }

        public override string ToString() => $"{Action}: {Weight:F3}";
    }

    /// <summary>LLM の助言：候補への重みと、候補になかった提案の手。</summary>
    public sealed class LlmAdvice<TAction>
    {
        public LlmAdvice(int player, IReadOnlyList<WeightedAction<TAction>> actions, int proposedCount, string rationale)
        {
            Player = player;
            Actions = actions;
            ProposedCount = proposedCount;
            Rationale = rationale ?? "";
        }

        /// <summary>助言の対象のプレイヤー。</summary>
        public int Player { get; }

        /// <summary>重みつきの手（合計 1、重みの降順）。候補への重みと提案の手を含む。</summary>
        public IReadOnlyList<WeightedAction<TAction>> Actions { get; }

        /// <summary><see cref="Actions"/> のうち、渡した候補になく LLM が新しく提案した手の数。</summary>
        public int ProposedCount { get; }

        /// <summary>LLM が述べた理由（説明やログに使う）。</summary>
        public string Rationale { get; }

        /// <summary>action の重み（助言になければ 0）。割り当てなし。</summary>
        public float WeightOf(TAction action, EqualityComparer<TAction> eq)
        {
            for (int i = 0; i < Actions.Count; i++)
                if (eq.Equals(Actions[i].Action, action)) return Actions[i].Weight;
            return 0f;
        }
    }

    /// <summary>
    /// 局面ごとの助言の置き場。書き込み（LLM の応答が届いたとき、まれ）はコピーオンライトで、
    /// 読み出し（探索のホットパス）はロックなし・割り当てなし。キーは局面のハッシュとプレイヤー。
    /// </summary>
    public sealed class LlmAdviceStore<TState, TAction>
    {
        private readonly Func<TState, ulong> hash;
        private readonly object gate = new object();
        private volatile Dictionary<ulong, LlmAdvice<TAction>> map = new Dictionary<ulong, LlmAdvice<TAction>>();

        /// <param name="hash">局面のハッシュ。同じ局面に同じ値を返すこと（<see cref="IStateHasher{TState}"/> があればそれを使う）。</param>
        public LlmAdviceStore(Func<TState, ulong> hash)
        {
            this.hash = hash ?? throw new ArgumentNullException(nameof(hash));
        }

        /// <summary>ルールの <see cref="IStateHasher{TState}"/> を使う。</summary>
        public static LlmAdviceStore<TState, TAction> FromHasher(IStateHasher<TState> hasher)
        {
            if (hasher == null) throw new ArgumentNullException(nameof(hasher));
            return new LlmAdviceStore<TState, TAction>(hasher.Hash);
        }

        /// <summary>記録している助言の数。</summary>
        public int Count => map.Count;

        /// <summary>助言を記録する（同じ局面・プレイヤーは上書き）。</summary>
        public void Put(TState state, LlmAdvice<TAction> advice)
        {
            if (advice == null) throw new ArgumentNullException(nameof(advice));
            ulong key = Key(hash(state), advice.Player);
            lock (gate)
            {
                var next = new Dictionary<ulong, LlmAdvice<TAction>>(map);
                next[key] = advice;
                map = next;
            }
        }

        /// <summary>局面・プレイヤーの助言を探す。記録が空なら局面のハッシュも計算しない。</summary>
        public bool TryGet(TState state, int player, out LlmAdvice<TAction> advice)
        {
            var m = map;
            if (m.Count == 0)
            {
                advice = null;
                return false;
            }
            return m.TryGetValue(Key(hash(state), player), out advice);
        }

        /// <summary>すべて消す（対局の終わりなど）。</summary>
        public void Clear()
        {
            lock (gate) map = new Dictionary<ulong, LlmAdvice<TAction>>();
        }

        private static ulong Key(ulong h, int player) => unchecked(h ^ ((ulong)(player + 1) * 0x9E3779B97F4A7C15UL));
    }

    /// <summary>
    /// LLM に局面と候補の手を見せ、有望な手への重みと新しい候補の提案を受け取る。結果は <see cref="Store"/> に置かれ、
    /// <see cref="LlmPriorEvaluator{TState,TAction}"/>（事前確率への混合）と <see cref="AdvisedRules{TState,TAction}"/>（候補の追加）が使う。
    /// <para>
    /// 探索は助言を待たない。相手の手番中・演出中など、時間のあるときに <see cref="AdviseAsync"/> を呼んでおく。
    /// 失敗（通信・解析・断り）は null を返し、探索はそのまま評価器だけで動く。
    /// </para>
    /// </summary>
    public sealed class LlmActionAdvisor<TState, TAction>
    {
        private const string Schema =
            "{\"type\":\"object\",\"properties\":{" +
            "\"rationale\":{\"type\":\"string\"}," +
            "\"ranking\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"integer\"},\"weight\":{\"type\":\"number\"}},\"required\":[\"id\",\"weight\"],\"additionalProperties\":false}}," +
            "\"proposals\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"action\":{\"type\":\"string\"},\"weight\":{\"type\":\"number\"}},\"required\":[\"action\",\"weight\"],\"additionalProperties\":false}}" +
            "},\"required\":[\"rationale\",\"ranking\",\"proposals\"],\"additionalProperties\":false}";

        private readonly ILlmClient client;
        private readonly IGameRules<TState, TAction> rules;
        private readonly IActionCodec<TState, TAction> codec;
        private readonly EqualityComparer<TAction> eq = EqualityComparer<TAction>.Default;

        /// <param name="client">LLM。</param>
        /// <param name="rules">ルール（候補を省略したときの合法手）。</param>
        /// <param name="codec">局面と行動の文章化。</param>
        /// <param name="gameDescription">ゲームのルールと目的の短い説明（system に入る）。</param>
        /// <param name="store">助言の置き場。</param>
        public LlmActionAdvisor(ILlmClient client, IGameRules<TState, TAction> rules, IActionCodec<TState, TAction> codec,
            string gameDescription, LlmAdviceStore<TState, TAction> store)
        {
            this.client = client ?? throw new ArgumentNullException(nameof(client));
            this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
            this.codec = codec ?? throw new ArgumentNullException(nameof(codec));
            GameDescription = gameDescription ?? "";
            Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        /// <summary>ゲームの説明。</summary>
        public string GameDescription { get; }

        /// <summary>助言の置き場。</summary>
        public LlmAdviceStore<TState, TAction> Store { get; }

        /// <summary>LLM に見せる候補の最大数（多すぎると読みにくく、料金も増える）。</summary>
        public int MaxCandidates { get; set; } = 40;

        /// <summary>候補にない手の提案を受け付けるか（連続値の行動で、LLM に具体的な値を出させるとき）。</summary>
        public bool AllowProposals { get; set; } = true;

        /// <summary>受け付ける提案の最大数。</summary>
        public int MaxProposals { get; set; } = 4;

        /// <summary>モデル名（null ならクライアントの既定）。</summary>
        public string Model { get; set; }

        /// <summary>出力の最大トークン数。</summary>
        public int MaxTokens { get; set; } = 2000;

        /// <summary>直前の失敗の理由（成功なら null）。</summary>
        public string LastError { get; private set; }

        /// <summary>
        /// 助言を求め、成功したら <see cref="Store"/> に置いて返す。失敗したら null（理由は <see cref="LastError"/>）。
        /// </summary>
        /// <param name="state">局面（変更しない）。</param>
        /// <param name="player">助言を受けるプレイヤー。</param>
        /// <param name="candidates">候補の手。null なら合法手。</param>
        /// <param name="situation">補足（方針・相手の傾向など、任意）。</param>
        /// <param name="cancellationToken">取り消し（取り消しの例外だけは呼び出し元に伝える）。</param>
        public async Task<LlmAdvice<TAction>> AdviseAsync(TState state, int player, IReadOnlyList<TAction> candidates = null,
            string situation = null, CancellationToken cancellationToken = default)
        {
            var cands = Candidates(state, player, candidates);
            var request = BuildRequest(state, player, cands, situation);
            try
            {
                var r = await client.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
                if (r.IsIncomplete) throw new LlmException("incomplete response (" + r.StopReason + ")");
                var advice = Parse(r.Text, state, player, cands);
                Store.Put(state, advice);
                LastError = null;
                return advice;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                return null;
            }
        }

        /// <summary>LLM に見せる候補（候補を省略したときは合法手、最大 <see cref="MaxCandidates"/> 個）。</summary>
        public List<TAction> Candidates(TState state, int player, IReadOnlyList<TAction> candidates)
        {
            var list = new List<TAction>();
            if (candidates != null)
            {
                for (int i = 0; i < candidates.Count && list.Count < MaxCandidates; i++) list.Add(candidates[i]);
                return list;
            }
            var buf = new ActionBuffer<TAction>(64);
            rules.GetLegalActions(state, player, buf);
            for (int i = 0; i < buf.Count && list.Count < MaxCandidates; i++) list.Add(buf[i]);
            return list;
        }

        /// <summary>送る要求を組み立てる（送らない）。</summary>
        public LlmRequest BuildRequest(TState state, int player, IReadOnlyList<TAction> candidates, string situation = null)
        {
            var system = new StringBuilder();
            system.Append("あなたはゲームの強いプレイヤーで、探索 AI に「どの手を優先して読むべきか」を助言します。\n");
            system.Append("ユーザーから局面と候補の手（id つき）が渡されます。\n");
            system.Append("- ranking には有望な候補の id と重み（0〜1、大きいほど有望）を入れる。見込みのない候補は入れなくてよい。\n");
            system.Append("- proposals には、候補にないがより良いと考える手を、候補と同じ表記で入れる（許されない場合は空配列）。\n");
            system.Append("- rationale には判断の理由を 1〜2 文で書く。\n");
            system.Append("- 最終的な判断は探索が行う。確信がなければ重みを均等に近づける。\n");
            if (GameDescription.Length > 0) system.Append("\nゲームの説明:\n").Append(GameDescription).Append('\n');
            system.Append("\n出力は次の JSON Schema に従う JSON だけ:\n").Append(Schema).Append('\n');

            var user = new StringBuilder();
            user.Append("あなたが助言するプレイヤー: ").Append(player.ToString(CultureInfo.InvariantCulture)).Append('\n');
            user.Append("局面:\n").Append(codec.DescribeState(state, player)).Append('\n');
            if (!string.IsNullOrEmpty(situation)) user.Append("補足: ").Append(situation).Append('\n');
            user.Append("候補の手:\n");
            for (int i = 0; i < candidates.Count; i++)
                user.Append(i.ToString(CultureInfo.InvariantCulture)).Append(": ").Append(codec.FormatAction(candidates[i])).Append('\n');
            user.Append(AllowProposals
                ? "候補にない手の提案: 最大 " + MaxProposals.ToString(CultureInfo.InvariantCulture) + " 個まで可\n"
                : "候補にない手の提案: 不可（proposals は空配列）\n");

            return new LlmRequest { Model = Model, System = system.ToString(), User = user.ToString(), MaxTokens = MaxTokens, JsonSchema = Schema, Purpose = "advise" };
        }

        /// <summary>
        /// 応答を読む。範囲外の id・読めない提案・合法でない提案は捨て、重みを合計 1 に正規化する。有効な手が 1 つもなければ <see cref="LlmException"/>。
        /// </summary>
        public LlmAdvice<TAction> Parse(string text, TState state, int player, IReadOnlyList<TAction> candidates)
        {
            var o = LlmJson.ParseObject(text);
            var acts = new List<TAction>();
            var weights = new List<float>();
            int proposed = 0;

            var ranking = o.Get("ranking");
            if (ranking != null && ranking.Kind == JsonKind.Array)
            {
                for (int i = 0; i < ranking.Count; i++)
                {
                    var item = ranking[i];
                    if (item.Kind != JsonKind.Object) continue;
                    var idv = item.Get("id");
                    var wv = item.Get("weight");
                    if (idv == null || idv.Kind != JsonKind.Number || wv == null || wv.Kind != JsonKind.Number) continue;
                    double id = idv.NumberValue;
                    if (id < 0 || id >= candidates.Count || id != Math.Floor(id)) continue;
                    Accumulate(acts, weights, candidates[(int)id], (float)wv.NumberValue);
                }
            }

            var proposals = o.Get("proposals");
            if (AllowProposals && proposals != null && proposals.Kind == JsonKind.Array)
            {
                for (int i = 0; i < proposals.Count && proposed < MaxProposals; i++)
                {
                    var item = proposals[i];
                    if (item.Kind != JsonKind.Object) continue;
                    var av = item.Get("action");
                    var wv = item.Get("weight");
                    if (av == null || av.Kind != JsonKind.String || wv == null || wv.Kind != JsonKind.Number) continue;
                    if (!codec.TryParseAction(state, player, av.StringValue, out var a)) continue;
                    bool isNew = IndexOf(acts, a) < 0 && !Contains(candidates, a);
                    Accumulate(acts, weights, a, (float)wv.NumberValue);
                    if (isNew) proposed++;
                }
            }

            float sum = 0f;
            for (int i = 0; i < weights.Count; i++) sum += weights[i];
            if (acts.Count == 0 || !(sum > 0f)) throw new LlmException("the advice contains no usable action");

            var list = new List<WeightedAction<TAction>>(acts.Count);
            for (int i = 0; i < acts.Count; i++) list.Add(new WeightedAction<TAction>(acts[i], weights[i] / sum));
            list.Sort((a, b) => b.Weight.CompareTo(a.Weight));
            return new LlmAdvice<TAction>(player, list, proposed, o.GetString("rationale", ""));
        }

        private void Accumulate(List<TAction> acts, List<float> weights, TAction a, float w)
        {
            if (!(w > 0f) || float.IsInfinity(w)) return;
            w = Math.Min(w, 1f);
            int idx = IndexOf(acts, a);
            if (idx >= 0) weights[idx] = Math.Max(weights[idx], w);
            else
            {
                acts.Add(a);
                weights.Add(w);
            }
        }

        private int IndexOf(List<TAction> acts, TAction a)
        {
            for (int i = 0; i < acts.Count; i++)
                if (eq.Equals(acts[i], a)) return i;
            return -1;
        }

        private bool Contains(IReadOnlyList<TAction> list, TAction a)
        {
            for (int i = 0; i < list.Count; i++)
                if (eq.Equals(list[i], a)) return true;
            return false;
        }
    }

    /// <summary>
    /// 評価器のデコレータ：<see cref="LlmAdviceStore{TState,TAction}"/> に助言がある局面では、事前確率を
    /// p = (1 − w)·p_評価器 + w·p_LLM に置き換える。助言のない局面では元の評価器そのまま（助言の記録が空なら追加の計算もない）。
    /// 価値は変えない。探索の判断は読みで決まり、LLM は「どこを先に読むか」にだけ影響する。
    /// </summary>
    public sealed class LlmPriorEvaluator<TState, TAction> : IEvaluator<TState, TAction>
    {
        private readonly IEvaluator<TState, TAction> inner;
        private readonly LlmAdviceStore<TState, TAction> store;
        private readonly EqualityComparer<TAction> eq = EqualityComparer<TAction>.Default;
        private LlmAdvice<TAction>[] found = new LlmAdvice<TAction>[4];

        public LlmPriorEvaluator(IEvaluator<TState, TAction> inner, LlmAdviceStore<TState, TAction> store, float weight = 0.3f)
        {
            this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            Weight = weight;
        }

        /// <summary>LLM の重み w（0〜1）。</summary>
        public float Weight { get; set; }

        /// <summary>助言を使った回数（確認用）。</summary>
        public int AppliedCount { get; private set; }

        public void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)
        {
            // 評価器は state を書き換えてよいので、助言は先に引く
            int n = context.ActivePlayerCount;
            bool any = false;
            if (store.Count > 0 && Weight > 0f)
            {
                if (found.Length < n) found = new LlmAdvice<TAction>[n];
                for (int k = 0; k < n; k++)
                {
                    store.TryGet(state, context.ActivePlayer(k), out found[k]);
                    any |= found[k] != null;
                }
            }

            inner.Evaluate(state, context, rng);
            if (!any) return;

            float w = Math.Min(1f, Weight);
            bool basePriors = context.PriorsWritten;
            for (int k = 0; k < n; k++)
            {
                var advice = found[k];
                found[k] = null;
                var acts = context.LegalActions(k);
                var pri = context.Priors(k);
                int count = acts.Count;
                if (count == 0) continue;

                float baseSum = 0f;
                if (basePriors)
                    for (int i = 0; i < count; i++) baseSum += pri[i] > 0f ? pri[i] : 0f;
                float llmSum = 0f;
                if (advice != null)
                    for (int i = 0; i < count; i++) llmSum += advice.WeightOf(acts[i], eq);

                for (int i = 0; i < count; i++)
                {
                    float b = basePriors && baseSum > 0f ? Math.Max(0f, pri[i]) / baseSum : 1f / count;
                    float l = llmSum > 0f ? advice.WeightOf(acts[i], eq) / llmSum : b;
                    pri[i] = (1f - w) * b + w * l;
                }
                if (llmSum > 0f) AppliedCount++;
            }
            context.PriorsWritten = true;
        }
    }

    /// <summary>
    /// ルールのデコレータ：<see cref="LlmAdviceStore{TState,TAction}"/> にある助言の手（LLM の提案を含む）を、
    /// <see cref="IActionSampler{TState,TAction}"/> の候補の先頭に加える。残りは元のルールのサンプラー（なければ合法手）で埋める。
    /// 連続値の行動で LLM に具体的な値（「仰角 38°、強さ 0.7」など）を提案させるときに使う。
    /// <para>元のルールの拡張（<see cref="IStateHasher{TState}"/>・<see cref="IChanceOutcomes{TState,TAction}"/>・<see cref="ISolverHints{TState,TAction}"/> など）は
    /// <see cref="IRuleExtensionSource"/> を通して探索にそのまま見せる。</para>
    /// </summary>
    public sealed class AdvisedRules<TState, TAction> : IGameRules<TState, TAction>, IActionSampler<TState, TAction>, IRuleExtensionSource
    {
        private readonly IGameRules<TState, TAction> inner;
        private readonly IActionSampler<TState, TAction> innerSampler;
        private readonly LlmAdviceStore<TState, TAction> store;
        private readonly EqualityComparer<TAction> eq = EqualityComparer<TAction>.Default;

        public AdvisedRules(IGameRules<TState, TAction> inner, LlmAdviceStore<TState, TAction> store)
        {
            this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            innerSampler = inner as IActionSampler<TState, TAction>;
        }

        /// <summary>中のルール（拡張インターフェースの探し先）。</summary>
        public object ExtensionSource => inner;

        /// <summary>候補のうち、助言の手に使う割合の上限（0〜1）。</summary>
        public float MaxAdvisedFraction { get; set; } = 0.5f;

        public int PlayerCount => inner.PlayerCount;

        public TState Clone(TState state) => inner.Clone(state);

        public void GetActivePlayers(TState state, ActionBuffer<int> result) => inner.GetActivePlayers(state, result);

        public void GetLegalActions(TState state, int player, ActionBuffer<TAction> result) => inner.GetLegalActions(state, player, result);

        public void Step(TState state, ReadOnlySpan<TAction> jointAction, IRng rng) => inner.Step(state, jointAction, rng);

        public bool IsTerminal(TState state) => inner.IsTerminal(state);

        public void GetReturns(TState state, Span<float> result) => inner.GetReturns(state, result);

        public TState Determinize(TState state, int observer, IRng rng) => inner.Determinize(state, observer, rng);

        public void SampleActions(TState state, int player, int count, IRng rng, ActionBuffer<TAction> result)
        {
            int start = result.Count;
            if (store.TryGet(state, player, out var advice))
            {
                int max = Math.Max(1, (int)(count * MaxAdvisedFraction));
                for (int i = 0; i < advice.Actions.Count && i < max; i++) result.Add(advice.Actions[i].Action);
            }
            int advised = result.Count;
            int rest = count - (advised - start);
            if (rest <= 0) return;
            if (innerSampler != null) innerSampler.SampleActions(state, player, rest, rng, result);
            else inner.GetLegalActions(state, player, result); // 列挙できる手は数を切り詰めずにすべて使う
            if (advised == start) return;

            // 助言の手と同じ手を後ろから除く（同じ手が 2 本の枝になると、訪問と事前確率が分かれてしまう）
            int w = advised;
            for (int i = advised; i < result.Count; i++)
            {
                var a = result[i];
                bool dup = false;
                for (int j = start; j < advised; j++)
                {
                    if (eq.Equals(result[j], a))
                    {
                        dup = true;
                        break;
                    }
                }
                if (dup) continue;
                if (w != i) result[w] = a;
                w++;
            }
            result.Truncate(w);
        }
    }
}
