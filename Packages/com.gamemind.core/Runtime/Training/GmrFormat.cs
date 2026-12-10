using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using GameMind.Neural;

namespace GameMind.Training
{
    /// <summary>プレイログ（.gmr）の 1 つの意思決定。</summary>
    public sealed class GmrDecision
    {
        /// <summary>行動したプレイヤー。</summary>
        public int Player { get; set; }

        /// <summary>局全体の手数。</summary>
        public int Ply { get; set; }

        /// <summary>そのプレイヤー視点の観測（エンコーダの出力）。</summary>
        public float[] Observation { get; set; }

        /// <summary>トークン数（Tokens 入力以外は 1）。</summary>
        public int TokenCount { get; set; } = 1;

        /// <summary>合法手の番号。</summary>
        public int[] Legal { get; set; }

        /// <summary>選んだ行動の番号。</summary>
        public int Chosen { get; set; }

        /// <summary>そのとき AI が出した方策（Legal と同じ並び。記録しなければ null）。</summary>
        public float[] Policy { get; set; }
    }

    /// <summary>プレイログの 1 局。</summary>
    public sealed class GmrGame
    {
        /// <summary>対局の情報（プレイヤー名・強さ（rating）・日時など、自由な JSON）。</summary>
        public JsonValue Metadata { get; set; } = JsonValue.NewObject();

        /// <summary>意思決定の列。</summary>
        public List<GmrDecision> Decisions { get; } = new List<GmrDecision>();

        /// <summary>各プレイヤーの結果（終局しなかった場合は打ち切り時の値）。</summary>
        public float[] Returns { get; set; }

        /// <summary>
        /// プレイヤー player の強さ。メタデータの "players"[player]."rating" を読む（なければ NaN）。
        /// </summary>
        public double Rating(int player)
        {
            var ps = Metadata?.Get("players");
            if (ps == null || ps.Kind != JsonKind.Array || player >= ps.Count) return double.NaN;
            return ps[player].GetNumber("rating", double.NaN);
        }
    }

    /// <summary>プレイログのファイルの見出し（互換性の情報）。</summary>
    public sealed class GmrHeader
    {
        /// <summary>エンコーダの形。</summary>
        public EncoderShape Input { get; set; }

        /// <summary>行動空間の大きさ。</summary>
        public int PolicySize { get; set; }

        /// <summary>プレイヤー数。</summary>
        public int PlayerCount { get; set; }

        /// <summary>スキーマの版（エンコーダや行動空間を変えたら変える）。</summary>
        public string SchemaVersion { get; set; } = "";

        /// <summary>ゲームの名前。</summary>
        public string Game { get; set; } = "";
    }

    /// <summary>
    /// プレイログの形式 .gmr。
    /// <para>構成：マジック "GMRF"、形式の版（uint16）、見出し JSON（入力の形・行動空間・プレイヤー数・スキーマ・ゲーム名）、
    /// 対局のブロックの列（タグ 1・メタデータ JSON・意思決定の列・結果・ブロックの CRC32）、終端タグ 0。</para>
    /// 観測は符号化済みの値で持つので、ゲームの状態の型に依存せず、ログだけで模倣学習・オフライン強化学習ができる。
    /// ファイルの途中まで書いた状態でも、そこまでの完結した対局は読める（追記型）。
    /// </summary>
    public static class GmrFormat
    {
        /// <summary>現在の形式の版。</summary>
        public const int CurrentVersion = 1;

        private static readonly byte[] Magic = { (byte)'G', (byte)'M', (byte)'R', (byte)'F' };

        /// <summary>見出しを書く。</summary>
        public static void WriteHeader(BinaryWriter w, GmrHeader header)
        {
            w.Write(Magic);
            w.Write((ushort)CurrentVersion);
            var o = JsonValue.NewObject();
            o.Set("input", ShapeToJson(header.Input));
            o.Set("policySize", header.PolicySize);
            o.Set("players", header.PlayerCount);
            o.Set("schema", header.SchemaVersion ?? "");
            o.Set("game", header.Game ?? "");
            WriteString(w, o.ToString());
        }

