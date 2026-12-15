# GameMind.Llm

[← index](README.md)

<a id="advisedrules-tstate-taction"></a>
## class AdvisedRules<TState, TAction>

ルールのデコレータ：`Llm.LlmAdviceStore` にある助言の手（LLM の提案を含む）を、 `IActionSampler` の候補の先頭に加える。残りは元のルールのサンプラー（なければ合法手）で埋める。 連続値の行動で LLM に具体的な値（「仰角 38°、強さ 0.7」など）を提案させるときに使う。 元のルールの拡張（`IStateHasher`・`IChanceOutcomes`・`ISolverHints` など）は `IRuleExtensionSource` を通して探索にそのまま見せる。

| メンバー | 説明 |
| --- | --- |
| `AdvisedRules(IGameRules<TState, TAction> inner, LlmAdviceStore<TState, TAction> store)` |  |
| `object ExtensionSource { get; }` | 中のルール（拡張インターフェースの探し先）。 |
| `float MaxAdvisedFraction { get; set; }` | 候補のうち、助言の手に使う割合の上限（0〜1）。 |
| `int PlayerCount { get; }` |  |
| `TState Clone(TState state)` |  |
| `TState Determinize(TState state, int observer, IRng rng)` |  |
| `void GetActivePlayers(TState state, ActionBuffer<int> result)` |  |
| `void GetLegalActions(TState state, int player, ActionBuffer<TAction> result)` |  |
| `void GetReturns(TState state, Span<float> result)` |  |
| `bool IsTerminal(TState state)` |  |
| `void SampleActions(TState state, int player, int count, IRng rng, ActionBuffer<TAction> result)` |  |
| `void Step(TState state, ReadOnlySpan<TAction> jointAction, IRng rng)` |  |

<a id="balanceproposal"></a>
## class BalanceProposal

LLM が出した調整案 1 つ（検証前）。

| メンバー | 説明 |
| --- | --- |
| `IReadOnlyList<ParameterChange> Changes { get; }` | 変更（範囲に切り詰めた後）。 |
| `string ExpectedEffect { get; }` | 期待する効果。 |
| `string Name { get; }` | 案の名前。 |
| `string Rationale { get; }` | 理由（レポートの事実に基づく説明）。 |
| `double[] Values { get; }` | 案の値の組（調整する空間の並び。変えない項目は今の値）。 |

<a id="cachingllmclient"></a>
## class CachingLlmClient

応答をキャッシュする `Llm.ILlmClient` のデコレータ。キーは `Llm.LlmRequest.ContentKey`。 同じ要求は 1 度しか送らない（同時に来た同じ要求も 1 回にまとめる）。料金と待ち時間の節約。`Llm.CachingLlmClient.Save` / `Llm.CachingLlmClient.Load` で JSON Lines に書き出せる。記録を読み込めば、LLM を使った自己対戦やテストを再現できる。`Llm.CachingLlmClient.ReplayOnly` では未記録の要求を送らずに失敗させる（CI など、API キーのない環境用）。 途中で打ち切られた応答・断られた応答（`Llm.LlmResponse.IsIncomplete`）はキャッシュしない。 中のクライアントが `Llm.ILlmClientIdentity` を実装していれば、記録にその識別子（既定のモデル・effort など）を残し、 識別子が違う記録は使わずに送り直す（要求にモデルを書かずにクライアント側の設定を変えたとき、古い応答を再生しないため）。 識別子のない記録（以前の記録、`Llm.CachingLlmClient.Put`）と、中のクライアントがない再生専用の場合は識別子を問わない。

| メンバー | 説明 |
| --- | --- |
| `CachingLlmClient(ILlmClient inner)` |  |
| `int Count { get; }` | 記録している応答の数。 |
| `int Hits { get; }` | キャッシュから返した回数。 |
| `int Misses { get; }` | 実際に送った回数。 |
| `bool ReplayOnly { get; set; }` | 未記録の要求を送らずに `Llm.LlmException` にする。 |
| `Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = null)` |  |
| `int Load(TextReader reader)` | JSON Lines の記録を読み込む（同じキーは上書き）。読み込んだ件数を返す。 |
| `void Put(LlmRequest request, string text)` | 応答を直接登録する（テストや、手で用意した応答を使うとき）。 |
| `void Save(TextWriter writer)` | 記録を JSON Lines（1 行 1 応答、キーの順）で書き出す。 |

