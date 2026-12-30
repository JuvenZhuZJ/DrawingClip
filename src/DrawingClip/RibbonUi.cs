using System;
using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Windows;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace DrawingClip
{
    /// <summary>功能區的 DrawingClip 索引標籤。不寫入使用者的 CUIx，只在外掛載入期間存在。</summary>
    internal static class RibbonUi
    {
        private const string TabId = "DRAWINGCLIP_TAB";
        private static bool _pending;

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
                if (ribbon != null && ribbon.FindTab(TabId) == null) ribbon.Tabs.Add(CreateTab());
            }
            catch (Exception ex)
            {
                CadApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage(
                    $"\nDrawingClip 按鈕建立失敗，仍可輸入指令使用：{ex.Message}");
            }
        }

        private static RibbonTab CreateTab()
        {
            var source = new RibbonPanelSource { Title = "剖面窄帶顯示" };
            source.Items.Add(Button("裁剪\n顯示", "DRAWINGCLIP", "clip", "選取平面圖物件，再框選要顯示的範圍；範圍外的部分暫時隱藏。"));
            source.Items.Add(Button("調整\n範圍", "DRAWINGCLIPEDIT", "edit", "拖動畫面上的框，調整目前的顯示範圍。物件不必重選。"));
            source.Items.Add(Button("還原\n顯示", "DRAWINGCLIPOFF", "off", "還原目前圖檔的完整顯示。"));
            source.Items.Add(new RibbonSeparator());
            source.Items.Add(Button("功能\n檢查", "DRAWINGCLIPTEST", "test", "在新的空白圖中建立測試圖形，並檢查外掛功能是否正常。"));

            var tab = new RibbonTab { Title = "DrawingClip", Id = TabId };
            tab.Panels.Add(new RibbonPanel { Source = source });
            return tab;
        }

        private static RibbonButton Button(string text, string command, string icon, string help) => new RibbonButton
        {
            Id = "DRAWINGCLIP_" + icon,
            Text = text,
            ShowText = true,
            ShowImage = true,
            Size = RibbonItemSize.Large,
            Orientation = Orientation.Vertical,
            LargeImage = LoadIcon(icon + "32.png"),
            Image = LoadIcon(icon + "16.png"),
            ToolTip = new RibbonToolTip { Title = text.Replace("\n", ""), Content = help, Command = command, IsHelpEnabled = false },
            CommandHandler = new RunCommand(command),
        };

        private static BitmapImage LoadIcon(string name)
        {
            using (Stream stream = typeof(RibbonUi).Assembly.GetManifestResourceStream("DrawingClip.Icons." + name))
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
