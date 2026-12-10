using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using GameMind.Samples.Lanes;

namespace GameMind.Cli
{
    /// <summary>レーン攻城戦（リアルタイムのカード対戦サンプル）を対戦させ、勝率やリプレイを出す。</summary>
    internal sealed class LanesCommand : ICommand
    {
        public string Name => "lanes";

        public string Summary => "レーン攻城戦（2 レーンのリアルタイム・カード対戦）で AI 同士を対戦させ、勝率・リプレイ（HTML）を出す";

        public string Usage => @"gamemind lanes [options]
  --a <ai> --b <ai>        mcts | model:<model.gmm> | mix:<model.gmm> | heuristic | random（既定 mcts と heuristic）
                           model: は学習済みのネットで読む MCTS（ロールアウトの代わりにネットの事前確率と価値を使う）
                           mix: は事前確率をネット、価値をロールアウト（と --net-weight の割合でネット）から取る MCTS
  --net-weight <x>         mix: の価値に占めるネットの重み 0〜1（既定 0）
  --prior-temp <x>         mix: のネットの事前確率の温度（既定 1。大きいほど平ら）
  --heuristic-prior <x>    mix: の事前確率に占める手書きの点数の重み 0〜1（既定 0.7）
  --sims <n>               MCTS の 1 ティックあたりのシミュレーション回数（既定 40）
  --think <ticks>          MCTS の 1 回の判断にかけるティック数 = 反応遅延（既定 5 = 0.5 秒）
  --rollout <n>            MCTS の評価のロールアウトの周期数（既定 30）
  --no-predict             反応遅延の補償（局面の予測）を切る
  --select puct|rm         同時手番の選び方（既定 puct：事前確率を使う。rm は Regret Matching）
  --games <n>              試合数（既定 1。席は交互）
  --seed <n>               最初の試合のシード（既定 1）
  --html <path>            最初の試合のリプレイを HTML（ブラウザで再生）で書く
  --json <path>            最初の試合のリプレイを JSON で書く";

        public int Run(CliArgs args)
        {
            string a = args.Get("a", "mcts"), b = args.Get("b", "heuristic");
            int sims = args.GetInt("sims", 40), think = args.GetInt("think", LaneSiegeRules.TicksPerDecision);
            int rollout = args.GetInt("rollout", 30);
            bool predict = !args.Has("no-predict");
            if (args.Has("no-predict")) args.Get("no-predict");
            string select = args.Get("select", "puct");
            float netWeight = (float)args.GetDouble("net-weight", 0.0);
            if (netWeight < 0f || netWeight > 1f) throw new CliException("--net-weight は 0〜1");
            float priorTemp = (float)args.GetDouble("prior-temp", 1.0);
            if (!(priorTemp > 0f)) throw new CliException("--prior-temp は正の数");
            float heuPrior = (float)args.GetDouble("heuristic-prior", 0.7);
            if (heuPrior < 0f || heuPrior > 1f) throw new CliException("--heuristic-prior は 0〜1");
            if (select != "puct" && select != "rm") throw new CliException("--select は puct か rm");
            int games = args.GetInt("games", 1);
            ulong seed = (ulong)args.GetInt("seed", 1);
            string html = args.Get("html"), json = args.Get("json");
            args.WarnUnused();

            Func<ILaneController> make(string spec) => spec switch
            {
                "mcts" => () =>
                {
                    var m = new MctsLaneController(sims, think, predict, rollout);
                    m.Config.SimultaneousSelection = select == "rm" ? SimultaneousSelection.RegretMatching : SimultaneousSelection.DecoupledPuct;
                    return m;
                },
                _ when spec.StartsWith("model:", StringComparison.Ordinal) => ModelController(spec.Substring(6), sims, think, predict, select, -1, 0f, 1f, 0f),
                _ when spec.StartsWith("mix:", StringComparison.Ordinal) => ModelController(spec.Substring(4), sims, think, predict, select, rollout, netWeight, priorTemp, heuPrior),
                "heuristic" => InstantController.Heuristic,
                "random" => InstantController.Random,
                _ => throw new CliException("unknown ai: " + spec + "（mcts | model:<model.gmm> | heuristic | random）"),
            };
            var fa = make(a);
            var fb = make(b);

            float score = 0f;
            int wins = 0, draws = 0, losses = 0;
            for (int g = 0; g < games; g++)
            {
                int seatA = g % 2;
                ulong gs = seed + (ulong)(g / 2);
                var ca = fa();
                var cb = fb();
                var p0 = seatA == 0 ? ca : cb;
                var p1 = seatA == 0 ? cb : ca;
                Replay replay = g == 0 && (html != null || json != null) ? new Replay(p0, p1) : null;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var r = LaneMatch.Play(p0, p1, gs, replay == null ? null : (Action<LaneSiegeState, LaneTickEvent>)replay.OnTick);
                sw.Stop();
                string winner = r.Winner < 0 ? "draw" : r.Winner == seatA ? a : b;
                Console.WriteLine($"game {g + 1}: {p0.Name} (blue) vs {p1.Name} (red) seed {gs} → {winner}, crowns {r.Crowns0}-{r.Crowns1}, {r.Ticks / 10.0:F1}s, {sw.ElapsedMilliseconds} ms"
                    + DroppedText(ca) + DroppedText(cb));
                if (r.Winner == seatA) { score += 1f; wins++; }
                else if (r.Winner < 0) { score += 0.5f; draws++; }
                else losses++;
                if (replay != null)
                {
                    replay.Finish(r);
                    if (json != null) File.WriteAllText(json, replay.ToJson());
                    if (html != null) File.WriteAllText(html, LoadViewer().Replace("/*REPLAY*/null", replay.ToJson()));
                }
            }
            if (games > 1) Console.WriteLine($"{a} vs {b}: {score}/{games} ({wins}W {draws}D {losses}L)");
            if (html != null) Console.WriteLine("replay: " + html);
            return 0;
        }