<a id="iactioncodec-tstate-taction"></a>
## interface IActionCodec<TState, TAction>

局面と行動を LLM 向けの文章にする（ゲームごとに実装する）。合法性の判定はルールの仕事で、LLM には任せない。

| メンバー | 説明 |
| --- | --- |
| `string DescribeState(TState state, int player)` | player から見た局面の説明（隠し情報は player に見えるものだけ）。 |
| `string FormatAction(TAction action)` | 行動の短い表記（`Llm.IActionCodec.TryParseAction` で読み戻せる形。例："e4"、"angle=38.5 power=0.72"）。 |
| `bool TryParseAction(TState state, int player, string text, out TAction action)` | LLM が書いた行動を読む。state で player に合法な手として読めたときだけ true。 |

<a id="illmclient"></a>
## interface ILlmClient

LLM の窓口。GameMind は HTTP の実装を持たない。Claude には `GameMind.Claude.ClaudeLlmClient`（.NET）を、 Unity では利用者のサーバー経由などの実装を渡す（API キーをゲームのビルドに入れないため）。 探索のホットパスからは呼ばれない。実装はスレッドセーフにすること（ワーカースレッドから呼ばれうる）。

| メンバー | 説明 |
| --- | --- |
| `Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = null)` | 要求を送り、応答を返す。失敗は例外（`Llm.LlmException` など）。 |

<a id="illmclientidentity"></a>
## interface ILlmClientIdentity

LLM クライアントの識別子（任意の拡張）。要求に書かれていないのに応答を変える設定（既定のモデル・effort など）を 1 つの文字列にして返す。`Llm.CachingLlmClient` はこれが違う記録を再生しない。

| メンバー | 説明 |
| --- | --- |
| `string CacheIdentity { get; }` | 応答を変えるクライアント側の設定をまとめた文字列（例："claude-opus-5-5\|effort=low"）。 |

<a id="llmactionadvisor-tstate-taction"></a>
## class LlmActionAdvisor<TState, TAction>

LLM に局面と候補の手を見せ、有望な手への重みと新しい候補の提案を受け取る。結果は `Llm.LlmActionAdvisor.Store` に置かれ、 `Llm.LlmPriorEvaluator`（事前確率への混合）と `Llm.AdvisedRules`（候補の追加）が使う。 探索は助言を待たない。相手の手番中・演出中など、時間のあるときに `Llm.LlmActionAdvisor.AdviseAsync` を呼んでおく。 失敗（通信・解析・断り）は null を返し、探索はそのまま評価器だけで動く。

| メンバー | 説明 |
| --- | --- |
| `LlmActionAdvisor(ILlmClient client, IGameRules<TState, TAction> rules, IActionCodec<TState, TAction> codec, string gameDescription, LlmAdviceStore<TState, TAction> store)` |  |
| `bool AllowProposals { get; set; }` | 候補にない手の提案を受け付けるか（連続値の行動で、LLM に具体的な値を出させるとき）。 |
| `string GameDescription { get; }` | ゲームの説明。 |
| `string LastError { get; }` | 直前の失敗の理由（成功なら null）。 |
| `int MaxCandidates { get; set; }` | LLM に見せる候補の最大数（多すぎると読みにくく、料金も増える）。 |
| `int MaxProposals { get; set; }` | 受け付ける提案の最大数。 |
| `int MaxTokens { get; set; }` | 出力の最大トークン数。 |
| `string Model { get; set; }` | モデル名（null ならクライアントの既定）。 |
| `LlmAdviceStore<TState, TAction> Store { get; }` | 助言の置き場。 |
| `Task<LlmAdvice<TAction>> AdviseAsync(TState state, int player, IReadOnlyList<TAction> candidates = null, string situation = null, CancellationToken cancellationToken = null)` | 助言を求め、成功したら `Llm.LlmActionAdvisor.Store` に置いて返す。失敗したら null（理由は `Llm.LlmActionAdvisor.LastError`）。 |
| `LlmRequest BuildRequest(TState state, int player, IReadOnlyList<TAction> candidates, string situation = null)` | 送る要求を組み立てる（送らない）。 |
| `List<TAction> Candidates(TState state, int player, IReadOnlyList<TAction> candidates)` | LLM に見せる候補（候補を省略したときは合法手、最大 `Llm.LlmActionAdvisor.MaxCandidates` 個）。 |
| `LlmAdvice<TAction> Parse(string text, TState state, int player, IReadOnlyList<TAction> candidates)` | 応答を読む。範囲外の id・読めない提案・合法でない提案は捨て、重みを合計 1 に正規化する。有効な手が 1 つもなければ `Llm.LlmException`。 |

