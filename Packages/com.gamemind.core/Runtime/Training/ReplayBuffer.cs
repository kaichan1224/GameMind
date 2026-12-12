using System;
using System.IO;
using GameMind.Neural;

namespace GameMind.Training
{
    /// <summary>
    /// 学習用の補助ヘッドの並び。相手方策の予測（"opponent_policy"、行動空間と同じ大きさのカテゴリ）と
    /// ゲーム定義の補助目標（"game"）を、ネットの構成に名前で追加・検索する。
    /// </summary>
    public sealed class TrainingHeads
    {
        /// <summary>相手方策の補助ヘッドの名前。</summary>
        public const string OpponentPolicyName = "opponent_policy";

        /// <summary>ゲーム定義の補助ヘッドの名前。</summary>
        public const string GameName = "game";

        private TrainingHeads(int oppIndex, int oppSize, int gameIndex, int gameSize)
        {
            OpponentPolicyIndex = oppIndex;
            OpponentPolicySize = oppSize;
            GameIndex = gameIndex;
            GameSize = gameSize;
        }

        /// <summary>相手方策ヘッドの番号（なければ −1）。</summary>
        public int OpponentPolicyIndex { get; }

        /// <summary>相手方策ヘッドの大きさ（なければ 0）。</summary>
        public int OpponentPolicySize { get; }

        /// <summary>ゲームの補助ヘッドの番号（なければ −1）。</summary>
        public int GameIndex { get; }

        /// <summary>ゲームの補助ヘッドの大きさ（なければ 0）。</summary>
        public int GameSize { get; }

        /// <summary>リプレイバッファに保存する補助目標の合計の長さ（相手方策 → ゲームの順）。</summary>
        public int AuxSize => OpponentPolicySize + GameSize;

        /// <summary>構成から名前で補助ヘッドを探す。</summary>
        public static TrainingHeads From(NetworkConfig config)
        {
            int oi = -1, os = 0, gi = -1, gs = 0;
            for (int i = 0; i < config.AuxHeads.Count; i++)
            {
                var h = config.AuxHeads[i];
                if (h.Name == OpponentPolicyName) { oi = i; os = h.Size; }
                else if (h.Name == GameName) { gi = i; gs = h.Size; }
            }
            if (oi >= 0 && os != config.PolicySize) throw new ArgumentException("opponent_policy head must have the policy size");
            return new TrainingHeads(oi, os, gi, gs);
        }

        /// <summary>
        /// 構成に補助ヘッドを追加する（同名のヘッドがあれば追加しない）。opponentPolicyWeight が 0 以下なら相手方策ヘッドを付けない。
        /// </summary>
        public static void AddTo<TState>(NetworkConfig config, IAuxiliaryTargets<TState> gameTargets, float opponentPolicyWeight = 0.15f)
        {
            bool hasOpp = false, hasGame = false;
            foreach (var h in config.AuxHeads)
            {
                if (h.Name == OpponentPolicyName) hasOpp = true;
                if (h.Name == GameName) hasGame = true;
            }
            if (!hasOpp && opponentPolicyWeight > 0f && config.PlayerCount > 1)
                config.AuxHeads.Add(new AuxHeadConfig(OpponentPolicyName, config.PolicySize, AuxTargetKind.Categorical, opponentPolicyWeight));
            if (!hasGame && gameTargets != null)
                config.AuxHeads.Add(new AuxHeadConfig(GameName, gameTargets.Size, gameTargets.Kind, gameTargets.LossWeight));
        }
    }

    /// <summary>
    /// 固定長のリング状リプレイバッファ。サンプル（観測・方策教師・合法手マスク・価値教師 z と q・補助目標・重み）を
    /// 配列上の SoA で持ち、満杯になったら古いものから上書きする。
    /// 価値は席相対（k 番目 = 視点から k 席先のプレイヤー）で持ち、z / q の混合は学習時に行う（Reanalyse で q だけを更新できる）。
    /// </summary>
    public sealed class ReplayBuffer
    {
        private readonly float[] inputs, policy, z, q, aux, weight;
        private readonly byte[] mask;
        private readonly int[] tokenCounts, ply, perspective, iteration;
        private readonly long[] gameId;
        private readonly bool[] hasOpponent;
        private long added;

