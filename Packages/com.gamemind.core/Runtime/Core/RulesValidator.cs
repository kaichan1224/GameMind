using System;
using System.Collections.Generic;
using System.Text;

namespace GameMind
{
    /// <summary><see cref="RulesValidator"/> の設定。</summary>
    public sealed class ValidatorOptions
    {
        /// <summary>ランダム対局の数。</summary>
        public int RandomGames { get; set; } = 200;

        /// <summary>再現用のシード。g 局目は Seed + g で始まる。</summary>
        public ulong Seed { get; set; } = 1;

        /// <summary>1 局の上限手数。超えたら無限ループとして報告する。</summary>
        public int MaxSteps { get; set; } = 10000;

        /// <summary>同じ種類の問題をいくつまで記録するか。</summary>
        public int MaxIssuesPerCheck { get; set; } = 5;
    }

    /// <summary>検査で見つかった問題。</summary>
    public sealed class ValidationIssue
    {
        public ValidationIssue(string check, string message, int game, int step, ulong seed)
        {
            Check = check;
            Message = message;
            Game = game;
            Step = step;
            Seed = seed;
        }

        /// <summary>検査項目の名前。</summary>
        public string Check { get; }

        public string Message { get; }

        /// <summary>何局目か。</summary>
        public int Game { get; }

        /// <summary>何手目か。</summary>
        public int Step { get; }

        /// <summary>その局を再現するシード。</summary>
        public ulong Seed { get; }

        public override string ToString() => $"[{Check}] game {Game} (seed {Seed}), step {Step}: {Message}";
    }

    /// <summary>検査結果。</summary>
    public sealed class ValidationReport
    {
        private readonly List<ValidationIssue> issues = new List<ValidationIssue>();

        public IReadOnlyList<ValidationIssue> Issues => issues;

        public bool Passed => issues.Count == 0;

        public int GamesPlayed { get; internal set; }

        public int StepsPlayed { get; internal set; }

        internal void Add(ValidationIssue issue) => issues.Add(issue);