<a id="llmadvice-taction"></a>
## class LlmAdvice<TAction>

LLM の助言：候補への重みと、候補になかった提案の手。

| メンバー | 説明 |
| --- | --- |
| `LlmAdvice(int player, IReadOnlyList<WeightedAction<TAction>> actions, int proposedCount, string rationale)` |  |
| `IReadOnlyList<WeightedAction<TAction>> Actions { get; }` | 重みつきの手（合計 1、重みの降順）。候補への重みと提案の手を含む。 |
| `int Player { get; }` | 助言の対象のプレイヤー。 |
| `int ProposedCount { get; }` | `Llm.LlmAdvice.Actions` のうち、渡した候補になく LLM が新しく提案した手の数。 |
| `string Rationale { get; }` | LLM が述べた理由（説明やログに使う）。 |
| `float WeightOf(TAction action, EqualityComparer<TAction> eq)` | action の重み（助言になければ 0）。割り当てなし。 |

<a id="llmadvicestore-tstate-taction"></a>
## class LlmAdviceStore<TState, TAction>

局面ごとの助言の置き場。書き込み（LLM の応答が届いたとき、まれ）はコピーオンライトで、 読み出し（探索のホットパス）はロックなし・割り当てなし。キーは局面のハッシュとプレイヤー。

| メンバー | 説明 |
| --- | --- |
| `LlmAdviceStore(Func<TState, ulong> hash)` |  |
| `int Count { get; }` | 記録している助言の数。 |
| `void Clear()` | すべて消す（対局の終わりなど）。 |
| `static LlmAdviceStore<TState, TAction> FromHasher(IStateHasher<TState> hasher)` | ルールの `IStateHasher` を使う。 |
| `void Put(TState state, LlmAdvice<TAction> advice)` | 助言を記録する（同じ局面・プレイヤーは上書き）。 |
| `bool TryGet(TState state, int player, out LlmAdvice<TAction> advice)` | 局面・プレイヤーの助言を探す。記録が空なら局面のハッシュも計算しない。 |

<a id="llmbalanceadvisor"></a>
## class LlmBalanceAdvisor

バランスの調整案を LLM に出させる（RuleSmith 型の分担：LLM は仮説と説明、検証は対局のシミュレーション）。 レポートの事実（問題点・得点・面白さの指標・感度）と、調整してよい数値の一覧（範囲つき）だけを渡す。 応答の数値は範囲に切り詰め、一覧にない名前は捨てる。出た案は `Balance.BalanceExplorer.Compare` で検証してから使うこと。 探索のホットパスからは呼ばない。

