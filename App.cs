using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

[assembly: AssemblyVersion("1.1.1.0")]
[assembly: AssemblyFileVersion("1.1.1.0")]
[assembly: AssemblyProduct("PrintQueueCleaner")]
[assembly: AssemblyTitle("清理打印队列")]

internal class App
{
    internal readonly Window Window;
    readonly Printers printers;
    readonly Button refresh, clear, dismiss, normal, force, back, confirm;
    readonly TextBlock heading, summary, note;
    readonly ItemsControl queues;
    readonly ScrollViewer scroll;
    readonly Border card;
    List<PrinterRow> preview, review;
    bool busy, reading, forceMode;

    internal App(Printers source)
    {
        printers = source;
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml"))
            Window = (Window)XamlReader.Load(stream);
        refresh = (Button)Window.FindName("Refresh");
        clear = (Button)Window.FindName("Clear");
        dismiss = (Button)Window.FindName("Dismiss");
        normal = (Button)Window.FindName("Normal");
        force = (Button)Window.FindName("Force");
        back = (Button)Window.FindName("Back");
        confirm = (Button)Window.FindName("ConfirmForce");
        heading = (TextBlock)Window.FindName("Heading");
        summary = (TextBlock)Window.FindName("Summary");
        note = (TextBlock)Window.FindName("Note");
        queues = (ItemsControl)Window.FindName("Queues");
        scroll = (ScrollViewer)Window.FindName("Scroll");
        card = (Border)Window.FindName("Card");
        scroll.MaxHeight = Math.Max(100, Math.Min(360, SystemParameters.WorkArea.Height - 355));
        Window.Loaded += delegate { Read(false); };
        refresh.Click += delegate { Read(forceMode); };
        normal.Click += delegate { Read(false); };
        force.Click += delegate { Read(true); };
        dismiss.Click += delegate { Window.Close(); };
        clear.Click += delegate { if (forceMode) ReviewSelection(); else Clean(null); };
        back.Click += delegate {
            if (review == null || busy) return;
            review = null;
            ShowPreview(preview);
        };
        confirm.Click += delegate { if (forceMode && review != null) Clean(null); };
        queues.AddHandler(Button.ClickEvent, new RoutedEventHandler((sender, e) => {
            var pick = e.OriginalSource as CheckBox;
            if (pick != null && Object.Equals(pick.Tag, "Pick")) {
                UpdateCount();
                return;
            }
            var button = e.OriginalSource as Button;
            if (forceMode || button == null || !Object.Equals(button.Tag, "One")) return;
            var row = button.DataContext as PrinterRow;
            if (row != null && row.CanClearOne) Clean(row);
        }));
        Window.Closing += delegate(object sender, CancelEventArgs e) { e.Cancel = busy; };
    }

    static void StyleButton(Button button, bool selected, bool warning)
    {
        var fill = new SolidColorBrush(warning ? Color.FromRgb(166, 58, 24) : Color.FromRgb(8, 103, 185));
        button.Background = selected ? fill : Brushes.White;
        button.BorderBrush = selected ? fill : new SolidColorBrush(Color.FromRgb(195, 208, 220));
        button.Foreground = selected ? Brushes.White : fill;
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
        clear.IsEnabled = true;
        dismiss.Content = "关闭";
        dismiss.IsEnabled = !busy;
        normal.IsEnabled = force.IsEnabled = refresh.IsEnabled = !busy && !reading && review == null;
        refresh.Visibility = review == null ? Visibility.Visible : Visibility.Collapsed;
        back.Visibility = confirm.Visibility = review != null ? Visibility.Visible : Visibility.Collapsed;
        StyleButton(normal, !forceMode, false);
        StyleButton(force, forceMode, true);
        StyleButton(clear, true, forceMode);
    }

