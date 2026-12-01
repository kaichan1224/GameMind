using System;
using System.Collections.Generic;

namespace GameMind.Explainability
{
    /// <summary>反実仮想の 1 つの仮定：名前と、局面の書き換え。</summary>
    public sealed class Hypothesis<TState>
    {
        /// <param name="label">仮定の名前（説明文にそのまま入る。例：「味方の HP が 40」）。</param>
        /// <param name="edit">局面の書き換え。元の局面の複製に適用される。</param>
        public Hypothesis(string label, Action<TState> edit)
        {
            Label = label ?? throw new ArgumentNullException(nameof(label));
            Edit = edit ?? throw new ArgumentNullException(nameof(edit));
        }

        /// <summary>仮定の名前。</summary>
        public string Label { get; }

        /// <summary>局面の書き換え。</summary>
        public Action<TState> Edit { get; }

        public override string ToString() => Label;
    }

    /// <summary>1 つの仮定について、元の探索と書き換え後の探索を比べた結果。</summary>
    public sealed class CounterfactualResult<TAction>
    {
        internal CounterfactualResult() { }

        /// <summary>仮定の名前（なければ空文字列）。</summary>
        public string Label { get; internal set; }

        /// <summary>元の局面の探索結果。</summary>
        public SearchResult<TAction> Original { get; internal set; }

        /// <summary>書き換えた局面の探索結果。</summary>
        public SearchResult<TAction> Modified { get; internal set; }

        /// <summary>最善手（または行動するかどうか）が変わったか。</summary>
        public bool BestActionChanged { get; internal set; }

        /// <summary>元の最善手。</summary>
        public TAction OriginalBestAction => Original.BestAction;

        /// <summary>書き換え後の最善手。</summary>
        public TAction ModifiedBestAction => Modified.BestAction;

        /// <summary>元の局面の推定勝率。</summary>
        public float OriginalWinRate { get; internal set; }

        /// <summary>書き換え後の局面の推定勝率。</summary>
        public float ModifiedWinRate { get; internal set; }

        /// <summary>推定勝率の変化（書き換え後 − 元）。</summary>
        public float WinRateChange => ModifiedWinRate - OriginalWinRate;

        /// <summary>元の最善手の、書き換え後の局面での推定勝率（合法でないか未訪問なら NaN）。</summary>
        public float OriginalActionModifiedWinRate { get; internal set; }

        /// <summary>書き換え後の最善手の推定勝率と、元の最善手の推定勝率の差（書き換え後の局面で。比べられなければ NaN）。</summary>
        public float ModifiedAdvantageOverOriginalAction { get; internal set; }

        public override string ToString() =>
            $"{Label}: {Original.BestAction} -> {Modified.BestAction}{(BestActionChanged ? " (changed)" : "")}, win {OriginalWinRate:P1} -> {ModifiedWinRate:P1}";
    }

    /// <summary>複数の仮定をまとめて試した結果。</summary>
    public sealed class CounterfactualReport<TAction>
    {
        internal CounterfactualReport() { }

        /// <summary>視点プレイヤー。</summary>
        public int Player { get; internal set; }

        /// <summary>元の局面の探索結果。</summary>
        public SearchResult<TAction> Original { get; internal set; }

        /// <summary>仮定ごとの結果（渡した順）。</summary>
        public IReadOnlyList<CounterfactualResult<TAction>> Results { get; internal set; }

        /// <summary>
        /// 判断（最善手）を変えた仮定。推定勝率の変化が大きい順。ほぼ互角の手の入れ替わり
        /// （<see cref="Counterfactual{TState,TAction}.MinDecisiveAdvantage"/> 未満）は除く。
        /// </summary>
        public IReadOnlyList<CounterfactualResult<TAction>> Decisive { get; internal set; }

        /// <summary>
        /// 最も影響の大きい仮定：判断を変えたものがあればその先頭、なければ推定勝率の変化の絶対値が最大のもの（仮定がなければ null）。
        /// </summary>
        public CounterfactualResult<TAction> MostInfluential { get; internal set; }
    }

