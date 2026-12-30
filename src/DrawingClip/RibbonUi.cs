using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Windows;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using static DrawingClip.Lang;

namespace DrawingClip
{
    /// <summary>功能區的「剖面框」索引標籤。不寫入使用者的 CUIx，只在外掛載入期間存在。</summary>
    internal static class RibbonUi
    {
        private const string TabId = "DRAWINGCLIP_TAB";
        private static bool _pending, _rebuild;

        public static void Start()
        {
            // 功能區可能晚於外掛建立；切換工作區也會重建功能區並移除自訂索引標籤
            ComponentManager.ItemInitialized += OnItemInitialized;
            CadApp.SystemVariableChanged += OnSystemVariableChanged;
            CreateWhenIdle();
        }

        public static void Stop()
        {
            ComponentManager.ItemInitialized -= OnItemInitialized;
            CadApp.SystemVariableChanged -= OnSystemVariableChanged;
            if (_pending) CadApp.Idle -= OnIdle;
            _pending = false;
            RibbonControl ribbon = ComponentManager.Ribbon;
            RibbonTab tab = ribbon?.FindTab(TabId);
            if (tab != null) ribbon.Tabs.Remove(tab);
        }

        private static void OnItemInitialized(object sender, RibbonItemEventArgs e)
        {
            RibbonControl ribbon = ComponentManager.Ribbon;
            if (ribbon != null && ribbon.FindTab(TabId) == null) CreateWhenIdle();
        }

        private static void OnSystemVariableChanged(object sender, SystemVariableChangedEventArgs e)
        {
            if (string.Equals(e.Name, "WSCURRENT", StringComparison.OrdinalIgnoreCase)) CreateWhenIdle();
            if (string.Equals(e.Name, "COLORTHEME", StringComparison.OrdinalIgnoreCase))
            {
                _rebuild = true; // 深色、淺色介面使用不同圖示
                CreateWhenIdle();
            }
        }

        private static void CreateWhenIdle()
        {
            if (_pending) return;
            _pending = true;
            CadApp.Idle += OnIdle;
        }

        private static void OnIdle(object sender, EventArgs e)
        {
            CadApp.Idle -= OnIdle;
            _pending = false;
            try
            {
                RibbonControl ribbon = ComponentManager.Ribbon;
                if (ribbon == null) return;
                RibbonTab old = ribbon.FindTab(TabId);
                if (old != null && !_rebuild) return;
                _rebuild = false;
                RibbonTab tab = CreateTab();
                bool active = old != null && old.IsActive;
                if (old != null) ribbon.Tabs.Remove(old);
                ribbon.Tabs.Add(tab);
                if (active) tab.IsActive = true;
            }
            catch (Exception ex)
            {
                CadApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage(
                    Tr($"\nDrawingClip 按鈕建立失敗，仍可輸入指令使用：{ex.Message}", $"\nDrawingClip could not create its buttons. The commands still work when typed: {ex.Message}"));
            }
        }

