using System;
using System.Collections.Generic;
using System.Linq;
using GameMind.Explainability;
using GameMind.Llm;
using GameMind.Training;

namespace GameMind.Cli
{
    /// <summary>
    /// <c>gamemind explain --audit</c>：場面集の各局面で説明の質を確かめる。
    /// <list type="bullet">
    /// <item>照合：定型文の数値と手の名前が探索の事実にあるか（<see cref="NarrationVerifier"/>）。</item>
    /// <item>安定：別のシードで探索し直しても同じ手を選ぶか（説明した判断が偶然でないか）。</item>
    /// <item>意図：場面集が期待する手を選んだか。</item>
    /// <item>反実仮想：「判断を変えた」とした仮定が、別のシードの再探索でも判断を変えるか。</item>
    /// </list>
    /// </summary>
    internal static class ExplainAudit
    {
        public static int Run<TState, TAction>(GameDefinition<TState, TAction> game, IEvaluator<TState, TAction> evaluator, SearchConfig config,
            ulong seed, bool english, bool counterfactual)
        {
            var scenarios = game.CreateScenarios();
            if (scenarios.Count == 0) throw new CliException("the game has no scenarios to audit");
            int verified = 0, stable = 0, intended = 0, cfClaims = 0, cfConfirmed = 0;
            Console.WriteLine(english ? "scenario                        verified  stable  intended  counterfactuals" : "場面                            照合      安定    意図      反実仮想");
            foreach (var sc in scenarios)
            {
                var state = game.Rules.Clone(sc.State);
                var snapshot = game.Rules.Clone(sc.State);
                var namer = ActionNamer.From<TAction>((a, p) => game.DescribeAction(snapshot, p, a));
                ExplanationFormatterBase<TAction> formatter = english
                    ? (ExplanationFormatterBase<TAction>)new EnglishExplanationFormatter<TAction>(namer)
                    : new JapaneseExplanationFormatter<TAction>(namer);
                Func<int, int, string> outcomeName = (o, p) => (english ? "outcome " : "結果 ") + o;
                formatter.OutcomeNamer = outcomeName;

                SearchResult<TAction> Search(TState s, int p, ulong sd) => new MctsAgent<TState, TAction>(game.Rules, evaluator, config).Search(s, p, sd);
                var result = Search(state, sc.Player, seed);
                var e = SearchExplainer.Explain(result);
                string text = formatter.Format(e);
                var narrator = new LlmNarrator<TAction>(NoLlm.Instance, "", namer) { OutcomeNamer = outcomeName };
                var check = new NarrationVerifier().Verify(text, narrator.BuildFacts(e));
                if (check.IsValid) verified++;

                var again = Search(state, sc.Player, seed + 1000);
                bool same = result.HasAction && again.HasAction && EqualityComparer<TAction>.Default.Equals(result.BestAction, again.BestAction);
                if (same) stable++;
                bool intent = result.HasAction && sc.ExpectedActions != null && sc.ExpectedActions.Contains(game.ActionSpace.ToIndex(result.BestAction));
                if (intent) intended++;

                string cfText = "-";
                var edits = counterfactual ? game.CreateCounterfactualEdits(state, sc.Player) : Array.Empty<StateEdit<TState>>();
                if (edits.Count > 0 && result.HasAction)
                {
                    var cf = new Counterfactual<TState, TAction>(game.Rules, Search);
                    var hyps = edits.Select(x => new Hypothesis<TState>(x.Label, x.Edit)).ToList();
                    var first = cf.RunMany(state, sc.Player, hyps, seed);
                    var second = cf.RunMany(state, sc.Player, hyps, seed + 1000);
                    int claims = first.Decisive.Count;
                    int confirmed = first.Decisive.Count(d => second.Decisive.Any(x => x.Label == d.Label));
                    cfClaims += claims;
                    cfConfirmed += confirmed;
                    cfText = confirmed + "/" + claims;
                }

                Console.WriteLine($"{Trim(sc.Name, 30),-30}  {(check.IsValid ? "OK" : "NG"),-8}  {(same ? "OK" : "NG"),-6}  {(intent ? "OK" : "NG"),-8}  {cfText}");
                if (!check.IsValid) Console.WriteLine("    " + check.Summary + "\n    " + text);
            }
            int n = scenarios.Count;
            Console.WriteLine();
            Console.WriteLine((english ? "verified " : "照合 ") + verified + "/" + n + (english ? ", stable " : "、安定 ") + stable + "/" + n
                + (english ? ", intended " : "、意図 ") + intended + "/" + n
                + (cfClaims > 0 ? (english ? ", counterfactual claims confirmed " : "、反実仮想の主張の再現 ") + cfConfirmed + "/" + cfClaims : ""));
            return verified == n ? 0 : 1;
        }

        private static string Trim(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";

        /// <summary>事実の JSON を作るためだけの、呼ばれない LLM。</summary>
        private sealed class NoLlm : ILlmClient
        {
            public static readonly NoLlm Instance = new NoLlm();

            public System.Threading.Tasks.Task<LlmResponse> CompleteAsync(LlmRequest request, System.Threading.CancellationToken cancellationToken = default) =>
                throw new InvalidOperationException("not used");
        }
    }
}