        /// <summary>1 局を書く。</summary>
        public static void WriteGame(BinaryWriter w, GmrHeader header, GmrGame game)
        {
            using (var ms = new MemoryStream())
            {
                using (var bw = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    WriteString(bw, (game.Metadata ?? JsonValue.NewObject()).ToString());
                    bw.Write(game.Decisions.Count);
                    int inSize = header.Input.Size;
                    foreach (var d in game.Decisions)
                    {
                        if (d.Observation == null || d.Observation.Length != inSize) throw new ArgumentException("observation size must be " + inSize);
                        bw.Write((byte)d.Player);
                        bw.Write(d.Ply);
                        bw.Write(d.TokenCount);
                        // 観測は 0 が多いので (位置, 値) の疎な形で書く
                        int nz = 0;
                        for (int i = 0; i < inSize; i++) if (d.Observation[i] != 0f) nz++;
                        bw.Write(nz);
                        for (int i = 0; i < inSize; i++)
                        {
                            if (d.Observation[i] == 0f) continue;
                            bw.Write(i);
                            bw.Write(d.Observation[i]);
                        }
                        bw.Write(d.Legal.Length);
                        foreach (int a in d.Legal) bw.Write(a);
                        bw.Write(d.Chosen);
                        bw.Write(d.Policy != null);
                        if (d.Policy != null) foreach (float p in d.Policy) bw.Write(p);
                    }
                    var ret = game.Returns ?? new float[header.PlayerCount];
                    for (int i = 0; i < header.PlayerCount; i++) bw.Write(i < ret.Length ? ret[i] : 0f);
                }
                var bytes = ms.ToArray();
                w.Write((byte)1);
                w.Write(bytes.Length);
                w.Write(bytes);
                w.Write(Crc32.Compute(bytes, 0, bytes.Length));
            }
        }

        /// <summary>終端を書く。</summary>
        public static void WriteEnd(BinaryWriter w) => w.Write((byte)0);

        /// <summary>見出しを読む。</summary>
        public static GmrHeader ReadHeader(BinaryReader r)
        {
            var magic = r.ReadBytes(4);
            if (magic.Length != 4 || magic[0] != Magic[0] || magic[1] != Magic[1] || magic[2] != Magic[2] || magic[3] != Magic[3])
                throw new InvalidDataException("not a .gmr file");
            int version = r.ReadUInt16();
            if (version > CurrentVersion) throw new InvalidDataException(".gmr version " + version + " is newer than supported " + CurrentVersion);
            var o = JsonValue.Parse(ReadString(r));
            return new GmrHeader
            {
                Input = ShapeFromJson(o.Get("input")),
                PolicySize = o.GetInt("policySize", 0),
                PlayerCount = o.GetInt("players", 2),
                SchemaVersion = o.GetString("schema", ""),
                Game = o.GetString("game", ""),
            };
        }

        /// <summary>次の 1 局を読む（終端・ファイルの終わり・書きかけのブロックなら null）。CRC が合わなければ例外。</summary>
        public static GmrGame ReadGame(BinaryReader r, GmrHeader header)
        {
            int tag;
            try { tag = r.ReadByte(); }
            catch (EndOfStreamException) { return null; }
            if (tag == 0) return null;
            if (tag != 1) throw new InvalidDataException("unknown .gmr block tag " + tag);
            byte[] bytes;
            uint crc;
            try
            {
                int len = r.ReadInt32();
                bytes = r.ReadBytes(len);
                if (bytes.Length != len) return null;
                crc = r.ReadUInt32();
            }
            catch (EndOfStreamException)
            {
                return null; // 書きかけのブロック
            }
            if (Crc32.Compute(bytes, 0, bytes.Length) != crc) throw new InvalidDataException(".gmr block CRC mismatch");
            var g = new GmrGame();
            using (var br = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8))
            {
                g.Metadata = JsonValue.Parse(ReadString(br));
                int n = br.ReadInt32();
                int inSize = header.Input.Size;
                for (int k = 0; k < n; k++)
                {
                    var d = new GmrDecision { Player = br.ReadByte(), Ply = br.ReadInt32(), TokenCount = br.ReadInt32(), Observation = new float[inSize] };
                    int nz = br.ReadInt32();
                    for (int i = 0; i < nz; i++)
                    {
                        int at = br.ReadInt32();
                        float v = br.ReadSingle();
                        if ((uint)at >= (uint)inSize) throw new InvalidDataException("observation index out of range");
                        d.Observation[at] = v;
                    }
                    int nl = br.ReadInt32();
                    d.Legal = new int[nl];
                    for (int i = 0; i < nl; i++) d.Legal[i] = br.ReadInt32();
                    d.Chosen = br.ReadInt32();
                    if (br.ReadBoolean())
                    {
                        d.Policy = new float[nl];
                        for (int i = 0; i < nl; i++) d.Policy[i] = br.ReadSingle();
                    }
                    g.Decisions.Add(d);
                }
                g.Returns = new float[header.PlayerCount];
                for (int i = 0; i < header.PlayerCount; i++) g.Returns[i] = br.ReadSingle();
            }
            return g;
        }

