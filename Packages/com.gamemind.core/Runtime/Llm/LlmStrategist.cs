using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GameMind.Neural;

namespace GameMind.Llm
{
    /// <summary>方針のパラメータ 1 つ（名前・範囲・既定値・意味）。</summary>
    public sealed class StrategyParameter
    {
        public StrategyParameter(string name, float min, float max, float defaultValue, string description)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("name is required", nameof(name));
            if (!(min <= max)) throw new ArgumentException("min must be <= max");
            Name = name;
            Min = min;
            Max = max;
            Default = Math.Max(min, Math.Min(max, defaultValue));
            Description = description ?? "";
        }

        public string Name { get; }
        public float Min { get; }
        public float Max { get; }
        public float Default { get; }
        public string Description { get; }

        /// <summary>範囲に切り詰める（NaN は既定値）。</summary>
        public float Clamp(double v) => double.IsNaN(v) ? Default : (float)Math.Max(Min, Math.Min(Max, v));
    }

    /// <summary>
    /// LLM に決めさせる方針の定義。評価器が読む数値（攻めの度合い、理想の距離など）を、範囲と意味つきで並べる。
    /// </summary>
    public sealed class StrategySchema
    {
        private readonly List<StrategyParameter> parameters = new List<StrategyParameter>();

        /// <summary>パラメータの一覧。</summary>
        public IReadOnlyList<StrategyParameter> Parameters => parameters;

        /// <summary>パラメータを足す（同じ名前は不可）。</summary>
        public StrategySchema Add(string name, float min, float max, float defaultValue, string description)
        {
            if (IndexOf(name) >= 0) throw new ArgumentException("duplicate parameter: " + name, nameof(name));
            parameters.Add(new StrategyParameter(name, min, max, defaultValue, description));
            return this;
        }

        /// <summary>名前の位置（なければ −1）。</summary>
        public int IndexOf(string name)
        {
            for (int i = 0; i < parameters.Count; i++)
                if (parameters[i].Name == name) return i;
            return -1;
        }

        /// <summary>すべて既定値の方針。</summary>
        public StrategyDirective Defaults()
        {
            var v = new float[parameters.Count];
            for (int i = 0; i < v.Length; i++) v[i] = parameters[i].Default;
            return new StrategyDirective(this, v, "", 0);
        }

        /// <summary>構造化出力用の JSON Schema（範囲は説明に書き、受け取った値はこちらで切り詰める）。</summary>
        public string ToJsonSchema()
        {
            var props = JsonValue.NewObject();
            var req = JsonValue.NewArray();
            foreach (var p in parameters)
            {
                props.Set(p.Name, JsonValue.NewObject().Set("type", "number")
                    .Set("description", p.Description + " (" + LlmJson.Number(p.Min) + "〜" + LlmJson.Number(p.Max) + ")"));
                req.Add(JsonValue.From(p.Name));
            }
            var paramObj = JsonValue.NewObject().Set("type", "object").Set("properties", props).Set("required", req).Set("additionalProperties", false);
            var root = JsonValue.NewObject().Set("type", "object")
                .Set("properties", JsonValue.NewObject()
                    .Set("intent", JsonValue.NewObject().Set("type", "string"))
                    .Set("parameters", paramObj))
                .Set("required", JsonValue.NewArray().Add(JsonValue.From("intent")).Add(JsonValue.From("parameters")))
                .Set("additionalProperties", false);
            return root.ToString();
        }
    }

    /// <summary>
    /// 決まった方針（不変）。評価器はホットパスで <see cref="Get(int)"/>（位置）を読む。名前での参照は準備のときに <see cref="StrategySchema.IndexOf"/> で位置にしておく。
    /// </summary>
    public sealed class StrategyDirective
    {
        private readonly float[] values;

        internal StrategyDirective(StrategySchema schema, float[] values, string intent, int version)
        {
            Schema = schema;
            this.values = values;
            Intent = intent ?? "";
            Version = version;
        }

        /// <summary>方針の定義。</summary>
        public StrategySchema Schema { get; }

        /// <summary>LLM が述べた意図（説明に使える。既定の方針では空）。</summary>
        public string Intent { get; }

        /// <summary>何回目の更新で決まった方針か（既定は 0）。</summary>
        public int Version { get; }

        /// <summary>位置 index の値。</summary>
        public float Get(int index) => values[index];

        /// <summary>名前の値（ない名前は例外）。</summary>
        public float Get(string name)
        {
            int i = Schema.IndexOf(name);
            if (i < 0) throw new KeyNotFoundException(name);
            return values[i];
        }

        public override string ToString()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < values.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(Schema.Parameters[i].Name).Append('=').Append(values[i].ToString("0.###", CultureInfo.InvariantCulture));
            }
            if (Intent.Length > 0) sb.Append(" (").Append(Intent).Append(')');
            return sb.ToString();
        }
    }

    /// <summary>
    /// 遅い層の方針決定：数秒〜数十秒ごと（ゲーム内の時間で）に局面の要約を LLM に渡し、<see cref="StrategySchema"/> の数値を決めさせる。
    /// 評価器は <see cref="Current"/> を読んで重みに使う（読むのはロックなし）。
    /// <para>
    /// 更新は非同期で、待っている間も探索は前の方針で動く。範囲外の値は切り詰め、未知の名前は捨て、欠けた値は前の方針の値のまま。
    /// 失敗したら前の方針を保つ。乱数・時刻を使わないので、<see cref="CachingLlmClient"/> の記録があれば同じ方針の列を再現できる。
    /// </para>
    /// </summary>
    public sealed class LlmStrategist
    {
        private readonly ILlmClient client;
        private readonly object gate = new object();
        private volatile StrategyDirective current;
        private Task<StrategyDirective> pending;
        private double lastRequestTime = double.NegativeInfinity;

        /// <param name="client">LLM。</param>
        /// <param name="schema">方針の定義。</param>
        /// <param name="gameDescription">ゲームと方針の使われ方の説明（system に入る）。</param>
        public LlmStrategist(ILlmClient client, StrategySchema schema, string gameDescription)
        {
            this.client = client ?? throw new ArgumentNullException(nameof(client));
            Schema = schema ?? throw new ArgumentNullException(nameof(schema));
            if (schema.Parameters.Count == 0) throw new ArgumentException("the schema has no parameter", nameof(schema));
            GameDescription = gameDescription ?? "";
            current = schema.Defaults();
        }

        public StrategySchema Schema { get; }

        public string GameDescription { get; }

        /// <summary>いまの方針（最初は既定値）。</summary>
        public StrategyDirective Current => current;

        /// <summary>更新の最短間隔（ゲーム内の秒）。<see cref="RequestUpdate"/> はこれより短い間隔の要求を無視する。</summary>
        public double IntervalSeconds { get; set; } = 10.0;

        /// <summary>モデル名（null ならクライアントの既定）。</summary>
        public string Model { get; set; }

        /// <summary>出力の最大トークン数。</summary>
        public int MaxTokens { get; set; } = 1000;

        /// <summary>更新中か。</summary>
        public bool IsUpdating
        {
            get { lock (gate) return pending != null && !pending.IsCompleted; }
        }

        /// <summary>直前の失敗の理由（成功なら null）。</summary>
        public string LastError { get; private set; }

        /// <summary>
        /// ゲームのループから毎フレーム呼んでよい：前回の要求から <see cref="IntervalSeconds"/> 経っていて更新中でなければ、更新を始める。
        /// 始めたら true。結果は届きしだい <see cref="Current"/> に反映される。
        /// </summary>
        /// <param name="gameTimeSeconds">ゲーム内の時刻（秒）。実時間ではなくゲームの時間を渡す（再現性のため）。</param>
        /// <param name="situation">局面の要約（文章）。</param>
        public bool RequestUpdate(double gameTimeSeconds, string situation)
        {
            lock (gate)
            {
                if (pending != null && !pending.IsCompleted) return false;
                if (gameTimeSeconds - lastRequestTime < IntervalSeconds) return false;
                lastRequestTime = gameTimeSeconds;
                pending = UpdateAsync(situation);
                return true;
            }
        }

        /// <summary>方針を更新して返す（失敗したら前の方針を返す。例外は取り消しだけ）。</summary>
        public async Task<StrategyDirective> UpdateAsync(string situation, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(situation);
            try
            {
                var r = await client.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
                if (r.IsIncomplete) throw new LlmException("incomplete response (" + r.StopReason + ")");
                var d = Parse(r.Text, current);
                current = d;
                LastError = null;
                return d;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                return current;
            }
        }

        /// <summary>送る要求を組み立てる（送らない）。</summary>
        public LlmRequest BuildRequest(string situation)
        {
            var system = new StringBuilder();
            system.Append("あなたはゲーム AI の監督です。数秒ごとに戦況の要約を読み、AI の方針を数値で決めます。\n");
            system.Append("細かい操作は探索 AI が行うので、あなたは大局的な方針だけを決めます。\n");
            system.Append("- parameters には、すべてのパラメータの値を範囲内で入れる。\n");
            system.Append("- intent には方針の意図を 1 文で書く（プレイヤーに表示されることがある）。\n");
            if (GameDescription.Length > 0) system.Append("\nゲームの説明:\n").Append(GameDescription).Append('\n');
            system.Append("\nパラメータ:\n");
            foreach (var p in Schema.Parameters)
                system.Append("- ").Append(p.Name).Append("（").Append(LlmJson.Number(p.Min)).Append("〜").Append(LlmJson.Number(p.Max))
                    .Append("、既定 ").Append(LlmJson.Number(p.Default)).Append("）: ").Append(p.Description).Append('\n');
            string schema = Schema.ToJsonSchema();
            system.Append("\n出力は次の JSON Schema に従う JSON だけ:\n").Append(schema).Append('\n');

            var user = new StringBuilder();
            user.Append("いまの方針: ").Append(current.ToString()).Append('\n');
            user.Append("戦況:\n").Append(situation ?? "").Append('\n');
            return new LlmRequest { Model = Model, System = system.ToString(), User = user.ToString(), MaxTokens = MaxTokens, JsonSchema = schema, Purpose = "strategy" };
        }

        /// <summary>応答を読み、範囲に切り詰めた方針にする。欠けた値は previous の値。</summary>
        public StrategyDirective Parse(string text, StrategyDirective previous)
        {
            var o = LlmJson.ParseObject(text);
            var ps = o.Get("parameters");
            if (ps == null || ps.Kind != JsonKind.Object) throw new LlmException("'parameters' is missing");
            var values = new float[Schema.Parameters.Count];
            int set = 0;
            for (int i = 0; i < values.Length; i++)
            {
                var p = Schema.Parameters[i];
                var v = ps.Get(p.Name);
                if (v != null && v.Kind == JsonKind.Number)
                {
                    values[i] = p.Clamp(v.NumberValue);
                    set++;
                }
                else values[i] = previous != null ? previous.Get(i) : p.Default;
            }
            if (set == 0) throw new LlmException("no known parameter in the response");
            return new StrategyDirective(Schema, values, o.GetString("intent", ""), (previous?.Version ?? 0) + 1);
        }
    }
}
