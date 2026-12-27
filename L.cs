namespace VideoMonitor
{
    /// <summary>表示の言語。ゲームの言語設定が日本語なら日本語、それ以外（英語・中国語）は英語</summary>
    internal static class L
    {
        internal static bool Ja
        {
            get
            {
                try { return SaveManager.SaveSettingStatic.lang == 0; }
                catch { return true; }
            }
        }

        internal static string T(string ja, string en) => Ja ? ja : en;
    }
}