        /// <summary>ファイルの全対局を読む。</summary>
        public static List<GmrGame> ReadAll(string path, out GmrHeader header) => ReadAll(path, out header, null);

        /// <summary>ファイルの全対局を読む。1 局読むたびに、読んだバイト数とファイルの大きさを progress に知らせる。</summary>
        /// <param name="path">.gmr ファイルのパス。</param>
        /// <param name="header">見出し。</param>
        /// <param name="progress">進み具合の通知（バイト単位。null なら呼ばない）。</param>
        public static List<GmrGame> ReadAll(string path, out GmrHeader header, ProgressCallback progress)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var r = new BinaryReader(fs, Encoding.UTF8))
            {
                long length = fs.Length;
                progress?.Invoke(0, length);
                header = ReadHeader(r);
                var list = new List<GmrGame>();
                GmrGame g;
                while ((g = ReadGame(r, header)) != null)
                {
                    list.Add(g);
                    progress?.Invoke(Math.Min(fs.Position, length), length);
                }
                progress?.Invoke(length, length);
                return list;
            }
        }

        /// <summary>見出しがエンコーダ・行動空間と合っているか確かめ、違いを列挙する（空なら互換）。</summary>
        public static List<string> FindDifferences(GmrHeader header, EncoderShape input, int policySize, int players, string schema)
        {
            var diff = new List<string>();
            if (header.Input != input) diff.Add("input shape: log " + header.Input + ", game " + input);
            if (header.PolicySize != policySize) diff.Add("action space: log " + header.PolicySize + ", game " + policySize);
            if (header.PlayerCount != players) diff.Add("players: log " + header.PlayerCount + ", game " + players);
            if ((header.SchemaVersion ?? "") != (schema ?? "")) diff.Add("schema: log \"" + header.SchemaVersion + "\", game \"" + schema + "\"");
            return diff;
        }

        private static JsonValue ShapeToJson(EncoderShape s)
        {
            var o = JsonValue.NewObject();
            o.Set("kind", s.Kind.ToString());
            switch (s.Kind)
            {
                case EncoderShapeKind.Vector: o.Set("features", s.Features); break;
                case EncoderShapeKind.Spatial: o.Set("channels", s.Channels); o.Set("height", s.Height); o.Set("width", s.Width); break;
                default: o.Set("maxTokens", s.MaxTokens); o.Set("tokenDim", s.TokenDim); o.Set("gridHeight", s.Height); o.Set("gridWidth", s.Width); break;
            }
            return o;
        }

        private static EncoderShape ShapeFromJson(JsonValue o)
        {
            if (o == null) throw new InvalidDataException(".gmr header has no input shape");
            switch (o.GetString("kind", "Vector"))
            {
                case "Spatial": return EncoderShape.Spatial(o.GetInt("channels", 1), o.GetInt("height", 1), o.GetInt("width", 1));
                case "Tokens": return EncoderShape.Tokens(o.GetInt("maxTokens", 1), o.GetInt("tokenDim", 1), o.GetInt("gridHeight", 0), o.GetInt("gridWidth", 0));
                default: return EncoderShape.Vector(o.GetInt("features", 1));
            }
        }

        private static void WriteString(BinaryWriter w, string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            w.Write(b.Length);
            w.Write(b);
        }

        private static string ReadString(BinaryReader r)
        {
            int n = r.ReadInt32();
            var b = r.ReadBytes(n);
            if (b.Length != n) throw new EndOfStreamException();
            return Encoding.UTF8.GetString(b);
        }
    }

    /// <summary>
    /// プレイログの記録 API。ゲームの実行中に、各プレイヤーの意思決定（観測・合法手・選んだ手）と対局の結果を .gmr に書く。
    /// Unity では M6 のラッパー（GameMindRecorder）がこれを使う。1 局ごとにブロックを書き出すので、途中で終了しても完結した対局は残る。
    /// </summary>
    public sealed class GameRecorder<TState, TAction> : IDisposable
    {
        private readonly IGameRules<TState, TAction> rules;
        private readonly IStateEncoder<TState> encoder;
        private readonly IActionSpace<TAction> actionSpace;
        private readonly BinaryWriter writer;
        private readonly GmrHeader header;
        private readonly ActionBuffer<TAction> legal = new ActionBuffer<TAction>(64);
        private readonly bool ownsStream;
        private GmrGame current;
        private int ply;

        /// <param name="stream">書き込み先。</param>
        /// <param name="rules">ルール（合法手の列挙に使う）。</param>
        /// <param name="encoder">観測のエンコーダ。</param>
        /// <param name="actionSpace">行動空間。</param>
        /// <param name="schemaVersion">スキーマの版。</param>
        /// <param name="gameName">ゲームの名前。</param>
        /// <param name="ownsStream">Dispose でストリームも閉じるか。</param>
        public GameRecorder(Stream stream, IGameRules<TState, TAction> rules, IStateEncoder<TState> encoder, IActionSpace<TAction> actionSpace,
            string schemaVersion = "", string gameName = "", bool ownsStream = true)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            this.rules = rules ?? throw new ArgumentNullException(nameof(rules));
            this.encoder = encoder ?? throw new ArgumentNullException(nameof(encoder));
            this.actionSpace = actionSpace ?? throw new ArgumentNullException(nameof(actionSpace));
            this.ownsStream = ownsStream;
            writer = new BinaryWriter(stream, Encoding.UTF8, !ownsStream);
            header = new GmrHeader { Input = encoder.Shape, PolicySize = actionSpace.Size, PlayerCount = rules.PlayerCount, SchemaVersion = schemaVersion ?? "", Game = gameName ?? "" };
            GmrFormat.WriteHeader(writer, header);
            writer.Flush();
        }

        /// <summary>ファイルに書く記録器を作る。</summary>
        public static GameRecorder<TState, TAction> Create(string path, GameDefinition<TState, TAction> game)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            return new GameRecorder<TState, TAction>(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read),
                game.Rules, game.Encoder, game.ActionSpace, game.SchemaVersion, game.Name);
        }

        /// <summary>書いた対局数。</summary>
        public int GamesWritten { get; private set; }

        /// <summary>対局を始める。metadata にはプレイヤーの強さなどを入れる（例：{"players":[{"name":"a","rating":1500},...]}）。</summary>
        public void BeginGame(JsonValue metadata = null)
        {
            current = new GmrGame { Metadata = metadata ?? JsonValue.NewObject() };
            ply = 0;
        }

        /// <summary>
        /// プレイヤー player が局面 state で action を選んだことを記録する（Step の前に呼ぶ）。policy は AI の方策（合法手の順、任意）。
        /// 同時手番では同じ手数の中で全員分を呼んでから <see cref="NextStep"/> を呼ぶ。
        /// </summary>
        public void RecordDecision(TState state, int player, TAction action, ReadOnlySpan<float> policy = default)
        {
            if (current == null) throw new InvalidOperationException("BeginGame has not been called");
            legal.Clear();
            rules.GetLegalActions(state, player, legal);
            var d = new GmrDecision { Player = player, Ply = ply, Observation = new float[encoder.Shape.Size], Legal = new int[legal.Count], Chosen = actionSpace.ToIndex(action) };
            d.TokenCount = encoder.Encode(state, player, d.Observation);
            for (int i = 0; i < legal.Count; i++) d.Legal[i] = actionSpace.ToIndex(legal[i]);
            if (!policy.IsEmpty)
            {
                if (policy.Length != legal.Count) throw new ArgumentException("policy must follow the legal action order");
                d.Policy = policy.ToArray();
            }
            current.Decisions.Add(d);
        }

        /// <summary>手数を 1 進める（ターン制では <see cref="RecordAndStep"/> が自動で呼ぶ）。</summary>
        public void NextStep() => ply++;

        /// <summary>ターン制の便利関数：記録してから手を進める（state を破壊的に更新する）。</summary>
        public void RecordAndStep(TState state, int player, TAction action, IRng rng)
        {
            RecordDecision(state, player, action);
            var arr = new TAction[] { action };
            rules.Step(state, arr, rng);
            NextStep();
        }

        /// <summary>対局を終えて書き出す。returns を省略すると state の結果を使う。</summary>
        public void EndGame(TState finalState, float[] returns = null)
        {
            if (current == null) throw new InvalidOperationException("BeginGame has not been called");
            if (returns == null)
            {
                returns = new float[rules.PlayerCount];
                rules.GetReturns(finalState, returns);
            }
            current.Returns = returns;
            GmrFormat.WriteGame(writer, header, current);
            writer.Flush();
            GamesWritten++;
            current = null;
        }

        /// <summary>終端を書いて閉じる。</summary>
        public void Dispose()
        {
            GmrFormat.WriteEnd(writer);
            writer.Flush();
            if (ownsStream) writer.Dispose();
        }
    }
}
