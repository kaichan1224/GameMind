using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GameMind.Balance;
using GameMind.Neural;

namespace GameMind.Llm
{
    /// <summary>LLM が出した調整案 1 つ（検証前）。</summary>
    public sealed class BalanceProposal
    {
        internal BalanceProposal(string name, double[] values, List<ParameterChange> changes, string rationale, string expectedEffect)
        {
            Name = name;
            Values = values;
            Changes = changes;
            Rationale = rationale;
            ExpectedEffect = expectedEffect;
        }

        /// <summary>案の名前。</summary>
        public string Name { get; }

        /// <summary>案の値の組（調整する空間の並び。変えない項目は今の値）。</summary>
        public double[] Values { get; }

        /// <summary>変更（範囲に切り詰めた後）。</summary>
        public IReadOnlyList<ParameterChange> Changes { get; }

        /// <summary>理由（レポートの事実に基づく説明）。</summary>
        public string Rationale { get; }

        /// <summary>期待する効果。</summary>
        public string ExpectedEffect { get; }
    }

    /// <summary>
    /// バランスの調整案を LLM に出させる（RuleSmith 型の分担：LLM は仮説と説明、検証は対局のシミュレーション）。
    /// <para>レポートの事実（問題点・得点・面白さの指標・感度）と、調整してよい数値の一覧（範囲つき）だけを渡す。
    /// 応答の数値は範囲に切り詰め、一覧にない名前は捨てる。出た案は <see cref="BalanceExplorer{TState,TAction}.Compare"/> で検証してから使うこと。</para>
    /// 探索のホットパスからは呼ばない。
    /// </summary>
    public sealed class LlmBalanceAdvisor
    {
        private readonly ILlmClient client;

        /// <param name="client">LLM の窓口。</param>
        /// <param name="gameDescription">ゲームの説明（ルールの要点。system プロンプトに入る）。</param>
        public LlmBalanceAdvisor(ILlmClient client, string gameDescription)
        {
            this.client = client ?? throw new ArgumentNullException(nameof(client));
            GameDescription = gameDescription ?? "";
        }

        /// <summary>ゲームの説明。</summary>
        public string GameDescription { get; }

        /// <summary>出させる案の最大数。</summary>
        public int MaxProposals { get; set; } = 3;

        /// <summary>1 案あたりの変更の最大数（小さな変更から試すため）。</summary>
        public int MaxChangesPerProposal { get; set; } = 4;

        /// <summary>出力の最大トークン数。</summary>
        public int MaxTokens { get; set; } = 2048;

        /// <summary>モデル名（null ならクライアントの既定）。</summary>
        public string Model { get; set; }

        /// <summary>LLM に渡す事実の JSON を作る。</summary>
        public JsonValue BuildFacts(BalanceReport report, ParameterSpace space, ObjectiveResult objective = null, IReadOnlyList<SensitivityEntry> sensitivity = null)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (space == null) throw new ArgumentNullException(nameof(space));
            var facts = JsonValue.NewObject();
            var r = report.ToJson();
            facts.Set("games", report.Games);
            facts.Set("issues", r["issues"]);
            facts.Set("seats", r["seats"]);
            if (r["options"] != null) facts.Set("options", r["options"]);
            if (r["matchups"] != null) facts.Set("matchups", r["matchups"]);
            if (r["actions"] != null)
            {
                var acts = JsonValue.NewArray();
                var all = r["actions"];
                for (int i = 0; i < all.Count && i < 20; i++) acts.Add(all[i]);
                facts.Set("actions", acts);
            }
            facts.Set("fun", r["fun"]);
            if (r["skill"] != null) facts.Set("skill", r["skill"]);
            var ps = JsonValue.NewArray();
            foreach (var p in space.Parameters)
            {
                var o = JsonValue.NewObject().Set("name", p.Name).Set("current", p.Current).Set("min", p.Min).Set("max", p.Max);
                if (p.IsInteger) o.Set("integer", true);
                if (!string.IsNullOrEmpty(p.Description)) o.Set("description", p.Description);
                ps.Add(o);
            }
            facts.Set("parameters", ps);
            if (objective != null)
            {
                var t = JsonValue.NewObject().Set("loss", Math.Round(objective.Loss, 4));
                foreach (var term in objective.Terms) if (term.Penalty > 0) t.Set(term.Name, Math.Round(term.Penalty, 4));
                facts.Set("objective", t);
            }
            if (sensitivity != null && sensitivity.Count > 0)
            {
                var sens = JsonValue.NewArray();
                foreach (var e in sensitivity)
                {
                    var eff = JsonValue.NewObject();
                    for (int i = 0; i < e.Effects.Count && i < 4; i++) eff.Set(e.Effects[i].Key, Math.Round(e.Effects[i].Value, 4));
                    sens.Add(JsonValue.NewObject().Set("parameter", e.Parameter).Set("low", e.Low).Set("high", e.High).Set("effectsHighMinusLow", eff));
                }
                facts.Set("sensitivity", sens);
            }
            return facts;
        }

