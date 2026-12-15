using System;
using System.Collections.Generic;
using System.Globalization;

namespace GameMind.Samples.CommandBattle
{
    /// <summary>属性（オリジナル）。日 → 月 → 風 → 石 → 日 の順に、前が後ろに強い（1.5 倍、逆は 0.67 倍）。</summary>
    public enum Element
    {
        Neutral = -1,
        Sun = 0,
        Moon = 1,
        Wind = 2,
        Stone = 3,
    }

    /// <summary>技の種類。</summary>
    public enum MoveKind
    {
        Damage,
        Heal,
    }

    /// <summary>技のデータ（オリジナル）。</summary>
    public sealed class MoveData
    {
        public MoveData(string name, Element element, int power, float accuracy, int priority, MoveKind kind = MoveKind.Damage)
        {
            Name = name;
            Element = element;
            Power = power;
            Accuracy = accuracy;
            Priority = priority;
            Kind = kind;
        }

        public string Name { get; }
        public Element Element { get; }

        /// <summary>威力（回復技は最大 HP に対する回復量の百分率）。</summary>
        public int Power { get; }

        /// <summary>命中率（0〜1）。</summary>
        public float Accuracy { get; }

        /// <summary>優先度（高い方が素早さに関係なく先に動く）。</summary>
        public int Priority { get; }

        public MoveKind Kind { get; }

        public override string ToString() => Name;
    }

    /// <summary>キャラクターの種類のデータ（オリジナル）。</summary>
    public sealed class SpeciesData
    {
        public SpeciesData(string name, Element element, int hp, int attack, int defense, int speed, int[] movePool, float[] moveWeights)
        {
            Name = name;
            Element = element;
            Hp = hp;
            Attack = attack;
            Defense = defense;
            Speed = speed;
            MovePool = movePool;
            MoveWeights = moveWeights;
        }

        public string Name { get; }
        public Element Element { get; }
        public int Hp { get; }
        public int Attack { get; }
        public int Defense { get; }
        public int Speed { get; }

        /// <summary>覚えうる技（技番号）。実際の 4 つはチーム編成時にこの中から選ばれる。</summary>
        public int[] MovePool { get; }

        /// <summary>チーム編成で各技が選ばれやすさ（使用率の元になる、プレイヤーには非公開の分布）。</summary>
        public float[] MoveWeights { get; }

        public override string ToString() => Name;
    }

    /// <summary>コマンドバトルの技・キャラクターの表。名前・数値はすべてこのサンプルのためのオリジナル。</summary>
    public static class BattleData
    {
        public static readonly MoveData[] Moves =
        {
            new MoveData("Solar Lance", Element.Sun, 75, 0.9f, 0),          // 0
            new MoveData("Glare Pulse", Element.Sun, 55, 1.0f, 0),          // 1
            new MoveData("Moonlit Edge", Element.Moon, 75, 0.9f, 0),        // 2
            new MoveData("Night Veil Strike", Element.Moon, 55, 1.0f, 0),   // 3
            new MoveData("Gale Slash", Element.Wind, 75, 0.9f, 0),          // 4
            new MoveData("Breeze Dart", Element.Wind, 40, 1.0f, 1),         // 5
            new MoveData("Rock Hammer", Element.Stone, 85, 0.8f, 0),        // 6
            new MoveData("Pebble Shot", Element.Stone, 55, 1.0f, 0),        // 7
            new MoveData("Mend", Element.Neutral, 40, 1.0f, 0, MoveKind.Heal), // 8
            new MoveData("Plain Strike", Element.Neutral, 60, 0.95f, 0),    // 9
            new MoveData("Quick Jab", Element.Neutral, 35, 1.0f, 1),        // 10
            new MoveData("Heavy Blow", Element.Neutral, 100, 0.7f, 0),      // 11
        };

        public static readonly SpeciesData[] Species =
        {
            new SpeciesData("Solwing", Element.Sun, 95, 60, 45, 70, new[] { 0, 1, 5, 8, 9, 10 }, new[] { 6f, 5f, 3f, 3f, 1f, 1f }),
            new SpeciesData("Lunaroc", Element.Moon, 110, 55, 60, 40, new[] { 2, 3, 6, 7, 8, 11 }, new[] { 6f, 4f, 4f, 2f, 1f, 1f }),
            new SpeciesData("Galeling", Element.Wind, 85, 58, 42, 80, new[] { 4, 5, 1, 9, 10, 8 }, new[] { 6f, 5f, 3f, 2f, 1f, 1f }),
            new SpeciesData("Craghorn", Element.Stone, 120, 62, 65, 30, new[] { 6, 7, 3, 11, 8, 9 }, new[] { 6f, 5f, 3f, 3f, 1f, 1f }),
            new SpeciesData("Duskmoth", Element.Moon, 90, 64, 45, 65, new[] { 2, 3, 4, 10, 8, 11 }, new[] { 6f, 4f, 4f, 2f, 1f, 1f }),
            new SpeciesData("Dawnback", Element.Sun, 105, 57, 55, 50, new[] { 0, 1, 7, 9, 8, 11 }, new[] { 6f, 4f, 4f, 2f, 1f, 1f }),
        };

