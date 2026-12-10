namespace GameMind.Training
{
    /// <summary>
    /// 長い処理の進み具合の通知。done は終わった数、total は全体の数（対局なら局数、学習ならステップ数）。
    /// 対局の通知はワーカーのスレッドから呼ばれることがあるので、受け取る側はスレッド安全にする。
    /// 時間の計測と表示は呼び出し側（CLI など）が行う。
    /// </summary>
    /// <param name="done">終わった数。</param>
    /// <param name="total">全体の数。</param>
    public delegate void ProgressCallback(long done, long total);
}
