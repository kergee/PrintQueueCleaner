using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

internal class App
{
    internal readonly Window Window;
    readonly Printers printers;
    readonly Button refresh, clear, dismiss;
    readonly TextBlock heading, summary, note;
    readonly ItemsControl queues;
    readonly ScrollViewer scroll;
    readonly Border card;
    List<PrinterRow> preview;
    bool busy, reading;

    internal App(Printers source)
    {
        printers = source;
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml"))
            Window = (Window)XamlReader.Load(stream);
        refresh = (Button)Window.FindName("Refresh");
        clear = (Button)Window.FindName("Clear");
        dismiss = (Button)Window.FindName("Dismiss");
        heading = (TextBlock)Window.FindName("Heading");
        summary = (TextBlock)Window.FindName("Summary");
        note = (TextBlock)Window.FindName("Note");
        queues = (ItemsControl)Window.FindName("Queues");
        scroll = (ScrollViewer)Window.FindName("Scroll");
        card = (Border)Window.FindName("Card");
        scroll.MaxHeight = Math.Max(100, Math.Min(360, SystemParameters.WorkArea.Height - 295));
        Window.Loaded += delegate { Read(); };
        refresh.Click += delegate { Read(); };
        dismiss.Click += delegate { Window.Close(); };
        clear.Click += delegate { Clean(null); };
        queues.AddHandler(Button.ClickEvent, new RoutedEventHandler((sender, e) => {
            var button = e.OriginalSource as Button;
            if (button == null || !Object.Equals(button.Tag, "One")) return;
            var row = button.DataContext as PrinterRow;
            if (row != null && row.CanClearOne) Clean(row);
        }));
        Window.Closing += delegate(object sender, CancelEventArgs e) { e.Cancel = busy; };
    }
    void Show(string title, string subtitle, string message, List<PrinterRow> rows = null)
    {
        heading.Text = title;
        summary.Text = subtitle;
        note.Text = message;
        queues.ItemsSource = rows;
        scroll.ScrollToTop();
        card.Visibility = rows != null && rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        clear.Visibility = Visibility.Collapsed;
        dismiss.Content = "关闭";
        dismiss.IsEnabled = refresh.IsEnabled = !busy;
    }
    internal void ShowPreview(List<PrinterRow> rows)
    {
        preview = rows;
        int total = rows.Sum(row => row.Jobs.Count);
        int affected = rows.Count(row => row.HasJobs);
        int failed = rows.Count(row => row.Problem);
        string subtitle = "已检查 " + (rows.Count - failed) + " 台打印机";
        if (affected > 0) subtitle += "，其中 " + affected + " 台有保留记录";
        if (failed > 0) subtitle += "，另有 " + failed + " 台未能检查";
        if (rows.Count == 0) {
            Show("未发现打印机", "当前没有已安装或已连接的打印队列。", "添加打印机后，请点击刷新。");
        }
        else if (total == 0) {
            Show(failed == 0 ? "没有需要清理的记录" :
                (failed == rows.Count ? "无法读取打印队列" : "已检查的队列无需清理"), subtitle,
                failed > 0 ? "请检查连接和访问权限后刷新。" : "只检查你的保留记录，跳过排队中和正在打印的任务。", rows);
        }
        else {
            Show("可清理 " + total + " 条保留记录", subtitle,
                "只移除列出的保留记录，不删除原文件。已发送的内容仍可能打印。", rows);
            clear.Content = affected > 1 ? "全部清理（" + total + " 条）" : "清理 " + total + " 条";
            clear.Visibility = Visibility.Visible;
            dismiss.Content = "取消";
        }
    }
    async void Read()
    {
        if (busy || reading) return;
        reading = true;
        preview = null;
        Show("正在读取打印队列…", "正在查找本机已安装和已连接的打印机。", "只检查当前用户的保留记录。");
        refresh.IsEnabled = false;
        try { ShowPreview(await printers.Scan()); }
        catch (Exception ex) { Show("无法读取打印机列表", "请检查打印服务后刷新。", ex.Message); }
        finally { reading = false; }
    }
    async void Clean(PrinterRow one)
    {
        if (busy || preview == null || clear.Visibility != Visibility.Visible) return;
        var targets = preview.Where(row => row.HasJobs && (one == null || row == one)).ToList();
        if (targets.Count == 0) return;
        int selected = targets.Sum(r => r.Jobs.Count);
        int skipped = preview.Count(r => r.Problem);
        int unselected = preview.Count(r => r.HasJobs) - targets.Count;
        preview = null;
        busy = true;
        Show("正在清理并复查…", "正在处理 " + targets.Count + " 台打印机的 " + selected + " 条记录。", "请稍候。");
        try {
            var results = await printers.Clean(targets);
            busy = false;
            bool issues = results.Any(r => r.Problem);
            string message = issues ? "请查看各台打印机的结果，稍后刷新队列。" : "原文件仍保留。";
            if (unselected > 0) message += " 还有 " + unselected + " 台未选，刷新可继续清理。";
            if (skipped > 0) message += " 已跳过 " + skipped + " 台无法读取的打印机。";
            Show(issues ? "部分记录仍需检查" : "所选记录已清理",
                "已核实 " + results.Sum(r => r.Verified) + " / " + selected + " 条记录已离开队列。", message, results);
        }
        catch (Exception ex) {
            busy = false;
            Show("无法核实清理结果", "请刷新队列确认。", ex.Message);
        }
        dismiss.Focus();
    }
    [STAThread]
    static void Main()
    {
        bool first;
        using (var mutex = new Mutex(true, @"Local\PrintQueueCleaner_CurrentUser", out first)) {
            if (!first) {
                MessageBox.Show("清理窗口已打开，请在任务栏切换到该窗口。", "清理打印队列");
                return;
            }
            new Application().Run(new App(new Printers()).Window);
        }
    }
}
