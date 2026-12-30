using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using static DrawingClip.Lang;

namespace DrawingClip.Installer
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            // 由外掛啟動時沿用 AutoCAD 的語言，否則依 Windows 顯示語言
            if (args.Length > 1) Chinese = args[1] == "zh";
            else Use(CultureInfo.CurrentUICulture.LCID);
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
            Text = Tr("DrawingClip 安裝程式", "DrawingClip Setup");
            Font = new Font(Chinese ? "Microsoft JhengHei UI" : "Segoe UI", 10F);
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
                Text = Tr("AutoCAD 剖面框工具，支援 2019 到 2027 版。", "Section frames for AutoCAD 2019 to 2027."), ForeColor = Color.DimGray,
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
                Tr("安裝完成！\n\n請開啟 AutoCAD，上方功能區會出現「剖面框」索引標籤。\n若詢問是否載入 DrawingClip.dll，請選「永遠載入」。", "Installed!\n\nOpen AutoCAD and look for the Section Frame tab in the ribbon.\nIf asked whether to load DrawingClip.dll, choose Always Load."));

            _remove.Text = Tr("移除", "Remove");
            _remove.Location = new Point(320, 214);
            _remove.Size = new Size(134, 52);
            _remove.FlatStyle = FlatStyle.Flat;
            _remove.Click += (s, e) =>
            {
                if (MessageBox.Show(this, Tr("確定要移除 DrawingClip 嗎？", "Remove DrawingClip?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    Run(Setup.Uninstall, Tr("已移除 DrawingClip。", "DrawingClip has been removed."));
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
            _install.Text = Tr("等待 AutoCAD 關閉…", "Waiting for AutoCAD…");
            _status.Text = Tr("新版本已準備好。\n\n請存檔並關閉所有 AutoCAD 視窗，更新會自動安裝。\n關閉這個視窗則取消更新。", "The new version is ready.\n\nSave your work and close all AutoCAD windows. It then installs by itself.\nClose this window to cancel.");
            var timer = new Timer { Interval = 1000 };
            timer.Tick += (s, e) =>
            {
                if (Setup.IsAutoCadRunning) return;
                timer.Stop();
                timer.Dispose();
                _install.Enabled = true;
                Run(Setup.Install, Tr("更新完成！\n\n請重新開啟 AutoCAD。", "Updated!\n\nYou can open AutoCAD again."));
                Activate();
            };
            timer.Start();
        }

        private static string Describe()
        {
            List<string> years = Setup.FindAutoCad(out List<string> unsupported);
            string text = years.Count > 0
                ? Tr("已找到 AutoCAD ", "Found AutoCAD ") + string.Join(Tr("、", ", "), years) + Tr("。", ".")
                : Tr("沒有偵測到支援的 AutoCAD。仍可安裝，之後裝好 AutoCAD 就能使用。", "No supported AutoCAD was found. You can still install and add AutoCAD later.");
            if (unsupported.Count > 0) text += Tr("\n不支援的版本：", "\nNot supported: ") + string.Join(Tr("、", ", "), unsupported);
            return text + (Setup.IsInstalled
                ? Tr("\n\nDrawingClip 已安裝，可重新安裝或更新。", "\n\nDrawingClip is installed. You can reinstall or update it.")
                : Tr("\n\n按下「安裝」，檔案會自動放到正確的位置。", "\n\nClick Install and the files go to the right place."));
        }

        private void RefreshButtons()
        {
            _install.Text = Setup.IsInstalled ? Tr("重新安裝 / 更新", "Reinstall / Update") : Tr("安裝", "Install");
            _remove.Enabled = Setup.IsInstalled;
        }

        private void Run(Action action, string success)
        {
            while (Setup.IsAutoCadRunning)
                if (MessageBox.Show(this, Tr("AutoCAD 正在執行。\n請先存檔並關閉 AutoCAD，再按「重試」。", "AutoCAD is running.\nSave your work, close AutoCAD, then click Retry."), Text,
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
                _status.Text = Tr("未完成：", "Not completed: ") + ex.Message + Tr("\n\n請確認 AutoCAD 已關閉，再試一次。", "\n\nMake sure AutoCAD is closed and try again.");
            }
            RefreshButtons();
        }
    }
}
