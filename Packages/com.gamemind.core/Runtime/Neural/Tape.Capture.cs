using System.Collections.Generic;

namespace GameMind.Neural
{
    public sealed partial class Tape
    {
        /// <summary>
        /// null でなければ、<see cref="Attention"/> を呼ぶたびに注意の重み（ソフトマックス後、[N, heads, T, T]）のテンソルをこのリストに追加する。
        /// 説明（Attention Rollout）のための読み取り専用の口で、計算結果は変えない。
        /// 追加されるテンソルはテープのプールのもので、次の <see cref="Reset"/> 後の計算で上書きされる（必要なら呼び出し側で複写する）。
        /// </summary>
        public List<Tensor> AttentionCapture { get; set; }
    }
}
