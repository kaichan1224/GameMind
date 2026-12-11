using UnityEngine;

namespace GameMind.Samples.Unity.GomokuView
{
    /// <summary>
    /// IMGUI の上に作った小さな描画と入力の道具（追加パッケージなし）。角丸の四角・円・輪・発光・線・縁取り文字と、
    /// マウスとタッチを同じに扱うポインタ。座標はすべて GUI の座標（左上が原点、ピクセル）。
    /// 描画は OnGUI の Repaint のときだけ呼ぶ。ボタンの判定は <see cref="Pointer"/> の状態（Update で更新）を使う。
    /// </summary>
    internal static class Ui
    {
        private static Texture2D white, radial, fadeDown, fadeUp;
        private static GUIStyle body, title;
        private static readonly GUIContent Content = new GUIContent();

        /// <summary>画面の大きさに対する倍率（短い辺 720 ピクセルで 1）。</summary>
        public static float S { get; private set; } = 1f;

        /// <summary>本文のフォント。</summary>
        public static Font BodyFont { get; set; }

        /// <summary>見出し・数字のフォント。</summary>
        public static Font TitleFont { get; set; }

        /// <summary>白い 1 ピクセルのテクスチャ。</summary>
        public static Texture2D White
        {
            get
            {
                if (white == null)
                {
                    white = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                    white.SetPixel(0, 0, Color.white);
                    white.Apply();
                }
                return white;
            }
        }

        /// <summary>中心から外へ薄くなる円（発光・影）。</summary>
        public static Texture2D Radial
        {
            get
            {
                if (radial == null)
                {
                    const int n = 64;
                    radial = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                    for (int y = 0; y < n; y++)
                        for (int x = 0; x < n; x++)
                        {
                            float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                            float d = Mathf.Sqrt(dx * dx + dy * dy);
                            float a = Mathf.Clamp01(1f - d);
                            radial.SetPixel(x, y, new Color(1f, 1f, 1f, a * a));
                        }
                    radial.Apply();
                }
                return radial;
            }
        }

        private static Texture2D Fade(bool down)
        {
            var t = new Texture2D(1, 32, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < 32; y++)
            {
                float a = y / 31f; // テクスチャの y は下から
                t.SetPixel(0, y, new Color(1f, 1f, 1f, down ? a : 1f - a));
            }
            t.Apply();
            return t;
        }

        /// <summary>フレームの始めに呼ぶ（倍率を画面に合わせる）。</summary>
        public static void BeginFrame()
        {
            S = Mathf.Clamp(Mathf.Min(Screen.width, Screen.height) / 720f, 0.45f, 3f);
        }

        /// <summary>設計上の大きさをピクセルにする。</summary>
        public static float Px(float v) => v * S;

        // ------------------------------------------------------------------
        // 図形
        // ------------------------------------------------------------------

        /// <summary>塗りつぶした（角丸の）四角。</summary>
        public static void Box(Rect r, Color c, float radius = 0f)
        {
            if (c.a <= 0f) return;
            GUI.DrawTexture(r, White, ScaleMode.StretchToFill, true, 0f, c, 0f, Mathf.Min(radius, Mathf.Min(r.width, r.height) * 0.5f));
        }

        /// <summary>四角の枠線。</summary>
        public static void Frame(Rect r, Color c, float width, float radius = 0f)
        {
            if (c.a <= 0f) return;
            GUI.DrawTexture(r, White, ScaleMode.StretchToFill, true, 0f, c, width, Mathf.Min(radius, Mathf.Min(r.width, r.height) * 0.5f));
        }

        /// <summary>上の色から下の色へのグラデーション（角は丸められない）。</summary>
        public static void Gradient(Rect r, Color top, Color bottom)
        {
            if (fadeDown == null) fadeDown = Fade(true);
            Box(r, bottom);
            GUI.DrawTexture(r, fadeDown, ScaleMode.StretchToFill, true, 0f, top, 0f, 0f);
        }

