using System;
using System.Collections.Generic;
using System.IO;

namespace GameMind.Training
{
    /// <summary>
    /// リプレイバッファのサンプルが参照する対局の行動の記録（<see cref="GameLog"/>）を保持する。Reanalyse で局面を作り直すのに使う。
    /// </summary>
    public sealed class GameStore
    {
        private readonly Dictionary<long, GameLog> logs = new Dictionary<long, GameLog>();
        private readonly List<long> order = new List<long>();

        /// <summary>保持している対局数。</summary>
        public int Count => logs.Count;

        /// <summary>記録を加える。</summary>
        public void Add(GameLog log)
        {
            if (logs.ContainsKey(log.Id)) return;
            logs.Add(log.Id, log);
            order.Add(log.Id);
        }

        /// <summary>番号の記録を探す。</summary>
        public bool TryGet(long id, out GameLog log) => logs.TryGetValue(id, out log);

        /// <summary>番号が oldest より小さい記録を捨てる（バッファから追い出された対局）。</summary>
        public void Prune(long oldest)
        {
            int k = 0;
            while (k < order.Count && order[k] < oldest)
            {
                logs.Remove(order[k]);
                k++;
            }
            if (k > 0) order.RemoveRange(0, k);
        }

        /// <summary>書き出す。</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(order.Count);
            foreach (long id in order)
            {
                var g = logs[id];
                w.Write(g.Id);
                w.Write(g.Seed);
                w.Write(g.Variant);
                w.Write(g.StepSizes.Count);
                foreach (int s in g.StepSizes) w.Write((byte)s);
                w.Write(g.Actions.Count);
                foreach (int a in g.Actions) w.Write(a);
            }
        }

