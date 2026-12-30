namespace DrawingClip
{
    /// <summary>介面語言：中文版 AutoCAD (或 Windows) 顯示中文，其他語言顯示英文。</summary>
    internal static class Lang
    {
        public static bool Chinese = true;

        /// <summary>依 Windows 語言代碼選擇；主要語言 4 為中文 (繁體、簡體)。</summary>
        public static void Use(int lcid) => Chinese = (lcid & 0x3FF) == 4;

        public static string Tr(string chinese, string english) => Chinese ? chinese : english;
    }
}