    /// <summary>
    /// 階層 3：反実仮想。局面を書き換えて実際に探索し直し、最善手と価値の変化を比べる。
    /// 「その要素が違ったら判断は変わるか」を確かめる、最もコストが高く最も信頼できる説明。
    /// <para>
    /// 元の局面は変更しない（書き換えはルールの <see cref="IGameRules{TState,TAction}.Clone"/> で作った複製に行う）。
    /// 元の探索と仮定の探索は同じシードで行うので、差は書き換えだけから生じる。
    /// 探索には専用のエージェント（木の再利用なし）を使うので、ゲームで使っている AI の状態は変わらない。
    /// </para>
    /// </summary>
    public sealed class Counterfactual<TState, TAction>
    {
        private readonly IGameRules<TState, TAction> rules;
        private readonly Func<TState, int, ulong, SearchResult<TAction>> search;

        /// <summary>専用の <see cref="MctsAgent{TState,TAction}"/> で探索する。config は複製され、木の再利用は無効にされる。</summary>
        public Counterfactual(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator, SearchConfig config = null)
        {
            this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
            if (evaluator == null) throw new ArgumentNullException(nameof(evaluator));
            var c = (config ?? new SearchConfig()).Clone();
            c.ReuseTree = false;
            var agent = new MctsAgent<TState, TAction>(rules, evaluator, c);
            search = agent.Search;
        }

        /// <summary>任意の探索関数（局面, 視点プレイヤー, シード → 結果）で探索する。関数は局面を変更してはいけない。</summary>
        public Counterfactual(IGameRules<TState, TAction> rules, Func<TState, int, ulong, SearchResult<TAction>> search)
        {
            this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
            this.search = search ?? throw new ArgumentNullException(nameof(search));
        }

        /// <summary>
        /// 「判断を変えた要素」とみなす、書き換え後の局面での「新しい最善手 − 元の最善手」の推定勝率差の下限（既定 0.01 = 1pt）。
        /// ほぼ互角の 2 手が入れ替わっただけの仮定を決め手として挙げないため。最善手が変わったかどうか（<see cref="CounterfactualResult{TAction}.BestActionChanged"/>）には影響しない。
        /// 比べられない（元の最善手が書き換え後に合法でない・未訪問）ときは、変わっていれば決め手とみなす。
        /// </summary>
        public float MinDecisiveAdvantage { get; set; } = 0.01f;

        /// <summary>局面をそのまま探索する（元の探索）。</summary>
        public SearchResult<TAction> Search(TState state, int player, ulong seed = 0) => search(state, player, seed);

        /// <summary>元の局面と、edit で書き換えた局面を探索して比べる。</summary>
        public CounterfactualResult<TAction> Run(TState state, int player, Action<TState> edit, ulong seed = 0, string label = null)
        {
            var original = search(state, player, seed);
            return Compare(original, state, player, edit, seed, label);
        }

        /// <summary>探索済みの元の結果 original と、edit で書き換えた局面の探索を比べる（original は同じ seed で探索したもの）。</summary>
        public CounterfactualResult<TAction> Compare(SearchResult<TAction> original, TState state, int player, Action<TState> edit, ulong seed = 0, string label = null)
        {
            if (original == null) throw new ArgumentNullException(nameof(original));
            if (edit == null) throw new ArgumentNullException(nameof(edit));
            var copy = rules.Clone(state);
            edit(copy);
            var modified = search(copy, player, seed);
            return Build(label ?? string.Empty, original, modified);
        }

        /// <summary>複数の仮定を試し、判断を変えた仮定を報告する。元の局面の探索は 1 回だけ行う。</summary>
        public CounterfactualReport<TAction> RunMany(TState state, int player, IReadOnlyList<Hypothesis<TState>> hypotheses, ulong seed = 0)
        {
            if (hypotheses == null) throw new ArgumentNullException(nameof(hypotheses));
            var original = search(state, player, seed);
            var results = new List<CounterfactualResult<TAction>>(hypotheses.Count);
            for (int i = 0; i < hypotheses.Count; i++)
            {
                var h = hypotheses[i];
                results.Add(Compare(original, state, player, h.Edit, seed, h.Label));
            }
            return BuildReport(player, original, results, MinDecisiveAdvantage);
        }