| メンバー | 説明 |
| --- | --- |
| `LlmBalanceAdvisor(ILlmClient client, string gameDescription)` |  |
| `string GameDescription { get; }` | ゲームの説明。 |
| `int MaxChangesPerProposal { get; set; }` | 1 案あたりの変更の最大数（小さな変更から試すため）。 |
| `int MaxProposals { get; set; }` | 出させる案の最大数。 |
| `int MaxTokens { get; set; }` | 出力の最大トークン数。 |
| `string Model { get; set; }` | モデル名（null ならクライアントの既定）。 |
| `Task<List<BalanceProposal>> AdviseAsync(BalanceReport report, ParameterSpace space, ObjectiveResult objective = null, IReadOnlyList<SensitivityEntry> sensitivity = null, List<string> warnings = null, CancellationToken cancellationToken = null)` | LLM に案を出させる（失敗は `Llm.LlmException`）。 |
| `JsonValue BuildFacts(BalanceReport report, ParameterSpace space, ObjectiveResult objective = null, IReadOnlyList<SensitivityEntry> sensitivity = null)` | LLM に渡す事実の JSON を作る。 |
| `LlmRequest BuildRequest(BalanceReport report, ParameterSpace space, ObjectiveResult objective = null, IReadOnlyList<SensitivityEntry> sensitivity = null)` | 要求を作る（system は固定の指示とゲームの説明、user は事実の JSON）。 |
| `string JsonSchema()` | 構造化出力用の JSON Schema。 |
| `List<BalanceProposal> Parse(string text, ParameterSpace space, List<string> warnings = null)` | 応答を案にする。値は範囲に切り詰め、一覧にない名前・数でない値は捨てて warnings に理由を足す。変更のない案は捨てる。 |

<a id="llmexception"></a>
## class LlmException

LLM の呼び出し・応答の解析の失敗。

| メンバー | 説明 |
| --- | --- |
| `LlmException(string message)` |  |
| `LlmException(string message, Exception inner)` |  |

<a id="llmfacts"></a>
## static class LlmFacts

説明の追加の事実（LLM に渡す JSON）を作る。

| メンバー | 説明 |
| --- | --- |
| `static JsonValue Concepts(IReadOnlyList<ConceptInsight> concepts)` | 概念の見立て。 |
| `static JsonValue WhyNot<TAction>(ContrastiveExplanation<TAction> c, IActionNamer<TAction> namer, IPlayerNamer players)` | 対比の説明（なぜ foil ではないか）。 |

<a id="llmjson"></a>
## static class LlmJson

LLM の応答から JSON を取り出す補助。

| メンバー | 説明 |
| --- | --- |
| `static string Number(double value)` | 数値を JSON 用の文字列にする（小数点はピリオド）。 |
| `static JsonValue ParseObject(string text)` | 応答の中の最初の JSON オブジェクトを読む（構造化出力でない応答で前後に文章やコードフェンスが付いていても読めるようにする）。 |
| `static string Quote(string s)` | JSON の文字列リテラルにする（引用符つき）。 |

<a id="llmnarrator-taction"></a>
## class LlmNarrator<TAction>

探索の説明（`Explanation`）を、LLM で自然な実況・解説の文章にする。 LLM に渡すのは探索が出した事実（勝率・次点との差・想定進行・相手の予測・反実仮想）だけで、 「与えた数値以外の事実を作らない」と指示する。LLM が失敗したら定型文（`Llm.LlmNarrator.Fallback`）を返すので、ゲームは止まらない。