        /// <summary>攻撃側の属性 attacker が防御側の属性 defender に与える倍率（既定の表の値）。</summary>
        public static float Effectiveness(Element attacker, Element defender) => BattleTable.Default.Effectiveness(attacker, defender);
    }

    /// <summary>
    /// コマンドバトルの数値の表（技・種類・属性の倍率）。局面（<see cref="BattleState.Table"/>）が参照し、ルールはこの表の値で計算する。
    /// <para>不変：<see cref="With(string, double)"/> は書き換えた複製を返す。バランス調整では表ごとに対局を回して比べる。</para>
    /// <para>数値はキー（<c>move.SolarLance.power</c>・<c>species.Craghorn.speed</c>・<c>rule.superEffective</c> など）で読み書きする。
    /// キーの名前は技・種類の名前から空白を除いたもの。</para>
    /// </summary>
    public sealed class BattleTable
    {
        private string[] keys;

        /// <summary>表を作る。</summary>
        /// <param name="moves">技（番号はこの並び）。</param>
        /// <param name="species">種類（番号はこの並び）。</param>
        /// <param name="superEffective">相性が良いときの倍率。</param>
        /// <param name="resisted">相性が悪いときの倍率。</param>
        /// <param name="sameElementBonus">使い手と同じ属性の技の倍率。</param>
        public BattleTable(MoveData[] moves, SpeciesData[] species, float superEffective = 1.5f, float resisted = 0.67f, float sameElementBonus = 1.2f)
        {
            Moves = moves ?? throw new ArgumentNullException(nameof(moves));
            Species = species ?? throw new ArgumentNullException(nameof(species));
            SuperEffective = superEffective;
            Resisted = resisted;
            SameElementBonus = sameElementBonus;
        }

        /// <summary>既定の表（<see cref="BattleData"/> の値）。</summary>
        public static readonly BattleTable Default = new BattleTable(BattleData.Moves, BattleData.Species);

        /// <summary>技（変更しないこと）。</summary>
        public MoveData[] Moves { get; }

        /// <summary>種類（変更しないこと）。</summary>
        public SpeciesData[] Species { get; }

        /// <summary>相性が良いときの倍率。</summary>
        public float SuperEffective { get; }

        /// <summary>相性が悪いときの倍率。</summary>
        public float Resisted { get; }

        /// <summary>使い手と同じ属性の技の倍率。</summary>
        public float SameElementBonus { get; }

        /// <summary>攻撃側の属性 attacker が防御側の属性 defender に与える倍率。</summary>
        public float Effectiveness(Element attacker, Element defender)
        {
            if (attacker == Element.Neutral || defender == Element.Neutral) return 1f;
            int a = (int)attacker, d = (int)defender;
            if ((a + 1) % 4 == d) return SuperEffective;
            if ((d + 1) % 4 == a) return Resisted;
            return 1f;
        }

        /// <summary>名前をキーの部品にする（空白を除く）。</summary>
        public static string KeyName(string name) => (name ?? "").Replace(" ", "");

        /// <summary>技の数値の項目。</summary>
        public static readonly string[] MoveFields = { "power", "accuracy", "priority" };

        /// <summary>種類の数値の項目。</summary>
        public static readonly string[] SpeciesFields = { "hp", "attack", "defense", "speed" };

        /// <summary>ルールの数値の項目。</summary>
        public static readonly string[] RuleFields = { "superEffective", "resisted", "sameElementBonus" };

        /// <summary>読み書きできるキーの一覧（技 → 種類 → ルールの順）。</summary>
        public IReadOnlyList<string> Keys
        {
            get
            {
                if (keys != null) return keys;
                var list = new List<string>();
                foreach (var m in Moves)
                    foreach (var f in MoveFields) list.Add("move." + KeyName(m.Name) + "." + f);
                foreach (var sp in Species)
                    foreach (var f in SpeciesFields) list.Add("species." + KeyName(sp.Name) + "." + f);
                foreach (var f in RuleFields) list.Add("rule." + f);
                keys = list.ToArray();
                return keys;
            }
        }

        /// <summary>キーの値を読む（ないキーなら false）。</summary>
        public bool TryGet(string key, out double value)
        {
            value = 0;
            if (!Split(key, out string kind, out string name, out string field)) return false;
            switch (kind)
            {
                case "move":
                {
                    int i = FindMove(name);
                    if (i < 0) return false;
                    var m = Moves[i];
                    switch (field)
                    {
                        case "power": value = m.Power; return true;
                        case "accuracy": value = m.Accuracy; return true;
                        case "priority": value = m.Priority; return true;
                    }
                    return false;
                }
                case "species":
                {
                    int i = FindSpecies(name);
                    if (i < 0) return false;
                    var sp = Species[i];
                    switch (field)
                    {
                        case "hp": value = sp.Hp; return true;
                        case "attack": value = sp.Attack; return true;
                        case "defense": value = sp.Defense; return true;
                        case "speed": value = sp.Speed; return true;
                    }
                    return false;
                }
                case "rule":
                    switch (field)
                    {
                        case "superEffective": value = SuperEffective; return true;
                        case "resisted": value = Resisted; return true;
                        case "sameElementBonus": value = SameElementBonus; return true;
                    }
                    return false;
            }
            return false;
        }

