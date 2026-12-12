using System;
using System.Collections.Generic;
using GameMind.Balance;
using GameMind.Neural;
using GameMind.Samples.CommandBattle;
using GameMind.Training;

namespace GameMind.Samples.Training
{
    /// <summary>
    /// コマンドバトルの数値の表と JSON の読み書き。書き出す形：
    /// <code>
    /// {"rules": {"superEffective": 1.5, "resisted": 0.67, "sameElementBonus": 1.2},
    ///  "moves": [{"name": "Solar Lance", "element": "Sun", "power": 75, "accuracy": 0.9, "priority": 0, "kind": "Damage"}, ...],
    ///  "species": [{"name": "Solwing", "element": "Sun", "hp": 95, "attack": 60, "defense": 45, "speed": 70}, ...]}
    /// </code>
    /// 読むときは名前で項目を探し、書かれている数値だけを書き換える（技・種類の追加と、属性・技の構成の変更はできない）。
    /// <c>{"overrides": {"move.HeavyBlow.power": 90}}</c> のようにキーで書くこともできる。
    /// </summary>
    public static class BattleTableJson
    {
        /// <summary>表を JSON にする。</summary>
        public static JsonValue Write(BattleTable table)
        {
            if (table == null) throw new ArgumentNullException(nameof(table));
            var rules = JsonValue.NewObject()
                .Set("superEffective", Round(table.SuperEffective))
                .Set("resisted", Round(table.Resisted))
                .Set("sameElementBonus", Round(table.SameElementBonus));
            var moves = JsonValue.NewArray();
            foreach (var m in table.Moves)
            {
                moves.Add(JsonValue.NewObject().Set("name", m.Name).Set("element", m.Element.ToString()).Set("power", m.Power)
                    .Set("accuracy", Round(m.Accuracy)).Set("priority", m.Priority).Set("kind", m.Kind.ToString()));
            }
            var species = JsonValue.NewArray();
            foreach (var s in table.Species)
            {
                var pool = JsonValue.NewArray();
                foreach (int id in s.MovePool) pool.Add(JsonValue.From(table.Moves[id].Name));
                species.Add(JsonValue.NewObject().Set("name", s.Name).Set("element", s.Element.ToString()).Set("hp", s.Hp).Set("attack", s.Attack)
                    .Set("defense", s.Defense).Set("speed", s.Speed).Set("movePool", pool));
            }
            return JsonValue.NewObject().Set("rules", rules).Set("moves", moves).Set("species", species);
        }

        /// <summary>JSON の数値で baseline（null なら既定の表）を書き換えた表を返す。知らない名前・項目は例外。</summary>
        public static BattleTable Read(JsonValue data, BattleTable baseline = null)
        {
            var t = baseline ?? BattleTable.Default;
            if (data == null || data.Kind == JsonKind.Null) return t;
            if (data.Kind != JsonKind.Object) throw new FormatException("battle data must be an object");
            foreach (var key in data.Keys)
            {
                var v = data[key];
                switch (key)
                {
                    case "rules":
                        foreach (var f in v.Keys) t = t.With("rule." + f, Number(v, f));
                        break;
                    case "moves":
                        t = ReadList(t, v, "move", BattleTable.MoveFields, name => t.FindMove(name));
                        break;
                    case "species":
                        t = ReadList(t, v, "species", BattleTable.SpeciesFields, name => t.FindSpecies(name));
                        break;
                    case "overrides":
                        foreach (var k in v.Keys) t = t.With(k, Number(v, k));
                        break;
                    default:
                        throw new FormatException("unknown battle data section: " + key + " (rules, moves, species, overrides)");
                }
            }
            return t;
        }

        private static BattleTable ReadList(BattleTable t, JsonValue list, string kind, string[] fields, Func<string, int> find)
        {
            if (list.Kind != JsonKind.Array) throw new FormatException(kind + " must be an array");
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                string name = BattleTable.KeyName(item.GetString("name", ""));
                if (find(name) < 0) throw new FormatException("unknown " + kind + ": " + item.GetString("name", "(no name)"));
                foreach (var f in item.Keys)
                {
                    if (f == "name" || f == "element" || f == "kind" || f == "movePool") continue;
                    if (Array.IndexOf(fields, f) < 0) throw new FormatException("unknown " + kind + " field: " + f + " (" + string.Join(", ", fields) + ")");
                    t = t.With(kind + "." + name + "." + f, Number(item, f));
                }
            }
            return t;
        }

        private static double Number(JsonValue o, string key)
        {
            var v = o[key];
            if (v == null || v.Kind != JsonKind.Number) throw new FormatException("'" + key + "' must be a number");
            return v.NumberValue;
        }