        /// <summary>下の端から上へ消える色の帯（床の明かりなど）。</summary>
        public static void FadeUp(Rect r, Color bottom)
        {
            if (fadeUp == null) fadeUp = Fade(false);
            GUI.DrawTexture(r, fadeUp, ScaleMode.StretchToFill, true, 0f, bottom, 0f, 0f);
        }

        /// <summary>塗りつぶした円。</summary>
        public static void Circle(Vector2 center, float radius, Color c) =>
            Box(new Rect(center.x - radius, center.y - radius, radius * 2f, radius * 2f), c, radius);

        /// <summary>円の輪。</summary>
        public static void Ring(Vector2 center, float radius, float width, Color c) =>
            Frame(new Rect(center.x - radius, center.y - radius, radius * 2f, radius * 2f), c, width, radius);

        /// <summary>中心が明るく外へ消える発光。</summary>
        public static void Glow(Vector2 center, float radius, Color c)
        {
            if (c.a <= 0f) return;
            GUI.DrawTexture(new Rect(center.x - radius, center.y - radius, radius * 2f, radius * 2f), Radial, ScaleMode.StretchToFill, true, 0f, c, 0f, 0f);
        }

        /// <summary>楕円（影など）。</summary>
        public static void Ellipse(Vector2 center, float rx, float ry, Color c) =>
            Box(new Rect(center.x - rx, center.y - ry, rx * 2f, ry * 2f), c, Mathf.Min(rx, ry));

        /// <summary>太さのある線分。</summary>
        public static void Line(Vector2 a, Vector2 b, float width, Color c)
        {
            Vector2 d = b - a;
            float len = d.magnitude;
            if (len < 0.01f || c.a <= 0f) return;
            float angle = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            var m = GUI.matrix;
            GUIUtility.RotateAroundPivot(angle, a);
            GUI.DrawTexture(new Rect(a.x, a.y - width * 0.5f, len, width), White, ScaleMode.StretchToFill, true, 0f, c, 0f, width * 0.5f);
            GUI.matrix = m;
        }

        /// <summary>中心 center、角度 angle（度）だけ回した四角。</summary>
        public static void RotatedBox(Vector2 center, Vector2 size, float angle, Color c, float radius = 0f)
        {
            var m = GUI.matrix;
            GUIUtility.RotateAroundPivot(angle, center);
            Box(new Rect(center.x - size.x * 0.5f, center.y - size.y * 0.5f, size.x, size.y), c, radius);
            GUI.matrix = m;
        }

        /// <summary>角丸のパネル（影・塗り・枠）。</summary>
        public static void Panel(Rect r, Color fill, Color border, float radius, float borderWidth = 2f, float shadow = 6f)
        {
            if (shadow > 0f) Box(new Rect(r.x + shadow * 0.4f, r.y + shadow, r.width, r.height), new Color(0f, 0f, 0f, 0.28f * fill.a), radius);
            Box(r, fill, radius);
            if (borderWidth > 0f) Frame(r, border, borderWidth, radius);
        }

        // ------------------------------------------------------------------
        // 文字
        // ------------------------------------------------------------------

        private static GUIStyle Style(bool heading)
        {
            if (body == null)
            {
                body = new GUIStyle(GUI.skin.label) { richText = false, wordWrap = false, clipping = TextClipping.Overflow, padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0) };
                title = new GUIStyle(body);
            }
            if (BodyFont != null && body.font != BodyFont) body.font = BodyFont;
            if (TitleFont != null && title.font != TitleFont) title.font = TitleFont;
            return heading ? title : body;
        }