    internal void ShowPreview(List<PrinterRow> rows)
    {
        preview = rows;
        int total = rows.Sum(row => row.Jobs.Count);
        int affected = rows.Count(row => row.HasJobs);
        int failed = rows.Count(row => row.Problem);
        int faults = rows.Sum(row => row.FaultCount);
        force.Content = faults > 0 ? "强制取消（" + faults + "）" : "强制取消";
        string subtitle = "已检查 " + (rows.Count - failed) + " 台打印机";
        if (affected > 0) subtitle += "，其中 " + affected + (forceMode ? " 台有异常任务" : " 台有保留记录");
        if (failed > 0) subtitle += "，另有 " + failed + " 台未能检查";
        if (rows.Count == 0)
            Show("未发现打印机", "当前没有已安装或已连接的打印队列。", "添加打印机后，请点击刷新。");
        else if (failed == rows.Count)
            Show("无法读取打印队列", subtitle, "请检查连接和访问权限后刷新。", rows);
        else if (forceMode) {
            if (total == 0) {
                Show("未发现可强制取消的任务", subtitle, "只显示你处于异常或删除状态的任务。正常排队和打印的任务不会列出。", rows);
                return;
            }
            Show("选择要取消的异常任务", subtitle, "只勾选确定要放弃的任务。若打印机仍在出纸，请在设备面板上取消。", rows);
            clear.Visibility = Visibility.Visible;
            UpdateCount();
        }
        else if (total == 0 && faults > 0)
            Show("发现 " + faults + " 条异常任务", subtitle, "普通清理会跳过这些任务。若已尝试取消仍未消失，请点上方“强制取消”。", rows);
        else if (total == 0)
            Show(failed == 0 ? "没有需要清理的记录" : "已检查的队列无需清理", subtitle,
                 failed > 0 ? "请检查连接和访问权限后刷新。" : "只检查你的保留记录，跳过排队中和正在打印的任务。", rows);
        else {
            Show("可清理 " + total + " 条保留记录", subtitle, faults > 0 ?
                "普通清理只处理下方列出的保留记录。取消失败的任务可在“强制取消”中查看。" :
                "只移除列出的保留记录，不删除原文件。已发送的内容仍可能打印。", rows);
            clear.Content = affected > 1 ? "全部清理（" + total + " 条）" : "清理 " + total + " 条";
            clear.Visibility = Visibility.Visible;
            dismiss.Content = "取消";
        }
    }
    void UpdateCount()
    {
        if (!forceMode || preview == null || review != null) return;
        int n = preview.Sum(row => row.Lines.Count(line => line.Selected));
        clear.Content = "核对所选（" + n + " 条）";
        clear.IsEnabled = n > 0;
    }
    void ReviewSelection()
    {
        if (busy || reading || preview == null || review != null || !forceMode) return;
        var chosen = preview.Where(r => r.Force && r.HasJobs).Select(r => new PrinterRow(r.Name,
            r.Lines.Where(line => line.Selected).Select(line => line.Record).ToList(), true, true))
            .Where(r => r.HasJobs).ToList();
        if (chosen.Count == 0) return;
        review = chosen;
        Show("确认强制取消 " + chosen.Sum(r => r.Jobs.Count) + " 条任务？",
            "请核对下方的打印机、文档名和提交时间。",
            "取消后无法撤销，需要打印时请重新提交。已发送到打印机的内容仍可能继续打印。", chosen);
        back.Focus();
    }
    async void Read(bool useForce)
    {
        if (busy || reading || review != null) return;
        reading = true;
        forceMode = useForce;
        preview = null;
        force.Content = "强制取消";
        Show("正在读取打印队列…", "正在查找已安装和已连接的打印机。", "只检查当前用户的打印任务。");
        try {
            var rows = await printers.Scan(useForce);
            reading = false;
            ShowPreview(rows);
        }
        catch (Exception ex) {
            reading = false;
            Show("无法读取打印机列表", "请检查打印服务后刷新。", ex.Message);
        }
    }
    async void Clean(PrinterRow one)
    {
        if (busy || reading || preview == null) return;
        if (forceMode && (one != null || review == null || confirm.Visibility != Visibility.Visible)) return;
        if (!forceMode && clear.Visibility != Visibility.Visible) return;
        var targets = forceMode ? review : preview.Where(row => row.HasJobs && (one == null || row == one)).ToList();
        if (targets.Count == 0) return;
        int selected = targets.Sum(r => r.Jobs.Count);
        int skipped = preview.Count(r => r.Problem);
        int unselected = preview.Sum(r => r.Jobs.Count) - selected;
        preview = review = null;
        busy = true;
        force.Content = "强制取消";
        Show(forceMode ? "正在取消并复查…" : "正在清理并复查…",
            "正在处理 " + targets.Count + " 台打印机的 " + selected + " 条任务。", "请稍候。");
        try {
            var results = await printers.Clean(targets, forceMode);
            busy = false;
            bool issues = results.Any(r => r.Problem);
            string message = issues ? "请查看复查结果，稍后刷新队列。" : "原文件仍保留。";
            if (unselected > 0) message += " 另有 " + unselected + " 条未选。";
            if (skipped > 0) message += " 已跳过 " + skipped + " 台无法读取的打印机。";
            Show(issues ? "部分记录仍需检查" : (forceMode ? "所选任务已离开队列" : "所选记录已清理"),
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
