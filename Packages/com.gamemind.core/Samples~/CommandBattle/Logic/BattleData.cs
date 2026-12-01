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

        /// <summary>攻撃側の属性 attacker が防御側の属性 defender に与える倍率。</summary>
        public static float Effectiveness(Element attacker, Element defender)
        {
            if (attacker == Element.Neutral || defender == Element.Neutral) return 1f;
            int a = (int)attacker, d = (int)defender;
            if ((a + 1) % 4 == d) return 1.5f;
            if ((d + 1) % 4 == a) return 0.67f;
            return 1f;
        }
    }
}