        /// <summary>問題があれば、すべての問題を含む例外を投げる。</summary>
        public void ThrowIfFailed()
        {
            if (!Passed) throw new InvalidOperationException(ToString());
        }

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append(Passed ? "RulesValidator: passed" : $"RulesValidator: {issues.Count} issue(s)");
            sb.Append($" ({GamesPlayed} games, {StepsPlayed} steps)");
            foreach (var issue in issues) sb.Append('\n').Append("  ").Append(issue);
            return sb.ToString();
        }
    }

    /// <summary>
    /// 利用者の <see cref="IGameRules{TState,TAction}"/> 実装を、ランダム対局で自動検査する。
    /// 既存ゲームに後付けで導入するときに多い不具合（Clone の共有、非決定性、合法手の欠落、
    /// 行動型の等価性、終わらない対局など）を、再現用のシードと手数つきで報告する。
    /// </summary>
    public static class RulesValidator
    {
        public static ValidationReport Run<TState, TAction>(IGameRules<TState, TAction> rules, TState initialState, ValidatorOptions options = null)
        {
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            options = options ?? new ValidatorOptions();
            var v = new Runner<TState, TAction>(rules, options);
            v.Run(initialState);
            return v.Report;
        }

        private sealed class Runner<TState, TAction>
        {
            private readonly IGameRules<TState, TAction> rules;
            private readonly ValidatorOptions options;
            private readonly EqualityComparer<TAction> eq = EqualityComparer<TAction>.Default;
            private readonly Dictionary<string, int> issueCounts = new Dictionary<string, int>();
            private readonly ActionBuffer<int> players = new ActionBuffer<int>(4);
            private readonly ActionBuffer<int> fpPlayers = new ActionBuffer<int>(4);
            private readonly ActionBuffer<TAction> legal = new ActionBuffer<TAction>(64);
            private readonly ActionBuffer<TAction> fpLegal = new ActionBuffer<TAction>(64);
            private readonly float[] returns;
            private readonly float[] fpReturns;
            private int game;
            private int step;
            private ulong seed;

            public Runner(IGameRules<TState, TAction> rules, ValidatorOptions options)
            {
                this.rules = rules;
                this.options = options;
                returns = new float[Math.Max(1, rules.PlayerCount)];
                fpReturns = new float[Math.Max(1, rules.PlayerCount)];
            }

            public ValidationReport Report { get; } = new ValidationReport();

            public void Run(TState initial)
            {
                if (rules.PlayerCount < 1)
                {
                    Issue("PlayerCount", $"PlayerCount must be >= 1 but was {rules.PlayerCount}.");
                    return;
                }

                ulong before = Fingerprint(initial);
                for (game = 0; game < options.RandomGames; game++)
                {
                    seed = options.Seed + (ulong)game;
                    step = 0;
                    var rng = new Xoshiro256(seed);
                    TState state;
                    try
                    {
                        state = rules.Clone(initial);
                    }
                    catch (Exception e)
                    {
                        Issue("Exception", "Clone(initial) threw " + e.GetType().Name + ": " + e.Message);
                        return;
                    }

                    try
                    {
                        PlayGame(state, rng);
                    }
                    catch (Exception e)
                    {
                        Issue("Exception", $"{e.GetType().Name}: {e.Message}");
                    }
                    Report.GamesPlayed++;
                }

                step = 0;
                if (Fingerprint(initial) != before) Issue("CloneIndependence", "Playing games on clones changed the initial state. Clone must return an independent copy.");
            }

            private void PlayGame(TState state, IRng rng)
            {
                int pc = rules.PlayerCount;
                var joint = new TAction[pc];
                while (true)
                {
                    bool terminal = rules.IsTerminal(state);
                    players.Clear();
                    rules.GetActivePlayers(state, players);

                    if (terminal != (players.Count == 0))
                    {
                        Issue("ActivePlayers", terminal
                            ? $"IsTerminal is true but GetActivePlayers returned {players.Count} player(s)."
                            : "IsTerminal is false but GetActivePlayers returned no players.");
                        return;
                    }

                    CheckReturns(state);
                    if (terminal) return;

                    if (step >= options.MaxSteps)
                    {
                        Issue("Termination", $"Game did not end within {options.MaxSteps} steps under random play.");
                        return;
                    }

                    if (!CheckPlayers()) return;

                    for (int k = 0; k < players.Count; k++)
                    {
                        legal.Clear();
                        rules.GetLegalActions(state, players[k], legal);
                        if (legal.Count == 0)
                        {
                            Issue("LegalActions", $"Active player {players[k]} has no legal actions.");
                            return;
                        }
                        CheckActionEquality();
                        joint[k] = legal[rng.NextInt(legal.Count)];
                    }

                    int activeCount = players.Count;
                    var jointSpan = new ReadOnlySpan<TAction>(joint, 0, activeCount);
                    ulong fp = Fingerprint(state);

                    // Clone の独立性：複製を進めても元が変わらない
                    var copy = rules.Clone(state);
                    if (Fingerprint(copy) != fp) Issue("Clone", "Clone(state) does not reproduce the same legal actions/returns as the original.");
                    rules.Step(copy, jointSpan, new Xoshiro256(seed * 31 + (ulong)step));
                    if (Fingerprint(state) != fp) Issue("CloneIndependence", "Stepping a clone changed the original state. Clone must deep-copy mutable data.");

                    // 決定性：同じ状態・行動・乱数なら同じ結果
                    var a = rules.Clone(state);
                    var b = rules.Clone(state);
                    rules.Step(a, jointSpan, new Xoshiro256(seed * 977 + (ulong)step));
                    rules.Step(b, jointSpan, new Xoshiro256(seed * 977 + (ulong)step));
                    if (Fingerprint(a) != Fingerprint(b)) Issue("Determinism", "Step produced different results for the same state, actions and RNG seed. Use only the provided IRng.");

                    // Determinize：元を変えず、手番と観測者の合法手を保つ
                    for (int observer = 0; observer < pc; observer++)
                    {
                        var det = rules.Determinize(state, observer, new Xoshiro256(seed * 7919 + (ulong)(step * pc + observer)));
                        if (Fingerprint(state) != fp)
                        {
                            Issue("DeterminizeIndependence", "Determinize changed the original state.");
                            break;
                        }
                        CheckDeterminized(state, det, observer);
                    }

                    // 行動の再チェック（Step 前に joint が合法手に含まれること）
                    rules.Step(state, jointSpan, rng);
                    step++;
                    Report.StepsPlayed++;
                }
            }

            private bool CheckPlayers()
            {
                int pc = rules.PlayerCount;
                for (int i = 0; i < players.Count; i++)
                {
                    int p = players[i];
                    if (p < 0 || p >= pc)
                    {
                        Issue("ActivePlayers", $"Active player id {p} is outside [0, {pc}).");
                        return false;
                    }
                    for (int j = 0; j < i; j++)
                    {
                        if (players[j] == p)
                        {
                            Issue("ActivePlayers", $"Player {p} appears twice in GetActivePlayers.");
                            return false;
                        }
                    }
                }
                return true;
            }

            private void CheckActionEquality()
            {
                for (int i = 0; i < legal.Count; i++)
                {
                    TAction ai = legal[i];
                    if (!eq.Equals(ai, ai))
                    {
                        Issue("ActionEquality", $"Action '{ai}' is not equal to itself. Implement Equals correctly.");
                        return;
                    }
                    for (int j = 0; j < i; j++)
                    {
                        if (eq.Equals(ai, legal[j]))
                        {
                            if (eq.GetHashCode(ai) != eq.GetHashCode(legal[j]))
                            {
                                Issue("ActionEquality", $"Equal actions '{ai}' have different hash codes. Implement GetHashCode consistently with Equals.");
                            }
                            else
                            {
                                Issue("DuplicateAction", $"Action '{ai}' appears twice in the legal actions.");
                            }
                            return;
                        }
                    }
                }
            }

            private void CheckReturns(TState state)
            {
                Array.Clear(returns, 0, returns.Length);
                rules.GetReturns(state, returns);
                for (int i = 0; i < returns.Length; i++)
                {
                    if (float.IsNaN(returns[i]) || float.IsInfinity(returns[i]))
                    {
                        Issue("Returns", $"Return for player {i} is {returns[i]}.");
                        return;
                    }
                }
            }

            private void CheckDeterminized(TState original, TState det, int observer)
            {
                if (rules.IsTerminal(det) != rules.IsTerminal(original))
                {
                    Issue("Determinize", $"Determinize(observer {observer}) changed whether the state is terminal.");
                    return;
                }
                fpPlayers.Clear();
                rules.GetActivePlayers(det, fpPlayers);
                if (fpPlayers.Count != players.Count)
                {
                    Issue("Determinize", $"Determinize(observer {observer}) changed the active players.");
                    return;
                }
                for (int i = 0; i < players.Count; i++)
                {
                    if (fpPlayers[i] != players[i])
                    {
                        Issue("Determinize", $"Determinize(observer {observer}) changed the active players.");
                        return;
                    }
                    if (players[i] != observer) continue;
                    legal.Clear();
                    rules.GetLegalActions(original, observer, legal);
                    fpLegal.Clear();
                    rules.GetLegalActions(det, observer, fpLegal);
                    if (HashActions(legal) != HashActions(fpLegal))
                    {
                        Issue("Determinize", $"Determinize(observer {observer}) changed the observer's own legal actions. The observer's information must be kept.");
                        return;
                    }
                }
            }

            private ulong HashActions(ActionBuffer<TAction> actions)
            {
                ulong h = 1469598103934665603UL;
                unchecked
                {
                    h = (h ^ (ulong)actions.Count) * 1099511628211UL;
                    for (int i = 0; i < actions.Count; i++)
                    {
                        h = (h ^ (uint)eq.GetHashCode(actions[i])) * 1099511628211UL;
                    }
                }
                return h;
            }

            /// <summary>観測可能な振る舞い（終局・手番・全員の合法手・報酬）からハッシュを作る。</summary>
            private ulong Fingerprint(TState state)
            {
                ulong h = 1469598103934665603UL;
                unchecked
                {
                    bool terminal = rules.IsTerminal(state);
                    h = (h ^ (terminal ? 1UL : 2UL)) * 1099511628211UL;
                    fpPlayers.Clear();
                    rules.GetActivePlayers(state, fpPlayers);
                    for (int i = 0; i < fpPlayers.Count; i++)
                    {
                        int p = fpPlayers[i];
                        h = (h ^ (ulong)(p + 17)) * 1099511628211UL;
                        if (p < 0 || p >= rules.PlayerCount) continue;
                        fpLegal.Clear();
                        rules.GetLegalActions(state, p, fpLegal);
                        h = (h ^ HashActions(fpLegal)) * 1099511628211UL;
                    }
                    Array.Clear(fpReturns, 0, fpReturns.Length);
                    rules.GetReturns(state, fpReturns);
                    for (int i = 0; i < fpReturns.Length; i++)
                    {
                        h = (h ^ (ulong)BitConverter.SingleToInt32Bits(fpReturns[i])) * 1099511628211UL;
                    }
                }
                return h;
            }

            private void Issue(string check, string message)
            {
                issueCounts.TryGetValue(check, out int n);
                if (n >= options.MaxIssuesPerCheck) return;
                issueCounts[check] = n + 1;
                Report.Add(new ValidationIssue(check, message, game, step, seed));
            }
        }
    }
}