        /// <summary>キーの値を読む（ないキーは例外）。</summary>
        public double Get(string key)
        {
            if (!TryGet(key, out double v)) throw new ArgumentException("unknown battle parameter: " + key, nameof(key));
            return v;
        }

        /// <summary>
        /// キーの値を書き換えた複製を返す。整数の項目は四捨五入し、値は意味のある範囲（HP・攻撃・防御は 1 以上、命中は 0.05〜1 など）に切り詰める。
        /// ないキーは例外。
        /// </summary>
        public BattleTable With(string key, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentException("value must be finite: " + key, nameof(value));
            if (!Split(key, out string kind, out string name, out string field)) throw new ArgumentException("unknown battle parameter: " + key, nameof(key));
            int iv = (int)Math.Round(value, MidpointRounding.AwayFromZero);
            switch (kind)
            {
                case "move":
                {
                    int i = FindMove(name);
                    if (i < 0) break;
                    var m = Moves[i];
                    MoveData n;
                    switch (field)
                    {
                        case "power": n = new MoveData(m.Name, m.Element, Math.Max(1, iv), m.Accuracy, m.Priority, m.Kind); break;
                        case "accuracy": n = new MoveData(m.Name, m.Element, m.Power, (float)Math.Max(0.05, Math.Min(1.0, value)), m.Priority, m.Kind); break;
                        case "priority": n = new MoveData(m.Name, m.Element, m.Power, m.Accuracy, Math.Max(-5, Math.Min(5, iv)), m.Kind); break;
                        default: n = null; break;
                    }
                    if (n == null) break;
                    var moves = (MoveData[])Moves.Clone();
                    moves[i] = n;
                    return new BattleTable(moves, Species, SuperEffective, Resisted, SameElementBonus);
                }
                case "species":
                {
                    int i = FindSpecies(name);
                    if (i < 0) break;
                    var s = Species[i];
                    int hp = s.Hp, at = s.Attack, df = s.Defense, spd = s.Speed;
                    switch (field)
                    {
                        case "hp": hp = Math.Max(1, iv); break;
                        case "attack": at = Math.Max(1, iv); break;
                        case "defense": df = Math.Max(1, iv); break;
                        case "speed": spd = Math.Max(0, iv); break;
                        default: i = -1; break;
                    }
                    if (i < 0) break;
                    var species = (SpeciesData[])Species.Clone();
                    species[i] = new SpeciesData(s.Name, s.Element, hp, at, df, spd, s.MovePool, s.MoveWeights);
                    return new BattleTable(Moves, species, SuperEffective, Resisted, SameElementBonus);
                }
                case "rule":
                {
                    float f = (float)Math.Max(0.01, value);
                    switch (field)
                    {
                        case "superEffective": return new BattleTable(Moves, Species, f, Resisted, SameElementBonus);
                        case "resisted": return new BattleTable(Moves, Species, SuperEffective, f, SameElementBonus);
                        case "sameElementBonus": return new BattleTable(Moves, Species, SuperEffective, Resisted, f);
                    }
                    break;
                }
            }
            throw new ArgumentException("unknown battle parameter: " + key, nameof(key));
        }

        /// <summary>既定の表 baseline と値が違うキーと値（差分）。</summary>
        public List<KeyValuePair<string, double>> Diff(BattleTable baseline)
        {
            var list = new List<KeyValuePair<string, double>>();
            foreach (var k in Keys)
            {
                double v = Get(k);
                if (!baseline.TryGet(k, out double b) || Math.Abs(b - v) > 1e-6) list.Add(new KeyValuePair<string, double>(k, v));
            }
            return list;
        }

        /// <summary>技の番号（名前のキーで探す。なければ −1）。</summary>
        public int FindMove(string keyName)
        {
            for (int i = 0; i < Moves.Length; i++)
                if (KeyName(Moves[i].Name) == keyName) return i;
            return -1;
        }

        /// <summary>種類の番号（名前のキーで探す。なければ −1）。</summary>
        public int FindSpecies(string keyName)
        {
            for (int i = 0; i < Species.Length; i++)
                if (KeyName(Species[i].Name) == keyName) return i;
            return -1;
        }

        private static bool Split(string key, out string kind, out string name, out string field)
        {
            kind = name = field = null;
            if (string.IsNullOrEmpty(key)) return false;
            int a = key.IndexOf('.');
            int b = key.LastIndexOf('.');
            if (a < 0) return false;
            kind = key.Substring(0, a);
            if (kind == "rule")
            {
                if (a != b) return false;
                field = key.Substring(a + 1);
                return true;
            }
            if (a == b) return false;
            name = key.Substring(a + 1, b - a - 1);
            field = key.Substring(b + 1);
            return true;
        }

        /// <summary>数値を表示用の文字列にする。</summary>
        public static string Format(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
