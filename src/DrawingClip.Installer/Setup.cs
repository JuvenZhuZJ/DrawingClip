using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.Win32;

namespace DrawingClip.Installer
{
    /// <summary>安裝與移除邏輯。只會動到自己的 DrawingClip.bundle 資料夾。</summary>
    internal static class Setup
    {
        private static readonly Dictionary<string, string> Supported = new Dictionary<string, string>
        {
            ["R23.0"] = "2019", ["R23.1"] = "2020",
            ["R24.0"] = "2021", ["R24.1"] = "2022", ["R24.2"] = "2023", ["R24.3"] = "2024",
            ["R25.0"] = "2025", ["R25.1"] = "2026",
            ["R26.0"] = "2027",
        };

        public static string BundlePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk", "ApplicationPlugins", "DrawingClip.bundle");

        public static bool IsInstalled => File.Exists(Path.Combine(BundlePath, "PackageContents.xml"));

        public static bool IsAutoCadRunning => Process.GetProcessesByName("acad").Length > 0;

        /// <summary>這台電腦上的 AutoCAD 年份，例如 "2027"；不支援的版本列在 unsupported。</summary>
        public static List<string> FindAutoCad(out List<string> unsupported)
        {
            var found = new List<string>();
            unsupported = new List<string>();
            try
            {
                using (RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey root = hklm.OpenSubKey(@"SOFTWARE\Autodesk\AutoCAD"))
                {
                    if (root == null) return found;
                    foreach (string release in root.GetSubKeyNames().Where(n => n.StartsWith("R", StringComparison.OrdinalIgnoreCase)))
                        using (RegistryKey key = root.OpenSubKey(release))
                        {
                            // 移除 AutoCAD 後可能留下空的機碼，以執行檔是否存在為準
                            if (key == null || !key.GetSubKeyNames().Any(product => HasProgram(key, product))) continue;
                            if (Supported.TryGetValue(release.ToUpperInvariant(), out string year)) found.Add(year);
                            else unsupported.Add(release);
                        }
                }
            }
            catch (Exception) { } // 偵測只供顯示，失敗不影響安裝
            found.Sort();
            return found;
        }

        private static bool HasProgram(RegistryKey release, string product)
        {
            using (RegistryKey key = release.OpenSubKey(product))
                return key?.GetValue("AcadLocation") is string folder && File.Exists(Path.Combine(folder, "acad.exe"));
        }

        public static void Install()
        {
            Uninstall(); // 清掉舊版，避免殘留檔案
            using (Stream stream = typeof(Setup).Assembly.GetManifestResourceStream("bundle.zip"))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    if (entry.FullName.EndsWith("/")) continue;
                    string target = Path.Combine(BundlePath, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (Stream input = entry.Open())
                    using (FileStream output = File.Create(target)) input.CopyTo(output);
                }
        }

        public static void Uninstall()
        {
            if (Directory.Exists(BundlePath)) Directory.Delete(BundlePath, true);
        }
    }
}
