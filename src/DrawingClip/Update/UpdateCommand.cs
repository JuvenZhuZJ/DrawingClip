using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using Autodesk.AutoCAD.Runtime;
using DrawingClip.Update;
using static DrawingClip.Lang;

[assembly: CommandClass(typeof(UpdateCommand))]

namespace DrawingClip.Update
{
    public static class UpdateCommand
    {
        private static string Title => Tr("剖面框 檢查更新", "Section Frame Update");

        /// <summary>檢查並下載更新。外掛檔案在 AutoCAD 執行期間被鎖定，因此由安裝程式等 AutoCAD 關閉後再安裝。</summary>
        [CommandMethod("DRAWINGCLIPUPDATE", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
        public static void Run()
        {
            try
            {
                Version current = UpdateInfo.Normalize(typeof(UpdateCommand).Assembly.GetName().Version);
                UpdateInfo latest = Wait(UpdateClient.CheckAsync);
                if (latest.Version <= current)
                {
                    MessageBox.Show(Tr($"目前是最新版本 ({current})。", $"You have the latest version ({current})."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (MessageBox.Show(Tr($"有新版本 {latest.Version} (目前 {current})。\n\n{latest.Notes}\n\n要下載並安裝嗎？", $"Version {latest.Version} is available (you have {current}).\n\n{latest.Notes}\n\nDownload and install it?"),
                        Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

                string setup = Wait(() => UpdateClient.DownloadAsync(latest));
                Process.Start(new ProcessStartInfo(setup, Lang.Chinese ? "/update zh" : "/update en") { UseShellExecute = true });
                MessageBox.Show(Tr("已下載完成。\n\n請存檔並關閉所有 AutoCAD 視窗，更新會自動安裝。", "Download complete.\n\nSave your work and close all AutoCAD windows. The update then installs by itself."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (System.Exception ex)
            {
                string reason = (ex is System.Net.Http.HttpRequestException || ex is TaskCanceledException)
                    ? Tr("無法連線到 GitHub，請確認網路連線。\n", "Could not reach GitHub. Check your internet connection.\n") + (ex.InnerException?.Message ?? ex.Message) : ex.Message;
                MessageBox.Show(reason, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // 在背景執行緒等待，避免同步內容造成死結
        private static T Wait<T>(Func<Task<T>> action) => Task.Run(action).GetAwaiter().GetResult();
    }
}