        internal static CounterfactualReport<TAction> BuildReport(int player, SearchResult<TAction> original, List<CounterfactualResult<TAction>> results, float minAdvantage)
        {
            var decisive = new List<CounterfactualResult<TAction>>();
            for (int i = 0; i < results.Count; i++)
            {
                var r = results[i];
                if (!r.BestActionChanged) continue;
                float adv = r.ModifiedAdvantageOverOriginalAction;
                if (float.IsNaN(adv) || adv >= minAdvantage) decisive.Add(r);
            }
            // 安定な並べ替え（変化が同じなら渡した順）
            var keyed = new List<KeyValuePair<int, CounterfactualResult<TAction>>>(decisive.Count);
            for (int i = 0; i < decisive.Count; i++) keyed.Add(new KeyValuePair<int, CounterfactualResult<TAction>>(i, decisive[i]));
            keyed.Sort((a, b) =>
            {
                int c = Math.Abs(b.Value.WinRateChange).CompareTo(Math.Abs(a.Value.WinRateChange));
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            decisive.Clear();
            for (int i = 0; i < keyed.Count; i++) decisive.Add(keyed[i].Value);

            CounterfactualResult<TAction> most = decisive.Count > 0 ? decisive[0] : null;
            if (most == null)
            {
                for (int i = 0; i < results.Count; i++)
                {
                    if (most == null || Math.Abs(results[i].WinRateChange) > Math.Abs(most.WinRateChange)) most = results[i];
                }
            }
            return new CounterfactualReport<TAction>
            {
                Player = player,
                Original = original,
                Results = results,
                Decisive = decisive,
                MostInfluential = most,
            };
        }

        internal static CounterfactualResult<TAction> Build(string label, SearchResult<TAction> original, SearchResult<TAction> modified)
        {
            var cmp = EqualityComparer<TAction>.Default;
            bool changed = original.HasAction != modified.HasAction
                || (original.HasAction && !cmp.Equals(original.BestAction, modified.BestAction));
            float origInModified = float.NaN, modifiedBest = float.NaN;
            if (original.HasAction && modified.HasAction && modified.Actions != null)
            {
                for (int i = 0; i < modified.Actions.Count; i++)
                {
                    var a = modified.Actions[i];
                    bool searched = a.Visits > 0 || a.Proof != ProofStatus.Unknown;
                    if (cmp.Equals(a.Action, original.BestAction) && searched) origInModified = SearchExplainer.WinRateOf(a);
                    if (cmp.Equals(a.Action, modified.BestAction) && searched) modifiedBest = SearchExplainer.WinRateOf(a);
                }
            }
            return new CounterfactualResult<TAction>
            {
                Label = label,
                Original = original,
                Modified = modified,
                BestActionChanged = changed,
                OriginalWinRate = original.RootWinRate,
                ModifiedWinRate = modified.RootWinRate,
                OriginalActionModifiedWinRate = origInModified,
                ModifiedAdvantageOverOriginalAction = float.IsNaN(origInModified) || float.IsNaN(modifiedBest) ? float.NaN : modifiedBest - origInModified,
            };
        }
    }

    /// <summary>反実仮想の作成補助。</summary>
    public static class Counterfactual
    {
        /// <summary>
        /// 専用のエージェントで、元の局面と edit で書き換えた局面を探索して比べる。
        /// </summary>
        public static CounterfactualResult<TAction> Run<TState, TAction>(IGameRules<TState, TAction> rules, IEvaluator<TState, TAction> evaluator,
            SearchConfig config, TState state, int player, Action<TState> edit, ulong seed = 0, string label = null)
        {
            return new Counterfactual<TState, TAction>(rules, evaluator, config).Run(state, player, edit, seed, label);
        }

        /// <summary>
        /// ゲームで使っているエージェント agent で探索して比べる。agent が木を再利用する設定（<see cref="SearchConfig.ReuseTree"/>）だと、
        /// 説明のための探索が AI の状態を変えてしまうので例外にする（その場合は評価器と設定を渡す版を使う）。
        /// </summary>
        public static CounterfactualResult<TAction> Run<TState, TAction>(MctsAgent<TState, TAction> agent, IGameRules<TState, TAction> rules,
            TState state, int player, Action<TState> edit, ulong seed = 0, string label = null)
        {
            if (agent == null) throw new ArgumentNullException(nameof(agent));
            if (agent.Config.ReuseTree)
                throw new InvalidOperationException("The agent reuses its tree; searching for a counterfactual would change its state. Use a dedicated Counterfactual with the evaluator and config instead.");
            return new Counterfactual<TState, TAction>(rules, agent.Search).Run(state, player, edit, seed, label);
        }
    }
}