| メンバー | 説明 |
| --- | --- |
| `LlmNarrator(ILlmClient client, string gameDescription, IActionNamer<TAction> actionNamer = null, IPlayerNamer playerNamer = null)` |  |
| `IActionNamer<TAction> ActionNamer { get; }` | 行動の名前の付け方。 |
| `IExplanationFormatter<TAction> Fallback { get; set; }` | LLM が失敗したときに使う定型文の書式。 |
| `string GameDescription { get; }` | ゲームの説明。 |
| `string Language { get; set; }` | 出力の言語（例："日本語"、"English"）。 |
| `NarrationCheck LastCheck { get; }` | 直前の呼び出しの最後の照合結果（照合しなかったら null）。 |
| `string LastError { get; }` | 直前の失敗の理由（成功なら null）。 |
| `bool LastUsedFallback { get; }` | 直前の呼び出しで定型文に切り替えたか。 |
| `int MaxCorrections { get; set; }` | 照合に落ちた解説を LLM に直させる回数の上限（既定 1。0 なら直させずに定型文へ）。 |
| `int MaxTokens { get; set; }` | 出力の最大トークン数。 |
| `string Model { get; set; }` | モデル名（null ならクライアントの既定）。 |
| `Func<int, int, string> OutcomeNamer { get; set; }` | 乱数の結果の表示名（結果, プレイヤー → 名前）。null なら結果別の勝率を事実に入れない。 |
| `IPlayerNamer PlayerNamer { get; }` | プレイヤーの名前の付け方。 |
| `string Style { get; set; }` | 文体の指示（例："実況アナウンサー風に 2 文で"、"初心者向けにやさしく 3 文以内で"）。 |
| `NarrationVerifier Verifier { get; set; }` | 解説を事実と照合する検査器（既定で有効）。不合格なら `Llm.LlmNarrator.MaxCorrections` 回まで直させ、それでも駄目なら定型文に戻す。 null にすると照合しない。 |
| `Task<string> AnswerAsync(Explanation<TAction> explanation, string question, JsonValue extraFacts = null, string fallback = null, bool requireChosenAction = false, CancellationToken cancellationToken = null)` | 説明についての質問に、探索の事実（extraFacts を加えたもの）だけを使って答える。照合に落ちたら直させ、それでも駄目なら fallback の文を返す。 「なぜ」以外の質問では、答えに選んだ手の名前がなくてもよい。対話型の説明は `Llm.LlmQuestionAnswerer` を使う。 |
| `LlmRequest BuildAnswerRequest(Explanation<TAction> explanation, string question, JsonValue extraFacts = null)` | 質問に答える要求を組み立てる（送らない）。 |
| `JsonValue BuildFacts(Explanation<TAction> e, CounterfactualReport<TAction> counterfactuals = null)` | LLM に渡す事実（JSON）。数値は百分率に丸めてある。 |
| `JsonValue BuildFacts(Explanation<TAction> e, CounterfactualReport<TAction> counterfactuals, JsonValue extraFacts)` | LLM に渡す事実（JSON）。extraFacts（オブジェクト）のメンバーを最後に加える。 |
| `LlmRequest BuildRequest(Explanation<TAction> explanation, CounterfactualReport<TAction> counterfactuals = null, string situation = null)` | 送る要求を組み立てる（送らない。プロンプトの確認・テスト用）。 |
| `LlmRequest BuildRequest(Explanation<TAction> explanation, CounterfactualReport<TAction> counterfactuals, string situation, JsonValue extraFacts)` | 送る要求を組み立てる（extraFacts のメンバーを事実に加える）。 |
| `Task<string> NarrateAsync(Explanation<TAction> explanation, CounterfactualReport<TAction> counterfactuals = null, string situation = null, CancellationToken cancellationToken = null)` | 説明を文章にする。失敗したら `Llm.LlmNarrator.Fallback` の定型文を返す（例外を投げない。取り消しだけは伝える）。 |
| `Task<string> NarrateAsync(Explanation<TAction> explanation, CounterfactualReport<TAction> counterfactuals, string situation, JsonValue extraFacts, CancellationToken cancellationToken = null)` | 説明を文章にする。extraFacts（JSON のオブジェクト）のメンバーを事実に加える（例：`Llm.LlmFacts.Concepts` の概念、 `Llm.LlmFacts.WhyNot` の対比）。照合もそれを含めた事実で行う。 |

<a id="llmpriorevaluator-tstate-taction"></a>
## class LlmPriorEvaluator<TState, TAction>

評価器のデコレータ：`Llm.LlmAdviceStore` に助言がある局面では、事前確率を p = (1 − w)·p_評価器 + w·p_LLM に置き換える。助言のない局面では元の評価器そのまま（助言の記録が空なら追加の計算もない）。 価値は変えない。探索の判断は読みで決まり、LLM は「どこを先に読むか」にだけ影響する。

| メンバー | 説明 |
| --- | --- |
| `LlmPriorEvaluator(IEvaluator<TState, TAction> inner, LlmAdviceStore<TState, TAction> store, float weight = 0.3f)` |  |
| `int AppliedCount { get; }` | 助言を使った回数（確認用）。 |
| `float Weight { get; set; }` | LLM の重み w（0〜1）。 |
| `void Evaluate(TState state, EvaluationContext<TAction> context, IRng rng)` |  |

