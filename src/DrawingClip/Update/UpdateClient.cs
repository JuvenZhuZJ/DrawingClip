using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;
using static DrawingClip.Lang;

namespace DrawingClip.Update
{
    /// <summary>download/version.txt 的內容：第一行版本、第二行安裝檔 SHA-256，其餘為更新說明 (中文、英文)。</summary>
    internal sealed class UpdateInfo
    {
        public Version Version { get; private set; }
        public string Sha256 { get; private set; }
        public string Notes { get; private set; }

        public static UpdateInfo Parse(string text)
        {
            string[] lines = (text ?? "").Replace("\r", "").Split('\n');
            if (lines.Length < 2 || !Version.TryParse(lines[0].Trim(), out Version version)
                || lines[1].Trim().Length != 64 || !lines[1].Trim().All(Uri.IsHexDigit))
                throw new InvalidDataException(Tr("更新資訊格式不正確。", "The update information is not valid."));
            return new UpdateInfo
            {
                Version = Normalize(version),
                Sha256 = lines[1].Trim().ToLowerInvariant(),
                Notes = PickLanguage(string.Join("\n", lines.Skip(2))),
            };
        }

        /// <summary>更新說明先中文、後英文，以單獨一行 --- 分隔。</summary>
        private static string PickLanguage(string notes)
        {
            string[] parts = notes.Split(new[] { "\n---\n" }, 2, StringSplitOptions.None);
            return Tr(parts[0], parts[parts.Length - 1]).Trim();
        }

        /// <summary>1.6.0 與 1.6.0.0 視為相同。</summary>
        public static Version Normalize(Version v) => new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
    }

    /// <summary>從 GitHub 取得更新。HEAD 代表預設分支，日後改分支名稱也不受影響。</summary>
    internal static class UpdateClient
    {
        private const string Root = "https://raw.githubusercontent.com/JuvenZhuZJ/DrawingClip/HEAD/download/";

        public static async Task<UpdateInfo> CheckAsync()
        {
            using (HttpClient http = Create(15))
                return UpdateInfo.Parse(await http.GetStringAsync(Root + "version.txt").ConfigureAwait(false));
        }

        /// <summary>下載安裝檔並核對 SHA-256；不符時不會寫入磁碟。</summary>
        public static async Task<string> DownloadAsync(UpdateInfo info)
        {
            byte[] data;
            using (HttpClient http = Create(120))
                data = await http.GetByteArrayAsync(Root + "DrawingClipSetup.exe").ConfigureAwait(false);

            string hash;
            using (SHA256 sha = SHA256.Create())
                hash = string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2")));
            if (hash != info.Sha256) throw new InvalidDataException(Tr("安裝檔核對不符，可能剛發布、尚未同步。請過幾分鐘再試。", "The download does not match its checksum. A new version may have just been published; try again in a few minutes."));

            string folder = Path.Combine(Path.GetTempPath(), "DrawingClip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "DrawingClipSetup.exe");
            File.WriteAllBytes(path, data);
            return path;
        }

        private static HttpClient Create(int seconds)
        {
#if NETFRAMEWORK
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
#endif
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(seconds) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DrawingClip-Updater");
            return http;
        }
    }
}