        /// <summary>学習済みのネットで読む MCTS のコントローラーを作る関数（試合ごとにネットを複製する）。</summary>
        private static Func<ILaneController> ModelController(string path, int sims, int think, bool predict, string select, int rollout, float netWeight, float priorTemp, float heuPrior)
        {
            if (!File.Exists(path)) throw new CliException("model not found: " + path);
            GameMind.Neural.GameMindModel model;
            try
            {
                model = GameMind.Neural.GmmFormat.Load(File.ReadAllBytes(path));
            }
            catch (GameMind.Neural.ModelFormatException e)
            {
                throw new CliException(path + ": " + e.Message);
            }
            var encoder = new LaneSiegeEncoder();
            var space = new LaneSiegeActionSpace();
            var diff = model.FindDifferences(encoder.Shape, space.Size, 2, new LaneSiegeGame().SchemaVersion);
            if (diff.Count > 0) throw new CliException(path + " is not compatible with lanes: " + string.Join("; ", diff));
            string label = (rollout < 0 ? "" : "mix-") + Path.GetFileNameWithoutExtension(path) + $"({sims * think}/decision)";
            return () =>
            {
                IEvaluator<LaneSiegeState, LaneAction> evaluator = new GameMind.Neural.NeuralEvaluator<LaneSiegeState, LaneAction>(model.Network.Clone(), encoder, space);
                if (rollout >= 0) evaluator = new MixedLaneEvaluator(evaluator, rollout, netWeight, priorTemp, heuPrior);
                var m = new MctsLaneController(evaluator, sims, think, predict, 1, label);
                m.Config.SimultaneousSelection = select == "rm" ? SimultaneousSelection.RegretMatching : SimultaneousSelection.DecoupledPuct;
                return m;
            };
        }

        private static string DroppedText(ILaneController c) =>
            c is MctsLaneController m && m.Dropped > 0 ? $", {c.Name} dropped {m.Dropped} stale decisions" : "";