<a id="llmquestionanswerer-tstate-taction"></a>
## class LlmQuestionAnswerer<TState, TAction>

対話型の説明：AI の手についてのユーザーの質問（「なぜ右上じゃないの？」「運次第？」）に答える。 1) 質問の種類と名指しされた手を LLM に JSON で答えさせる（読めなければキーワードで判断）。 2) 種類に応じて探索を追加で行い（対比なら `Counterfactual.WhyNot`）、事実を加える。 3) `Llm.LlmNarrator.AnswerAsync` で、事実だけを使って答えさせ、照合に通らなければ定型文を返す。 探索のホットパスからは呼ばない（ユーザーが質問したときに 1 回ずつ使う）。

| メンバー | 説明 |
| --- | --- |
| `LlmQuestionAnswerer(ILlmClient client, LlmNarrator<TAction> narrator, IActionCodec<TState, TAction> codec)` |  |
| `Func<TState, int, IReadOnlyList<ConceptInsight>> Concepts { get; set; }` | 概念の見立て（局面, プレイヤー → 概念。`ConceptProbes.Explain` など）。null なら概念の質問には答えられない。 |
| `Counterfactual<TState, TAction> Counterfactual { get; set; }` | 「なぜ Y ではないか」で、Y を指したあとの相手の応手まで読み直す（null なら探索結果の統計だけで答える）。 |
| `string Model { get; set; }` | モデル名（null ならクライアントの既定）。 |
| `ulong Seed { get; set; }` | 対比の探索の乱数。 |
| `Task<QuestionAnswer<TAction>> AskAsync(string question, TState state, Explanation<TAction> explanation, CancellationToken cancellationToken = null)` | 質問に答える。 |
| `LlmRequest BuildClassifyRequest(string question, TState state, Explanation<TAction> explanation)` | 質問の種類を読む要求（送らない。テスト用）。 |
| `static QuestionKind ClassifyByKeywords(string question)` | LLM を使わずに、キーワードで質問の種類を決める（LLM が失敗したとき）。 |

<a id="llmrequest"></a>
## class LlmRequest

LLM への 1 回の要求。system は役割と固定の指示（ゲームの説明など、変わらない部分）、user は局面など毎回変わる部分にする （プロンプトキャッシュが効き、`Llm.CachingLlmClient` のキーも安定する）。

| メンバー | 説明 |
| --- | --- |
| `LlmRequest()` |  |
| `string JsonSchema { get; set; }` | 応答を JSON に制約するときの JSON Schema（文字列）。null なら自由な文章。 対応するクライアント（Claude の構造化出力など）は形式を保証し、対応しないクライアントは指示として扱う。 |
| `int MaxTokens { get; set; }` | 出力の最大トークン数。 |
| `string Model { get; set; }` | モデル名。null ならクライアントの既定。 |
| `string Purpose { get; set; }` | 用途のタグ（"narrate"・"advise"・"strategy" など）。記録と集計に使い、キャッシュのキーには含めない。 |
| `string System { get; set; }` | system プロンプト。 |
| `string User { get; set; }` | user メッセージ。 |
| `string ContentKey()` | 要求の内容（モデル・system・user・スキーマ・最大トークン）の安定したハッシュ（16 桁の 16 進数）。 環境に依存しない（FNV-1a 64 ビット、UTF-16 のコード単位）。 |

<a id="llmresponse"></a>
## class LlmResponse

LLM の応答。

| メンバー | 説明 |
| --- | --- |
| `LlmResponse(string text, string stopReason = "end_turn", bool fromCache = false, int inputTokens = 0, int outputTokens = 0)` |  |
| `bool FromCache { get; }` | キャッシュから返したか。 |
| `int InputTokens { get; }` | 入力トークン数（不明なら 0）。 |
| `bool IsIncomplete { get; }` | 途中で打ち切られた・断られたなど、内容を信頼できない応答か。 |
| `int OutputTokens { get; }` | 出力トークン数（不明なら 0）。 |
| `string StopReason { get; }` | 止まった理由（"end_turn"・"max_tokens"・"refusal" など）。 |
| `string Text { get; }` | 応答の文章（構造化出力なら JSON）。 |