        /// <summary>読み込む。</summary>
        public void Read(BinaryReader r)
        {
            logs.Clear();
            order.Clear();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var g = new GameLog { Id = r.ReadInt64(), Seed = r.ReadUInt64(), Variant = r.ReadInt32() };
                int steps = r.ReadInt32();
                for (int t = 0; t < steps; t++) g.StepSizes.Add(r.ReadByte());
                int acts = r.ReadInt32();
                for (int t = 0; t < acts; t++) g.Actions.Add(r.ReadInt32());
                Add(g);
            }
        }
    }

    /// <summary>対局の教師サンプルをリプレイバッファに書く補助。</summary>
    public static class ReplayWriter
    {
        /// <summary>対局のサンプルを順にバッファへ加え、加えた数を返す。</summary>
        public static int AddGame<TState>(ReplayBuffer buffer, PlayedGame<TState> game, TrainingHeads heads, int iteration)
        {
            int added = 0;
            foreach (var s in game.Samples)
            {
                int slot = buffer.Add();
                s.Input.AsSpan().CopyTo(buffer.InputSpan(slot));
                s.Policy.AsSpan().CopyTo(buffer.PolicySpan(slot));
                s.Mask.AsSpan().CopyTo(buffer.MaskSpan(slot));
                s.Z.AsSpan().CopyTo(buffer.ZSpan(slot));
                s.Q.AsSpan().CopyTo(buffer.QSpan(slot));
                buffer.TokenCount(slot) = s.TokenCount;
                buffer.Ply(slot) = s.Ply;
                buffer.Perspective(slot) = s.Perspective;
                buffer.Iteration(slot) = iteration;
                buffer.GameId(slot) = game.Log.Id;
                if (heads.AuxSize > 0)
                {
                    var aux = buffer.AuxSpan(slot);
                    if (heads.OpponentPolicySize > 0 && s.OpponentAction >= 0 && s.OpponentAction < heads.OpponentPolicySize)
                    {
                        aux[s.OpponentAction] = 1f;
                        buffer.HasOpponentPolicy(slot) = true;
                    }
                    if (heads.GameSize > 0 && s.GameAux != null) s.GameAux.AsSpan().CopyTo(aux.Slice(heads.OpponentPolicySize, heads.GameSize));
                }
                added++;
            }
            return added;
        }
    }

    /// <summary>
    /// Reanalyse（MuZero Reanalyse）：リプレイバッファの古いサンプルの局面を作り直し、最新のネットで探索し直して
    /// 方策教師と探索値 q を新しくする（最終結果 z はそのまま）。自己対戦の回数を減らしても教師の質を保てる。
    /// 局面は対局の記録（シードと行動の番号）から再現するので、サンプルに局面そのものを保存しなくてよい。
    /// </summary>
    public sealed class Reanalyser<TState, TAction>
    {
        private readonly GameDefinition<TState, TAction> game;
        private readonly SelfPlayConfig config;

        /// <param name="game">ゲーム定義。</param>
        /// <param name="config">探索の設定（本格的な探索の回数・Gumbel・並列数を使う。ノイズは付けない）。</param>
        public Reanalyser(GameDefinition<TState, TAction> game, SelfPlayConfig config)
        {
            this.game = game ?? throw new ArgumentNullException(nameof(game));
            this.config = config ?? new SelfPlayConfig();
        }

        /// <summary>
        /// count 個のサンプル（重複なし、局面を再現できるもの）を選んで探索し直す。更新した数を返す。
        /// </summary>
        public int Run(ReplayBuffer buffer, GameStore store, PlayerModel<TState, TAction> model, int count, IRng rng, int iteration)
        {
            int n = buffer.Count;
            if (n == 0 || count <= 0) return 0;
            var chosen = new List<int>();
            var seen = new HashSet<int>();
            int attempts = 0;
            while (chosen.Count < count && attempts < count * 4)
            {
                attempts++;
                int slot = rng.NextInt(n);
                if (!seen.Add(slot)) continue;
                if (buffer.GameId(slot) < 0 || !store.TryGet(buffer.GameId(slot), out _)) continue;
                chosen.Add(slot);
            }
            return RunOn(buffer, store, model, chosen, rng.NextULong(), iteration);
        }

        /// <summary>指定したサンプルを探索し直す。</summary>
        public int RunOn(ReplayBuffer buffer, GameStore store, PlayerModel<TState, TAction> model, IReadOnlyList<int> slots, ulong seed, int iteration)
        {
            if (slots.Count == 0) return 0;
            int threads = Math.Max(1, Math.Min(config.Threads, slots.Count));
            var batched = model.Batched != null ? new[] { model.Batched } : Array.Empty<IBatchEvaluator<TState, TAction>>();
            var scheduler = new LockstepScheduler<TState, TAction>(batched, threads);
            var searchers = new Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>[threads];
            var players = new ActionBuffer<int>[threads];
            var policy = new float[threads][];
            var cfg = model.Search.Clone();
            cfg.Budget = SearchBudget.Simulations(Math.Max(1, config.FullSimulations));
            cfg.UseGumbel = config.UseGumbel;
            cfg.GumbelSampledActions = config.GumbelSampledActions;
            cfg.DirichletFraction = 0f;
            cfg.ForcedPlayoutsK = 0f;
            cfg.FinalTemperature = 0f;
            cfg.MistakeRate = 0f;
            cfg.TargetWinRate = null;
            cfg.ReuseTree = false;
            int pc = game.Rules.PlayerCount;
            int updated = 0;
            scheduler.Run(slots.Count, (w, j) =>
            {
                if (searchers[w] == null)
                {
                    var ev = model.Batched != null ? scheduler.CreateClient(w, 0) : model.Factory();
                    searchers[w] = new Mcts<TState, TAction, IGameRules<TState, TAction>, IEvaluator<TState, TAction>>(game.Rules, ev, cfg);
                    players[w] = new ActionBuffer<int>(4);
                    policy[w] = new float[game.ActionSpace.Size];
                }
                int slot = slots[j];
                if (!store.TryGet(buffer.GameId(slot), out var log)) return;
                var state = log.Reconstruct(game, buffer.Ply(slot));
                int p = buffer.Perspective(slot);
                players[w].Clear();
                game.Rules.GetActivePlayers(state, players[w]);
                bool simultaneous = players[w].Count > 1;
                var result = searchers[w].Search(state, p, GameLog.Mix(seed, (ulong)slot));
                var pol = policy[w];
                Array.Clear(pol, 0, pol.Length);
                GameRunner<TState, TAction>.PolicyTarget(result, game.ActionSpace, result.UsedGumbel || simultaneous, false, 0f, 0f, pol);
                // 書き込み先はサンプルごとに別の場所なので、ロックなしで並列に書いてよい
                pol.AsSpan().CopyTo(buffer.PolicySpan(slot));
                if (result.RootValues != null)
                {
                    var q = buffer.QSpan(slot);
                    for (int k = 0; k < pc; k++) q[k] = result.RootValues[(p + k) % pc];
                }
                buffer.Iteration(slot) = iteration;
                System.Threading.Interlocked.Increment(ref updated);
            });
            return updated;
        }
    }
}