        /// <param name="capacity">最大のサンプル数。</param>
        /// <param name="inputSize">観測の要素数。</param>
        /// <param name="policySize">行動空間の大きさ。</param>
        /// <param name="playerCount">プレイヤー数。</param>
        /// <param name="auxSize">補助目標の合計の長さ（<see cref="TrainingHeads.AuxSize"/>）。</param>
        public ReplayBuffer(int capacity, int inputSize, int policySize, int playerCount, int auxSize = 0)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (inputSize < 1) throw new ArgumentOutOfRangeException(nameof(inputSize));
            if (policySize < 1) throw new ArgumentOutOfRangeException(nameof(policySize));
            if (playerCount < 1) throw new ArgumentOutOfRangeException(nameof(playerCount));
            if (auxSize < 0) throw new ArgumentOutOfRangeException(nameof(auxSize));
            // サンプルの位置は int（slot × 長さ）で計算するので、配列 1 本の要素数が int に収まること
            long largest = Math.Max(Math.Max(inputSize, policySize), Math.Max(auxSize, playerCount));
            if ((long)capacity * largest > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(capacity), "capacity × sample size exceeds 2^31 elements; reduce the capacity");
            Capacity = capacity;
            InputSize = inputSize;
            PolicySize = policySize;
            PlayerCount = playerCount;
            AuxSize = auxSize;
            inputs = new float[(long)capacity * inputSize];
            policy = new float[(long)capacity * policySize];
            mask = new byte[(long)capacity * policySize];
            z = new float[capacity * playerCount];
            q = new float[capacity * playerCount];
            aux = new float[(long)capacity * Math.Max(auxSize, 0)];
            weight = new float[capacity];
            tokenCounts = new int[capacity];
            ply = new int[capacity];
            perspective = new int[capacity];
            iteration = new int[capacity];
            gameId = new long[capacity];
            hasOpponent = new bool[capacity];
        }

        /// <summary>最大のサンプル数。</summary>
        public int Capacity { get; }

        /// <summary>観測の要素数。</summary>
        public int InputSize { get; }

        /// <summary>行動空間の大きさ。</summary>
        public int PolicySize { get; }

        /// <summary>プレイヤー数。</summary>
        public int PlayerCount { get; }

        /// <summary>補助目標の合計の長さ。</summary>
        public int AuxSize { get; }

        /// <summary>保持しているサンプル数。</summary>
        public int Count => (int)Math.Min(added, Capacity);

        /// <summary>これまでに追加したサンプルの総数。</summary>
        public long TotalAdded => added;

        /// <summary>
        /// 新しいサンプルの場所を確保して番号を返す（満杯なら最も古いものを上書きする）。中身は 0 で初期化され、重みは 1。
        /// </summary>
        public int Add()
        {
            int slot = (int)(added % Capacity);
            added++;
            InputSpan(slot).Clear();
            PolicySpan(slot).Clear();
            MaskSpan(slot).Clear();
            ZSpan(slot).Clear();
            QSpan(slot).Clear();
            if (AuxSize > 0) AuxSpan(slot).Clear();
            weight[slot] = 1f;
            tokenCounts[slot] = 1;
            ply[slot] = 0;
            perspective[slot] = 0;
            iteration[slot] = 0;
            gameId[slot] = -1;
            hasOpponent[slot] = false;
            return slot;
        }

        /// <summary>全サンプルを消す。</summary>
        public void Clear() => added = 0;

        /// <summary>符号化済みの観測。</summary>
        public Span<float> InputSpan(int slot) => new Span<float>(inputs, slot * InputSize, InputSize);

        /// <summary>方策教師（行動空間の上の確率分布）。</summary>
        public Span<float> PolicySpan(int slot) => new Span<float>(policy, slot * PolicySize, PolicySize);

        /// <summary>合法手のマスク（1 = 合法）。</summary>
        public Span<byte> MaskSpan(int slot) => new Span<byte>(mask, slot * PolicySize, PolicySize);

        /// <summary>価値教師 z（最終結果、席相対）。</summary>
        public Span<float> ZSpan(int slot) => new Span<float>(z, slot * PlayerCount, PlayerCount);

        /// <summary>価値教師 q（探索値、席相対）。</summary>
        public Span<float> QSpan(int slot) => new Span<float>(q, slot * PlayerCount, PlayerCount);

        /// <summary>補助目標（相手方策 → ゲームの補助目標の順）。</summary>
        public Span<float> AuxSpan(int slot) => new Span<float>(aux, slot * AuxSize, AuxSize);

        /// <summary>トークン数（Tokens 入力以外は 1）。</summary>
        public ref int TokenCount(int slot) => ref tokenCounts[slot];