<a id="llmstrategist"></a>
## class LlmStrategist

遅い層の方針決定：数秒〜数十秒ごと（ゲーム内の時間で）に局面の要約を LLM に渡し、`Llm.StrategySchema` の数値を決めさせる。 評価器は `Llm.LlmStrategist.Current` を読んで重みに使う（読むのはロックなし）。 更新は非同期で、待っている間も探索は前の方針で動く。範囲外の値は切り詰め、未知の名前は捨て、欠けた値は前の方針の値のまま。 失敗したら前の方針を保つ。乱数・時刻を使わないので、`Llm.CachingLlmClient` の記録があれば同じ方針の列を再現できる。

| メンバー | 説明 |
| --- | --- |
| `LlmStrategist(ILlmClient client, StrategySchema schema, string gameDescription)` |  |
| `StrategyDirective Current { get; }` | いまの方針（最初は既定値）。 |
| `string GameDescription { get; }` |  |
| `double IntervalSeconds { get; set; }` | 更新の最短間隔（ゲーム内の秒）。`Llm.LlmStrategist.RequestUpdate` はこれより短い間隔の要求を無視する。 |
| `bool IsUpdating { get; }` | 更新中か。 |
| `string LastError { get; }` | 直前の失敗の理由（成功なら null）。 |
| `int MaxTokens { get; set; }` | 出力の最大トークン数。 |
| `string Model { get; set; }` | モデル名（null ならクライアントの既定）。 |
| `StrategySchema Schema { get; }` |  |
| `LlmRequest BuildRequest(string situation)` | 送る要求を組み立てる（送らない）。 |
| `StrategyDirective Parse(string text, StrategyDirective previous)` | 応答を読み、範囲に切り詰めた方針にする。欠けた値は previous の値。 |
| `bool RequestUpdate(double gameTimeSeconds, string situation)` | ゲームのループから毎フレーム呼んでよい：前回の要求から `Llm.LlmStrategist.IntervalSeconds` 経っていて更新中でなければ、更新を始める。 始めたら true。結果は届きしだい `Llm.LlmStrategist.Current` に反映される。 |
| `Task<StrategyDirective> UpdateAsync(string situation, CancellationToken cancellationToken = null)` | 方針を更新して返す（失敗したら前の方針を返す。例外は取り消しだけ）。 |

<a id="narrationcheck"></a>
## class NarrationCheck

`Llm.NarrationVerifier` の照合結果。

| メンバー | 説明 |
| --- | --- |
| `bool IsValid { get; }` | 合格したか。 |
| `IReadOnlyList<string> Problems { get; }` | 見つかった問題（日本語の短い説明）。空なら合格。 |
| `string Summary { get; }` | 問題を「、」でつないだ文字列（合格なら空文字列）。 |

<a id="narrationverifier"></a>
## class NarrationVerifier

LLM が書いた解説を、渡した事実（JSON）と照合する。プロンプトで「事実にない数値を作らない」と指示しても守られるとは限らないので、 文章に出てくる数値がすべて事実（とゲームの説明・局面の補足）に含まれるか、選んだ手の名前が出てくるかを確かめる。 確かめられるのは「事実にない数値・選んだ手の欠落」だけで、事実にある数値を別の手に結びつけるような誤りは見つけられない。 数値の照合は全角数字も半角に直して行う。HTTP は使わない（Llm 層の規則）。

| メンバー | 説明 |
| --- | --- |
| `NarrationVerifier()` |  |
| `int AllowedSmallInteger { get; set; }` | 事実になくても許す小さな整数の上限（「2 つの理由」など。既定 3）。負なら許さない。 |
| `bool CheckAssessment { get; set; }` | 形勢の語（「形勢は有利」「we are losing」など）が事実の assessment と逆なら不合格にするか（既定 true）。 |
| `bool CheckSwappedAction { get; set; }` | 次点の手を「選んだ」と書いていたら（手の取り違え）不合格にするか（既定 true）。 |
| `bool RequireChosenAction { get; set; }` | 選んだ手の名前が文章に出てこなければ不合格にするか（既定 true）。 |
| `double Tolerance { get; set; }` | 数値の許容誤差（既定 0.5：事実の 56.4 を「56」と書くのは許す）。 |
| `NarrationCheck Verify(string text, JsonValue facts, string[] context)` | 文章を照合する。 |

