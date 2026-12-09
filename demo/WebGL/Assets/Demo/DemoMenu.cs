using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameMind.Demo
{
    /// <summary>
    /// ブラウザ版デモ（GitHub Pages）だけで使うシーン切り替えのメニュー。画面下にサンプルのボタンと GitHub へのリンクを出す。
    /// URL の ?scene=Gomoku|CommandBattle|Poker|Lanes で最初に開くシーンを選べる。&amp;embed=1 を付けるとメニューを出さない
    /// （サイトの play.html がページ側のボタンで切り替えるとき。ゲームの画面にボタンが重ならない）。パッケージのサンプルには含めない。
    /// </summary>
    public sealed class DemoMenu : MonoBehaviour
    {
        private static readonly string[] Scenes = { "Gomoku", "CommandBattle", "Poker", "Lanes" };
        private static readonly string[] Labels = { "Gomoku 9x9", "Command Battle", "Leduc Poker", "Lane Siege" };
        private const string Repository = "https://github.com/kaichan1224/GameMind";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Create()
        {
            var go = new GameObject("[DemoMenu]");
            DontDestroyOnLoad(go);
            go.AddComponent<DemoMenu>();
        }

        private bool embedded;

        private void Start()
        {
            embedded = Application.absoluteURL != null && Application.absoluteURL.IndexOf("embed=1", System.StringComparison.Ordinal) >= 0;
            string requested = QueryScene(Application.absoluteURL);
            if (requested != null && requested != SceneManager.GetActiveScene().name) SceneManager.LoadScene(requested);
        }

        private static string QueryScene(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            int q = url.IndexOf("scene=", System.StringComparison.OrdinalIgnoreCase);
            if (q < 0) return null;
            string value = url.Substring(q + 6);
            int end = value.IndexOfAny(new[] { '&', '#' });
            if (end >= 0) value = value.Substring(0, end);
            foreach (var s in Scenes)
            {
                if (string.Equals(s, value, System.StringComparison.OrdinalIgnoreCase)) return s;
            }
            return null;
        }

        private void OnGUI()
        {
            if (embedded) return;
            GUI.depth = -100;
            const float h = 26f;
            float w = 120f, x = Screen.width - (w + 4) * (Scenes.Length + 1) - 6, y = Screen.height - h - 6;
            string current = SceneManager.GetActiveScene().name;
            for (int i = 0; i < Scenes.Length; i++)
            {
                bool on = Scenes[i] == current;
                var old = GUI.backgroundColor;
                if (on) GUI.backgroundColor = new Color(0.98f, 0.75f, 0.14f);
                if (GUI.Button(new Rect(x + i * (w + 4), y, w, h), Labels[i]) && !on) SceneManager.LoadScene(Scenes[i]);
                GUI.backgroundColor = old;
            }
            if (GUI.Button(new Rect(x + Scenes.Length * (w + 4), y, w, h), "GitHub ↗")) Application.OpenURL(Repository);
        }
    }
}