        /// <summary>方策損失の重み（オフライン強化学習の advantage 重みなど。既定 1）。</summary>
        public ref float Weight(int slot) => ref weight[slot];

        /// <summary>対局内の手数。</summary>
        public ref int Ply(int slot) => ref ply[slot];

        /// <summary>視点のプレイヤー。</summary>
        public ref int Perspective(int slot) => ref perspective[slot];

        /// <summary>サンプルを作った（または最後に Reanalyse した）反復の番号。</summary>
        public ref int Iteration(int slot) => ref iteration[slot];

        /// <summary>対局の番号（局面を再現できない場合は −1）。</summary>
        public ref long GameId(int slot) => ref gameId[slot];

        /// <summary>相手方策の補助目標があるか。</summary>
        public ref bool HasOpponentPolicy(int slot) => ref hasOpponent[slot];

        /// <summary>保持しているサンプルの中で最も古い対局の番号（なければ long.MaxValue）。</summary>
        public long OldestGameId()
        {
            long min = long.MaxValue;
            int n = Count;
            for (int i = 0; i < n; i++)
            {
                if (gameId[i] >= 0 && gameId[i] < min) min = gameId[i];
            }
            return min;
        }

        /// <summary>
        /// 一様にサンプリングした番号を dest に書く（重複あり）。
        /// </summary>
        public void Sample(IRng rng, Span<int> dest)
        {
            int n = Count;
            if (n == 0) throw new InvalidOperationException("replay buffer is empty");
            for (int i = 0; i < dest.Length; i++) dest[i] = rng.NextInt(n);
        }

        private const int Magic = 0x46425247; // "GRBF"

        /// <summary>バッファを書き出す（チェックポイント用）。</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(Magic);
            w.Write(Capacity);
            w.Write(InputSize);
            w.Write(PolicySize);
            w.Write(PlayerCount);
            w.Write(AuxSize);
            w.Write(added);
            int n = Count;
            for (int s = 0; s < n; s++)
            {
                WriteFloats(w, InputSpan(s));
                WriteFloats(w, PolicySpan(s));
                w.Write(MaskSpan(s).ToArray());
                WriteFloats(w, ZSpan(s));
                WriteFloats(w, QSpan(s));
                if (AuxSize > 0) WriteFloats(w, AuxSpan(s));
                w.Write(weight[s]);
                w.Write(tokenCounts[s]);
                w.Write(ply[s]);
                w.Write(perspective[s]);
                w.Write(iteration[s]);
                w.Write(gameId[s]);
                w.Write(hasOpponent[s]);
            }
        }

        /// <summary><see cref="Write"/> で書いたバッファを読み込む（容量・形が同じであること）。</summary>
        public void Read(BinaryReader r)
        {
            if (r.ReadInt32() != Magic) throw new InvalidDataException("not a replay buffer");
            int cap = r.ReadInt32(), inSize = r.ReadInt32(), pSize = r.ReadInt32(), players = r.ReadInt32(), auxSize = r.ReadInt32();
            if (cap != Capacity || inSize != InputSize || pSize != PolicySize || players != PlayerCount || auxSize != AuxSize)
                throw new InvalidDataException("replay buffer shape differs from the checkpoint");
            added = r.ReadInt64();
            int n = Count;
            for (int s = 0; s < n; s++)
            {
                ReadFloats(r, InputSpan(s));
                ReadFloats(r, PolicySpan(s));
                var maskBytes = r.ReadBytes(PolicySize);
                if (maskBytes.Length != PolicySize) throw new EndOfStreamException("replay buffer checkpoint is truncated");
                maskBytes.CopyTo(MaskSpan(s));
                ReadFloats(r, ZSpan(s));
                ReadFloats(r, QSpan(s));
                if (AuxSize > 0) ReadFloats(r, AuxSpan(s));
                weight[s] = r.ReadSingle();
                tokenCounts[s] = r.ReadInt32();
                ply[s] = r.ReadInt32();
                perspective[s] = r.ReadInt32();
                iteration[s] = r.ReadInt32();
                gameId[s] = r.ReadInt64();
                hasOpponent[s] = r.ReadBoolean();
            }
        }

        internal static void WriteFloats(BinaryWriter w, ReadOnlySpan<float> data)
        {
            for (int i = 0; i < data.Length; i++) w.Write(data[i]);
        }

        internal static void ReadFloats(BinaryReader r, Span<float> data)
        {
            for (int i = 0; i < data.Length; i++) data[i] = r.ReadSingle();
        }
    }
}