<a id="questionanswer-taction"></a>
## class QuestionAnswer<TAction>

質問への答え。

| メンバー | 説明 |
| --- | --- |
| `QuestionAnswer()` |  |
| `ContrastiveExplanation<TAction> Contrast { get; }` | 対比の説明（WhyNot のとき）。 |
| `JsonValue Facts { get; }` | 答えるのに使った事実（JSON）。 |
| `TAction Foil { get; }` | 質問が名指しした手（WhyNot のとき。読めなければ既定値）。 |
| `bool HasFoil { get; }` | 質問が手を名指しして、それを読めたか。 |
| `QuestionKind Kind { get; }` | 読み取った質問の種類。 |
| `string Question { get; }` | 質問。 |
| `string Text { get; }` | 答えの文章。 |
| `bool UsedFallback { get; }` | 定型文に切り替えたか。 |

<a id="questionkind"></a>
## enum QuestionKind

説明への質問の種類。

| 値 | 説明 |
| --- | --- |
| `Why` | なぜその手を選んだか。 |
| `WhyNot` | なぜ別の手（foil）ではないのか。 |
| `Risk` | 運・危険性（乱数の結果でどう変わるか）。 |
| `Alternatives` | ほかの候補の比較。 |
| `Concepts` | ネットが局面をどう見ているか（概念）。 |
| `Other` | 探索の事実では答えられない質問。 |

<a id="strategydirective"></a>
## class StrategyDirective

決まった方針（不変）。評価器はホットパスで `Llm.StrategyDirective.Get`（位置）を読む。名前での参照は準備のときに `Llm.StrategySchema.IndexOf` で位置にしておく。

| メンバー | 説明 |
| --- | --- |
| `string Intent { get; }` | LLM が述べた意図（説明に使える。既定の方針では空）。 |
| `StrategySchema Schema { get; }` | 方針の定義。 |
| `int Version { get; }` | 何回目の更新で決まった方針か（既定は 0）。 |
| `float Get(int index)` | 位置 index の値。 |
| `float Get(string name)` | 名前の値（ない名前は例外）。 |

<a id="strategyparameter"></a>
## class StrategyParameter

方針のパラメータ 1 つ（名前・範囲・既定値・意味）。

| メンバー | 説明 |
| --- | --- |
| `StrategyParameter(string name, float min, float max, float defaultValue, string description)` |  |
| `float Default { get; }` |  |
| `string Description { get; }` |  |
| `float Max { get; }` |  |
| `float Min { get; }` |  |
| `string Name { get; }` |  |
| `float Clamp(double v)` | 範囲に切り詰める（NaN は既定値）。 |

<a id="strategyschema"></a>
## class StrategySchema

LLM に決めさせる方針の定義。評価器が読む数値（攻めの度合い、理想の距離など）を、範囲と意味つきで並べる。

| メンバー | 説明 |
| --- | --- |
| `StrategySchema()` |  |
| `IReadOnlyList<StrategyParameter> Parameters { get; }` | パラメータの一覧。 |
| `StrategySchema Add(string name, float min, float max, float defaultValue, string description)` | パラメータを足す（同じ名前は不可）。 |
| `StrategyDirective Defaults()` | すべて既定値の方針。 |
| `int IndexOf(string name)` | 名前の位置（なければ −1）。 |
| `string ToJsonSchema()` | 構造化出力用の JSON Schema（範囲は説明に書き、受け取った値はこちらで切り詰める）。 |

<a id="weightedaction-taction"></a>
## struct WeightedAction<TAction>

重みつきの行動。

| メンバー | 説明 |
| --- | --- |
| `WeightedAction(TAction action, float weight)` |  |
| `TAction Action { get; }` | 行動。 |
| `float Weight { get; }` | 重み（助言の中で合計 1）。 |