        private static RibbonTab CreateTab()
        {
            var source = new RibbonPanelSource { Title = Tr("剖面框", "Section Frame") };
            source.Items.Add(Setup(new RibbonButton(), Tr("新增\n剖面框", "New\nFrame"), "DRAWINGCLIP", "clip", Tr("選取平面圖物件，點一下定出水平或垂直切線，再點選要保留的一側；另一側暫時隱藏。一張圖可以有多個剖面框。", "Select plan objects, place a horizontal or vertical cutting line, then click the side to keep. The other side is hidden temporarily. A drawing can have several frames.")));
            source.Items.Add(Setup(new RibbonButton(), Tr("調整\n範圍", "Adjust\nRange"), "DRAWINGCLIPEDIT", "edit", Tr("拖動剖面框調整範圍，或按紅色叉叉刪除。也可以直接點圖面上的框線。", "Drag a section frame to change its range, or click the red X to delete it. You can also click the frame line in the drawing.")));
            source.Items.Add(Setup(new RibbonButton(), Tr("反轉", "Flip"), "DRAWINGCLIPFLIP", "flip", Tr("將剖面框沿點選的邊翻到另一側，裁剪的物件不變。", "Flip the section frame across the edge you click. The cropped objects stay the same.")));
            source.Items.Add(Setup(new RibbonButton(), Tr("加入\n物件", "Add\nObjects"), "DRAWINGCLIPADD", "add", Tr("有線條沒被裁掉時使用：選取它，加入剖面框。", "Use this when a line was not cropped: select it to add it to a section frame.")));

            source.Items.Add(Setup(new RibbonButton(), Tr("暫時\n顯示", "Show\nAll"), "DRAWINGCLIPTOGGLE", "toggle", Tr("暫時完整顯示所有物件，再按一次恢復裁剪。期間整批移動物件，剖面框會跟著移動。", "Show all objects in full for now. Click again to resume cropping. If you move the objects together meanwhile, the frame follows.")));

            // 上半部直接還原選定的框；箭頭清單提供「全部還原」
            var restore = new RibbonSplitButton { IsSplit = true, IsSynchronizedWithCurrentItem = false };
            Setup(restore, Tr("還原\n顯示", "Remove\nFrame"), "DRAWINGCLIPREMOVE", "off", Tr("還原選定的剖面框。按下方箭頭可全部還原。", "Remove the chosen section frame. Use the arrow below to remove all."));
            restore.Items.Add(Setup(new RibbonButton(), Tr("還原選定的剖面框", "Remove Chosen Frame"), "DRAWINGCLIPREMOVE", "off", Tr("還原選定的剖面框。", "Remove the chosen section frame.")));
            restore.Items.Add(Setup(new RibbonButton(), Tr("全部還原", "Remove All Frames"), "DRAWINGCLIPOFF", "off", Tr("還原目前圖檔的所有剖面框。", "Remove every section frame in this drawing."), "all"));
            source.Items.Add(restore);

            source.Items.Add(new RibbonSeparator());
            source.Items.Add(Setup(new RibbonButton(), Tr("功能\n檢查", "Self\nTest"), "DRAWINGCLIPTEST", "test", Tr("在新的空白圖中建立測試圖形，並檢查外掛功能是否正常。", "Create test geometry in a new, empty drawing and check that the plug-in works.")));
            source.Items.Add(Setup(new RibbonButton(), Tr("檢查\n更新", "Check for\nUpdates"), "DRAWINGCLIPUPDATE", "update", Tr("檢查是否有新版本；下載後關閉 AutoCAD 即自動安裝。", "Check for a new version. After the download, it installs once AutoCAD is closed.")));

            var tab = new RibbonTab { Title = Tr("剖面框", "Section Frame"), Id = TabId };
            tab.Panels.Add(new RibbonPanel { Source = source });
            return tab;
        }

        private static RibbonButton Setup(RibbonButton button, string text, string command, string icon, string help, string id = null)
        {
            button.Id = "DRAWINGCLIP_" + (id ?? icon + text.Length);
            button.Text = text;
            button.ShowText = true;
            button.ShowImage = true;
            button.Size = RibbonItemSize.Large;
            button.Orientation = Orientation.Vertical;
            button.LargeImage = LoadIcon(icon, 32);
            button.Image = LoadIcon(icon, 16);
            button.ToolTip = new RibbonToolTip { Title = text.Replace("\n", Chinese ? "" : " "), Content = help, Command = command, IsHelpEnabled = false };
            button.CommandHandler = new RunCommand(command);
            return button;
        }

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        public static double DpiScale()
        {
            try { return GetDpiForSystem() / 96.0; }
            catch (EntryPointNotFoundException) { return 1; } // Windows 7/8
        }

        /// <summary>依螢幕縮放選用 1、1.5、2、3 倍的圖檔。圖檔內含對應 DPI，顯示大小不變但更清晰。</summary>
        private static BitmapImage LoadIcon(string name, int size)
        {
            double scale = DpiScale();
            string theme = Convert.ToInt32(CadApp.GetSystemVariable("COLORTHEME")) == 0 ? "dark" : "light";
            int pixels = scale <= 1 ? size : scale <= 1.5 ? size * 3 / 2 : scale <= 2 ? size * 2 : size * 3;
            using (Stream stream = typeof(RibbonUi).Assembly.GetManifestResourceStream($"DrawingClip.Icons.{name}_{theme}{size}_{pixels}.png"))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        private sealed class RunCommand : ICommand
        {
            private readonly string _command;
            public RunCommand(string command) { _command = command; }
            public event EventHandler CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object parameter) => true;

            // 和 AutoCAD 內建按鈕相同：先取消執行中的指令
            public void Execute(object parameter) =>
                CadApp.DocumentManager.MdiActiveDocument?.SendStringToExecute("\u001b\u001b_." + _command + " ", true, false, true);
        }
    }
}