        /// <summary>文字を書く。size は設計上の大きさ（倍率をかける）。outline が正なら縁取りする。</summary>
        public static void Text(Rect r, string s, float size, Color c, TextAnchor anchor = TextAnchor.MiddleLeft, bool heading = false,
            bool wrap = false, float outline = 0f, Color? outlineColor = null)
        {
            if (string.IsNullOrEmpty(s) || c.a <= 0f) return;
            var st = Style(heading);
            st.fontSize = Mathf.Max(6, Mathf.RoundToInt(size * S));
            st.alignment = anchor;
            st.wordWrap = wrap;
            Content.text = s;
            if (outline > 0f)
            {
                var oc = outlineColor ?? new Color(0f, 0f, 0f, 0.85f);
                oc.a *= c.a;
                st.normal.textColor = oc;
                float o = Mathf.Max(1f, outline * S);
                for (int i = 0; i < 8; i++)
                {
                    float ang = i * Mathf.PI * 0.25f;
                    GUI.Label(new Rect(r.x + Mathf.Cos(ang) * o, r.y + Mathf.Sin(ang) * o, r.width, r.height), Content, st);
                }
            }
            st.normal.textColor = c;
            GUI.Label(r, Content, st);
        }

        /// <summary>文字に影を付けて書く（小さい文字向け、縁取りより軽い）。</summary>
        public static void ShadowText(Rect r, string s, float size, Color c, TextAnchor anchor = TextAnchor.MiddleLeft, bool heading = false, bool wrap = false)
        {
            float o = Mathf.Max(1f, 1.5f * S);
            Text(new Rect(r.x + o, r.y + o, r.width, r.height), s, size, new Color(0f, 0f, 0f, 0.55f * c.a), anchor, heading, wrap);
            Text(r, s, size, c, anchor, heading, wrap);
        }

        /// <summary>文字の大きさ（1 行）。</summary>
        public static Vector2 Measure(string s, float size, bool heading = false)
        {
            var st = Style(heading);
            st.fontSize = Mathf.Max(6, Mathf.RoundToInt(size * S));
            st.wordWrap = false;
            Content.text = s;
            return st.CalcSize(Content);
        }

        /// <summary>幅 width で折り返したときの高さ。</summary>
        public static float WrappedHeight(string s, float size, float width, bool heading = false)
        {
            var st = Style(heading);
            st.fontSize = Mathf.Max(6, Mathf.RoundToInt(size * S));
            st.wordWrap = true;
            Content.text = s;
            return st.CalcHeight(Content, width);
        }

        // ------------------------------------------------------------------
        // ボタン
        // ------------------------------------------------------------------

        /// <summary>true の間は、ボタンなどが入力に反応しない（上に重なった画面があるときに、下の画面を描く間だけ立てる）。</summary>
        public static bool Blocked { get; set; }

        /// <summary>ポインタが四角の上にあるか（マウスのホバー、タッチなら押している間）。</summary>
        public static bool Hover(Rect r) => !Blocked && Pointer.Present && r.Contains(Pointer.Position);

        /// <summary>このフレームに四角の中で押して離したか（押した位置も四角の中のときだけ）。</summary>
        public static bool Clicked(Rect r) => !Blocked && Pointer.Released && r.Contains(Pointer.Position) && r.Contains(Pointer.PressPosition) && !Pointer.Consumed;

        /// <summary>このフレームに四角の中で押し始めたか。</summary>
        public static bool Pressed(Rect r) => !Blocked && Pointer.PressedNow && r.Contains(Pointer.Position) && !Pointer.Consumed;

        /// <summary>
        /// 角丸のボタン。押されたら true。ホバーで明るく、押している間は沈む。disabled なら薄く描いて押せない。
        /// </summary>
        public static bool Button(Rect r, string label, Color fill, Color textColor, float textSize = 26f, bool disabled = false, float radius = 14f, bool heading = false)
        {
            bool hover = !disabled && Hover(r);
            bool down = hover && Pointer.Held && r.Contains(Pointer.PressPosition);
            var rr = down ? new Rect(r.x, r.y + Px(3f), r.width, r.height) : r;
            var f = disabled ? Color.Lerp(fill, new Color(0.35f, 0.37f, 0.42f, fill.a), 0.65f) : hover ? Color.Lerp(fill, Color.white, 0.12f) : fill;
            if (!down) Box(new Rect(r.x, r.y + Px(4f), r.width, r.height), new Color(0f, 0f, 0f, 0.35f * f.a), Px(radius));
            Box(rr, f, Px(radius));
            Box(new Rect(rr.x + Px(3f), rr.y + Px(2f), rr.width - Px(6f), rr.height * 0.45f), new Color(1f, 1f, 1f, disabled ? 0.04f : 0.13f), Px(radius - 2f));
            Text(rr, label, textSize, disabled ? new Color(textColor.r, textColor.g, textColor.b, 0.5f) : textColor, TextAnchor.MiddleCenter, heading);
            if (disabled || !Clicked(r)) return false;
            Pointer.Consume();
            return true;
        }