        private static string LoadViewer()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("lanes-viewer.html"))
            {
                if (stream == null) throw new CliException("viewer template is missing");
                using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
            }
        }

        /// <summary>リプレイの記録（2 ティックごとの盤面、カードを出した出来事、AI の判断）。</summary>
        private sealed class Replay
        {
            private readonly StringBuilder frames = new StringBuilder();
            private readonly StringBuilder events = new StringBuilder();
            private readonly StringBuilder thoughts = new StringBuilder();
            private readonly string name0, name1;
            private readonly LaneExplainer explainer = new LaneExplainer();
            private string result;

            public Replay(ILaneController p0, ILaneController p1)
            {
                name0 = p0.Name;
                name1 = p1.Name;
                Hook(p0, 0);
                Hook(p1, 1);
            }

            private void Hook(ILaneController c, int player)
            {
                if (!(c is MctsLaneController m)) return;
                m.Thought = (s, r) =>
                {
                    if (r == null || r.Actions == null) return;
                    var list = new List<ActionStats<LaneAction>>(r.Actions);
                    list.Sort((x, y) => y.Visits.CompareTo(x.Visits));
                    if (thoughts.Length > 0) thoughts.Append(',');
                    thoughts.Append('[').Append(s.Tick).Append(',').Append(player).Append(",[");
                    for (int i = 0; i < Math.Min(3, list.Count); i++)
                    {
                        var st = list[i];
                        if (i > 0) thoughts.Append(',');
                        thoughts.Append("[\"").Append(Describe(s, player, st.Action)).Append("\",").Append(st.Visits).Append(',').Append(F(st.WinRate, 3)).Append(']');
                    }
                    var ex = explainer.Explain(s, player, r);
                    thoughts.Append("],").Append(Quote(ex.Text)).Append(",[");
                    for (int i = 0; i < ex.OpponentHand.Count; i++)
                    {
                        if (i > 0) thoughts.Append(',');
                        thoughts.Append('[').Append((int)ex.OpponentHand[i].Key).Append(',').Append(F(ex.OpponentHand[i].Value, 2)).Append(']');
                    }
                    thoughts.Append("]]");
                };
            }

            private static string Quote(string text)
            {
                var sb = new StringBuilder("\"");
                foreach (char c in text)
                {
                    if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                    else if (c == '<') sb.Append("\\u003c");
                    else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                }
                return sb.Append('"').ToString();
            }

            private static string Describe(LaneSiegeState s, int player, LaneAction a)
            {
                if (a.IsWait) return "wait";
                return $"{(int)a.Card}:{a.Lane}:{F(a.Y, 1)}";
            }

            public void OnTick(LaneSiegeState s, LaneTickEvent e)
            {
                if (e.Deployed0) AddEvent(s.Tick, 0, e.Card0, e.Action0);
                if (e.Deployed1) AddEvent(s.Tick, 1, e.Card1, e.Action1);
                if (s.Tick % 2 != 0) return;
                if (frames.Length > 0) frames.Append(',');
                frames.Append('[').Append(s.Tick).Append(',').Append(F(s.Mana[0], 2)).Append(',').Append(F(s.Mana[1], 2)).Append(",[");
                for (int t = 0; t < 6; t++)
                {
                    if (t > 0) frames.Append(',');
                    frames.Append(F(Math.Max(0f, s.TowerHp[t]), 0));
                }
                frames.Append("],[");
                for (int p = 0; p < 2; p++)
                    for (int i = 0; i < LaneSiegeState.HandSize; i++)
                    {
                        if (p + i > 0) frames.Append(',');
                        frames.Append((int)s.HandCard(p, i));
                    }
                frames.Append("],[");
                for (int i = 0; i < s.UnitCount; i++)
                {
                    if (i > 0) frames.Append(',');
                    var spec = LaneSiegeRules.Spec(s.Kind[i]);
                    frames.Append('[').Append(s.Owner[i]).Append(',').Append(s.Lane[i]).Append(',').Append((int)s.Kind[i]).Append(',')
                        .Append(F(s.Y[i], 2)).Append(',').Append(F(Math.Max(0f, s.Hp[i]) / spec.Hp, 2)).Append(']');
                }
                frames.Append("]]");
            }

            private void AddEvent(int tick, int player, CardKind card, LaneAction a)
            {
                if (events.Length > 0) events.Append(',');
                events.Append('[').Append(tick).Append(',').Append(player).Append(',').Append((int)card).Append(',').Append(a.Lane).Append(',').Append(F(a.Y, 1)).Append(']');
            }

            public void Finish(LaneMatchResult r)
            {
                result = $"{{\"winner\":{r.Winner},\"crowns\":[{r.Crowns0},{r.Crowns1}],\"ticks\":{r.Ticks}}}";
            }

            public string ToJson()
            {
                var sb = new StringBuilder();
                sb.Append("{\"players\":[\"").Append(name0).Append("\",\"").Append(name1).Append("\"],");
                sb.Append("\"length\":").Append(F(LaneSiegeRules.Length, 1)).Append(',');
                sb.Append("\"sideTowerHp\":").Append(F(LaneSiegeRules.SideTowerHp, 0)).Append(",\"kingTowerHp\":").Append(F(LaneSiegeRules.KingTowerHp, 0)).Append(',');
                sb.Append("\"sideTowerY\":").Append(F(LaneSiegeRules.SideTowerY, 1)).Append(",\"kingTowerY\":").Append(F(LaneSiegeRules.KingTowerY, 1)).Append(',');
                sb.Append("\"cards\":[");
                for (int k = 0; k < 8; k++)
                {
                    var spec = LaneSiegeRules.Spec((CardKind)k);
                    if (k > 0) sb.Append(',');
                    sb.Append("{\"cost\":").Append(spec.Cost).Append(",\"spell\":").Append(spec.IsSpell ? "true" : "false")
                        .Append(",\"building\":").Append(spec.IsBuilding ? "true" : "false").Append(",\"splash\":").Append(F(spec.Splash, 1)).Append('}');
                }
                sb.Append("],\"result\":").Append(result ?? "null");
                sb.Append(",\"frames\":[").Append(frames).Append("],\"events\":[").Append(events).Append("],\"thoughts\":[").Append(thoughts).Append("]}");
                return sb.ToString();
            }

            private static string F(float v, int digits) => Math.Round(v, digits).ToString(CultureInfo.InvariantCulture);
        }
    }
}