        /// <summary>構造化出力用の JSON Schema。</summary>
        public string JsonSchema()
        {
            var change = JsonValue.NewObject().Set("type", "object")
                .Set("properties", JsonValue.NewObject()
                    .Set("parameter", JsonValue.NewObject().Set("type", "string"))
                    .Set("value", JsonValue.NewObject().Set("type", "number")))
                .Set("required", JsonValue.NewArray().Add(JsonValue.From("parameter")).Add(JsonValue.From("value")))
                .Set("additionalProperties", false);
            var proposal = JsonValue.NewObject().Set("type", "object")
                .Set("properties", JsonValue.NewObject()
                    .Set("name", JsonValue.NewObject().Set("type", "string"))
                    .Set("rationale", JsonValue.NewObject().Set("type", "string"))
                    .Set("expectedEffect", JsonValue.NewObject().Set("type", "string"))
                    .Set("changes", JsonValue.NewObject().Set("type", "array").Set("items", change)))
                .Set("required", JsonValue.NewArray().Add(JsonValue.From("name")).Add(JsonValue.From("rationale")).Add(JsonValue.From("expectedEffect")).Add(JsonValue.From("changes")))
                .Set("additionalProperties", false);
            return JsonValue.NewObject().Set("type", "object")
                .Set("properties", JsonValue.NewObject().Set("proposals", JsonValue.NewObject().Set("type", "array").Set("items", proposal)))
                .Set("required", JsonValue.NewArray().Add(JsonValue.From("proposals")))
                .Set("additionalProperties", false).ToString();
        }

        /// <summary>要求を作る（system は固定の指示とゲームの説明、user は事実の JSON）。</summary>
        public LlmRequest BuildRequest(BalanceReport report, ParameterSpace space, ObjectiveResult objective = null, IReadOnlyList<SensitivityEntry> sensitivity = null)
        {
            var facts = BuildFacts(report, space, objective, sensitivity);
            string system =
                "あなたは対戦ゲームのバランス調整を担当するゲームデザイナーです。AI 同士の対戦シミュレーションの集計（事実の JSON）を読み、" +
                "公平さ（選択肢・席の得点が 50% に近い）と面白さ（逆転がある、終盤まで勝負が分からない、考える余地のある手番）を両立させる数値の調整案を出してください。\n" +
                "規則：\n" +
                "- 変えてよいのは parameters に挙げた数値だけ。範囲（min〜max）の中で、integer なら整数。\n" +
                "- 1 案あたりの変更は " + MaxChangesPerProposal + " 個まで、案は " + MaxProposals + " 個まで。小さな変更から。性格の違う案（例：強い選択肢を弱める案と、弱い選択肢を強める案）を並べる。\n" +
                "- 理由は事実の数値（issues・options・fun・sensitivity）を引いて日本語で書く。事実にないことを断定しない。\n" +
                "- 案はこの後シミュレーションで検証されるので、期待する効果を測れる言葉（どの指標がどちらに動くか）で書く。\n" +
                "- 出力は JSON：{\"proposals\": [{\"name\": 案の名前, \"rationale\": 理由, \"expectedEffect\": 期待する効果, \"changes\": [{\"parameter\": 名前, \"value\": 新しい値}]}]}\n" +
                (string.IsNullOrEmpty(GameDescription) ? "" : "\nゲームの説明：\n" + GameDescription + "\n");
            return new LlmRequest
            {
                Model = Model,
                System = system,
                User = "シミュレーションの集計：\n" + facts,
                MaxTokens = MaxTokens,
                JsonSchema = JsonSchema(),
                Purpose = "balance",
            };
        }

