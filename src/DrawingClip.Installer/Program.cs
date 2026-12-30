using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace DrawingClip.Installer
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm(args.Length > 0 && args[0] == "/update"));
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly Label _status = new Label();
        private readonly Button _install = new Button();
        private readonly Button _remove = new Button();

        public SetupForm(bool update)
        {
            Text = "DrawingClip 安裝程式";
            Font = new Font("Microsoft JhengHei UI", 10F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(480, 290);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            var title = new Label
            {
                Text = "DrawingClip", Font = new Font(Font.FontFamily, 18F, FontStyle.Bold),
                Location = new Point(24, 18), Size = new Size(430, 38),
            };
            var intro = new Label
            {
                Text = "AutoCAD 剖面框工具，支援 2019 到 2027 版。", ForeColor = Color.DimGray,
                Location = new Point(26, 58), Size = new Size(430, 24),
            };
            _status.Location = new Point(26, 94);
            _status.Size = new Size(430, 106);

            _install.Location = new Point(26, 214);
            _install.Size = new Size(280, 52);
            _install.FlatStyle = FlatStyle.Flat;
            _install.FlatAppearance.BorderSize = 0;
            _install.BackColor = Color.FromArgb(30, 110, 190);
            _install.ForeColor = Color.White;
            _install.Font = new Font(Font.FontFamily, 13F, FontStyle.Bold);
            _install.Click += (s, e) => Run(Setup.Install,
                "安裝完成！\n\n請開啟 AutoCAD，上方功能區會出現「剖面框」索引標籤。\n若詢問是否載入 DrawingClip.dll，請選「永遠載入」。");

            _remove.Text = "移除";
            _remove.Location = new Point(320, 214);
            _remove.Size = new Size(134, 52);
            _remove.FlatStyle = FlatStyle.Flat;
            _remove.Click += (s, e) =>
            {
                if (MessageBox.Show(this, "確定要移除 DrawingClip 嗎？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    Run(Setup.Uninstall, "已移除 DrawingClip。");
            };

            Controls.AddRange(new Control[] { title, intro, _status, _install, _remove });
            AcceptButton = _install;
            _status.Text = Describe();
            RefreshButtons();
            if (update) WaitAndInstall();
        }

        /// <summary>由外掛的「檢查更新」啟動：等 AutoCAD 關閉後自動安裝。</summary>
        private void WaitAndInstall()
        {
            _install.Enabled = _remove.Enabled = false;
            _install.Text = "等待 AutoCAD 關閉…";
            _status.Text = "新版本已準備好。\n\n請存檔並關閉所有 AutoCAD 視窗，更新會自動安裝。\n關閉這個視窗則取消更新。";
            var timer = new Timer { Interval = 1000 };
            timer.Tick += (s, e) =>
            {
                if (Setup.IsAutoCadRunning) return;
                timer.Stop();
                timer.Dispose();
                _install.Enabled = true;
                Run(Setup.Install, "更新完成！\n\n請重新開啟 AutoCAD。");
                Activate();
            };
            timer.Start();
        }

        private static string Describe()
        {
            List<string> years = Setup.FindAutoCad(out List<string> unsupported);
            string text = years.Count > 0
                ? "已找到 AutoCAD " + string.Join("、", years) + "。"
                : "沒有偵測到支援的 AutoCAD。仍可安裝，之後裝好 AutoCAD 就能使用。";
            if (unsupported.Count > 0) text += "\n不支援的版本：" + string.Join("、", unsupported);
            return text + (Setup.IsInstalled
                ? "\n\nDrawingClip 已安裝，可重新安裝或更新。"
                : "\n\n按下「安裝」，檔案會自動放到正確的位置。");
        }

        private void RefreshButtons()
        {
            _install.Text = Setup.IsInstalled ? "重新安裝 / 更新" : "安裝";
            _remove.Enabled = Setup.IsInstalled;
        }

        private void Run(Action action, string success)
        {
            while (Setup.IsAutoCadRunning)
                if (MessageBox.Show(this, "AutoCAD 正在執行。\n請先存檔並關閉 AutoCAD，再按「重試」。", Text,
                        MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning) != DialogResult.Retry) return;
            try
            {
                action();
                _status.ForeColor = Color.FromArgb(20, 120, 60);
                _status.Text = success;
            }
            catch (Exception ex)
            {
                _status.ForeColor = Color.Firebrick;
                _status.Text = "未完成：" + ex.Message + "\n\n請確認 AutoCAD 已關閉，再試一次。";
            }
            RefreshButtons();
        }
    }
}