        private static double Round(float v) => Math.Round(v, 4);
    }

    /// <summary>
    /// コマンドバトルのバランス調整の対象。技（威力・命中・優先度）、種類（HP・攻撃・防御・素早さ）、属性の倍率を調整でき、
    /// 選択肢は各席の 3 体の種類。対局の AI はヒューリスティックの評価器（<see cref="BattleEvaluator"/>）で探索する（速いので多くの試合を回せる）。
    /// </summary>
    public sealed class BattleBalance : IBalanceSubject<BattleState, int>, IBalanceData
    {
        /// <param name="baseline">出発点の表（null なら既定の表）。</param>
        public BattleBalance(BattleTable baseline = null)
        {
            Baseline = baseline ?? BattleTable.Default;
        }

        /// <summary>出発点の表。</summary>
        public BattleTable Baseline { get; }

        /// <inheritdoc />
        public string Name => "battle";

        /// <summary>ゲームの説明（LLM への説明に使う）。</summary>
        public const string Description =
            "3 対 3 のターン制コマンドバトル。両者が同時に「技」か「交代」を選ぶ。交代が先、技は優先度 → 素早さの順。" +
            "ダメージ = 威力 × 0.5 × 攻撃 ÷ 防御 × 相性 × 乱数(0.85〜1.0)。属性は 日 → 月 → 風 → 石 → 日 の順に前が後ろに強い（superEffective 倍、逆は resisted 倍）。" +
            "使い手と同じ属性の技は sameElementBonus 倍。回復技は最大 HP の power% を回復。全滅で負け、40 ターンで残り HP の割合の差で判定。" +
            "チームは 6 種類から重複なしの 3 体をランダムに選び、技は種類ごとの候補から 4 つ。";

        /// <inheritdoc />
        public ParameterSpace CreateParameterSpace()
        {
            var s = new ParameterSpace();
            foreach (var key in Baseline.Keys)
            {
                double v = Baseline.Get(key);
                string field = key.Substring(key.LastIndexOf('.') + 1);
                switch (field)
                {
                    case "power":
                        s.Add(key, Math.Max(1, Math.Round(v * 0.5)), Math.Round(v * 1.5), v, true, "技の威力（回復技は最大 HP に対する回復量の %）");
                        break;
                    case "accuracy":
                        s.Add(key, 0.5, 1.0, v, false, "命中率");
                        break;
                    case "priority":
                        s.Add(key, 0, 2, v, true, "優先度（高い方が素早さに関係なく先に動く）");
                        break;
                    case "hp":
                    case "attack":
                    case "defense":
                    case "speed":
                        s.Add(key, Math.Max(1, Math.Round(v * 0.5)), Math.Round(v * 1.5), v, true, SpeciesText(field));
                        break;
                    case "superEffective":
                        s.Add(key, 1.1, 2.0, v, false, "相性が良いときの倍率");
                        break;
                    case "resisted":
                        s.Add(key, 0.4, 0.95, v, false, "相性が悪いときの倍率");
                        break;
                    case "sameElementBonus":
                        s.Add(key, 1.0, 1.5, v, false, "使い手と同じ属性の技の倍率");
                        break;
                }
            }
            return s;
        }

        private static string SpeciesText(string field)
        {
            switch (field)
            {
                case "hp": return "最大 HP";
                case "attack": return "攻撃";
                case "defense": return "防御";
                default: return "素早さ（同じ優先度なら速い方が先に動く）";
            }
        }

        /// <summary>数値の組（<see cref="CreateParameterSpace"/> の並び）の表。</summary>
        public BattleTable TableFor(double[] values)
        {
            if (values == null) return Baseline;
            var keys = Baseline.Keys;
            if (values.Length != keys.Count) throw new ArgumentException("expected " + keys.Count + " values", nameof(values));
            var t = Baseline;
            for (int i = 0; i < values.Length; i++)
            {
                if (Math.Abs(t.Get(keys[i]) - values[i]) > 1e-9) t = t.With(keys[i], values[i]);
            }
            return t;
        }

        /// <inheritdoc />
        public GameDefinition<BattleState, int> CreateGame(double[] values) => new BattleGame(TableFor(values));

        /// <inheritdoc />
        public IEvaluator<BattleState, int> CreateEvaluator(GameDefinition<BattleState, int> game) => new BattleEvaluator();

        /// <inheritdoc />
        public void GetLabels(BattleState initial, int seat, List<string> labels)
        {
            for (int m = 0; m < BattleState.TeamSize; m++) labels.Add(initial.SpeciesOf(initial.Unit(seat, m)).Name);
        }

        /// <inheritdoc />
        public JsonValue ExportData(double[] values) => BattleTableJson.Write(TableFor(values));

        /// <inheritdoc />
        public double[] ImportData(JsonValue data)
        {
            var t = BattleTableJson.Read(data, Baseline);
            var keys = Baseline.Keys;
            var v = new double[keys.Count];
            for (int i = 0; i < v.Length; i++) v[i] = t.Get(keys[i]);
            return v;
        }
    }
}