        /// <summary>
        /// 応答を案にする。値は範囲に切り詰め、一覧にない名前・数でない値は捨てて warnings に理由を足す。変更のない案は捨てる。
        /// </summary>
        public List<BalanceProposal> Parse(string text, ParameterSpace space, List<string> warnings = null)
        {
            if (space == null) throw new ArgumentNullException(nameof(space));
            var root = LlmJson.ParseObject(text);
            var arr = root["proposals"];
            if (arr == null || arr.Kind != JsonKind.Array) throw new LlmException("the response has no 'proposals' array");
            var list = new List<BalanceProposal>();
            for (int i = 0; i < arr.Count && list.Count < MaxProposals; i++)
            {
                var p = arr[i];
                if (p == null || p.Kind != JsonKind.Object) continue;
                var values = space.Defaults();
                var changes = p["changes"];
                int used = 0;
                if (changes != null && changes.Kind == JsonKind.Array)
                {
                    for (int j = 0; j < changes.Count; j++)
                    {
                        var c = changes[j];
                        if (c == null || c.Kind != JsonKind.Object) continue;
                        string name = c["parameter"]?.Kind == JsonKind.String ? c["parameter"].StringValue : null;
                        int idx = name == null ? -1 : space.IndexOf(name);
                        if (idx < 0)
                        {
                            warnings?.Add("unknown parameter ignored: " + (name ?? "(none)"));
                            continue;
                        }
                        var v = c["value"];
                        if (v == null || v.Kind != JsonKind.Number)
                        {
                            warnings?.Add("non-numeric value ignored: " + name);
                            continue;
                        }
                        if (used >= MaxChangesPerProposal)
                        {
                            warnings?.Add("too many changes; ignored: " + name);
                            continue;
                        }
                        double clamped = space[idx].Clamp(v.NumberValue);
                        if (Math.Abs(clamped - v.NumberValue) > 1e-9) warnings?.Add(name + " clamped to " + BalanceParameter.Format(clamped));
                        values[idx] = clamped;
                        used++;
                    }
                }
                var diff = space.Changes(values);
                if (diff.Count == 0)
                {
                    warnings?.Add("proposal without changes ignored: " + p.GetString("name", "#" + (i + 1)));
                    continue;
                }
                list.Add(new BalanceProposal(p.GetString("name", "案 " + (i + 1)), values, diff, p.GetString("rationale", ""), p.GetString("expectedEffect", "")));
            }
            return list;
        }

        /// <summary>LLM に案を出させる（失敗は <see cref="LlmException"/>）。</summary>
        public async Task<List<BalanceProposal>> AdviseAsync(BalanceReport report, ParameterSpace space, ObjectiveResult objective = null,
            IReadOnlyList<SensitivityEntry> sensitivity = null, List<string> warnings = null, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(report, space, objective, sensitivity);
            var response = await client.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsIncomplete) throw new LlmException("incomplete response (" + response.StopReason + ")");
            return Parse(response.Text, space, warnings);
        }
    }
}
