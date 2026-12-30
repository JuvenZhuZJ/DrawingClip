using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using Autodesk.AutoCAD.Runtime;
using DrawingClip.Update;

[assembly: CommandClass(typeof(UpdateCommand))]

namespace DrawingClip.Update
{
    public static class UpdateCommand
    {
        private const string Title = "剖面框 檢查更新";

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
                    MessageBox.Show($"目前是最新版本 ({current})。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (MessageBox.Show($"有新版本 {latest.Version} (目前 {current})。\n\n{latest.Notes}\n\n要下載並安裝嗎？",
                        Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

                string setup = Wait(() => UpdateClient.DownloadAsync(latest));
                Process.Start(new ProcessStartInfo(setup, "/update") { UseShellExecute = true });
                MessageBox.Show("已下載完成。\n\n請存檔並關閉所有 AutoCAD 視窗，更新會自動安裝。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (System.Exception ex)
            {
                string reason = (ex is System.Net.Http.HttpRequestException || ex is TaskCanceledException)
                    ? "無法連線到 GitHub，請確認網路連線。\n" + (ex.InnerException?.Message ?? ex.Message) : ex.Message;
                MessageBox.Show(reason, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // 在背景執行緒等待，避免同步內容造成死結
        private static T Wait<T>(Func<Task<T>> action) => Task.Run(action).GetAwaiter().GetResult();
    }
}
