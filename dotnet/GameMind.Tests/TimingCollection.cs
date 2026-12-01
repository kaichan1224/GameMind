using Xunit;

namespace GameMind.Tests
{
    /// <summary>
    /// 時間や並列の速度を測るテストの集まり。他のテストと同時に走るとコアを取り合って結果がぶれる
    /// （CI の 2 コアのマシンでは並列探索の速度向上が測れなくなる）ので、並列実行を止めて単独で走らせる。
    /// </summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class TimingCollection
    {
        public const string Name = "Timing";
    }
}