        // ------------------------------------------------------------------
        // 補助
        // ------------------------------------------------------------------

        /// <summary>色の不透明度を変える。</summary>
        public static Color A(Color c, float a) => new Color(c.r, c.g, c.b, c.a * a);

        /// <summary>16 進の色（"#RRGGBB"）。</summary>
        public static Color Hex(string hex, float alpha = 1f)
        {
            ColorUtility.TryParseHtmlString(hex, out var c);
            c.a = alpha;
            return c;
        }

        /// <summary>減速して止まる補間。</summary>
        public static float EaseOut(float t)
        {
            t = Mathf.Clamp01(t);
            return 1f - (1f - t) * (1f - t) * (1f - t);
        }

        /// <summary>少し行き過ぎて戻る補間（ポップ）。</summary>
        public static float EaseOutBack(float t)
        {
            t = Mathf.Clamp01(t);
            const float c1 = 1.70158f, c3 = c1 + 1f;
            float u = t - 1f;
            return 1f + c3 * u * u * u + c1 * u * u;
        }

        /// <summary>中心と大きさから四角を作る。</summary>
        public static Rect Centered(Vector2 c, float w, float h) => new Rect(c.x - w * 0.5f, c.y - h * 0.5f, w, h);
    }

    /// <summary>
    /// マウスとタッチを同じに扱うポインタ。MonoBehaviour の Update の始めに <see cref="Update"/> を呼ぶ。座標は GUI の座標。
    /// </summary>
    internal static class Pointer
    {
        /// <summary>ポインタの位置。</summary>
        public static Vector2 Position { get; private set; }

        /// <summary>押し始めた位置。</summary>
        public static Vector2 PressPosition { get; private set; }

        /// <summary>押している間 true。</summary>
        public static bool Held { get; private set; }

        /// <summary>このフレームに押し始めた。</summary>
        public static bool PressedNow { get; private set; }

        /// <summary>このフレームに離した。</summary>
        public static bool Released { get; private set; }

        /// <summary>位置が意味を持つか（マウスがある、またはタッチ中・直後）。</summary>
        public static bool Present { get; private set; }

        /// <summary>押してから動いた距離の最大（ドラッグの判定）。</summary>
        public static float MaxTravel { get; private set; }

        /// <summary>このフレームの押し・離しをすでに誰かが使ったか。</summary>
        public static bool Consumed { get; private set; }

        /// <summary>マウスのホイールの量（上が正）。</summary>
        public static float Wheel { get; private set; }

        /// <summary>このフレームの押し・離しを使ったことにする（重なったボタンが二重に反応しないように）。</summary>
        public static void Consume() => Consumed = true;

        /// <summary>入力を読む（毎フレーム 1 回）。</summary>
        public static void Update()
        {
            Consumed = false;
            PressedNow = Released = false;
            Wheel = Input.mouseScrollDelta.y;
            bool held;
            Vector2 pos;
            if (Input.touchCount > 0)
            {
                var t = Input.GetTouch(0);
                pos = t.position;
                held = t.phase != TouchPhase.Ended && t.phase != TouchPhase.Canceled;
                Present = true;
            }
            else
            {
                pos = Input.mousePosition;
                held = Input.GetMouseButton(0);
                Present = Input.mousePresent || held || Held;
            }
            pos.y = Screen.height - pos.y;
            if (held && !Held)
            {
                PressedNow = true;
                PressPosition = pos;
                MaxTravel = 0f;
            }
            if (!held && Held) Released = true;
            if (held || Released) MaxTravel = Mathf.Max(MaxTravel, (pos - PressPosition).magnitude);
            Held = held;
            Position = pos;
        }
    }
}
