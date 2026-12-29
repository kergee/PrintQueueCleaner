using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed class Checks : IQueue
{
    internal List<Job> jobs = new List<Job>();
    internal List<int> calls = new List<int>();
    internal Action<int> after;
    internal bool unavailable;

    public List<Job> Read()
    {
        if (unavailable) throw new Win32Exception(5);
        return jobs.ToList();
    }
    public void Control(int id, int command)
    {
        if (id != 7) throw new Exception("Unexpected job");
        calls.Add(command);
        after(command);
    }
    static Job Example(int status = 0x3000)
    {
        return new Job { Printer = "Office A", Owner = Environment.UserName, Id = 7, Status = status, Pages = 3,
            Document = "会议议程.docx", Submitted = new DateTime(2026, 3, 18, 9, 30, 0, DateTimeKind.Local).ToUniversalTime() };
    }
    static void Verify(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
    string Simulate(Action<int> change)
    {
        jobs.Clear();
        calls.Clear();
        jobs.Add(Example());
        var targets = Cleanup.Preview(this);
        after = change;
        return Cleanup.Run(this, targets, ms => {}).Message;
    }
    void Test()
    {
        foreach (int status in new [] { 0, 1, 8, 16, 0x1000, 0x2000, 0x3008, 0x3010,
                                      0x3800, 0x7000, 0x3002, 0x3001, 0x2004 | 16 })
            if (Example(status).IsSafe(true)) throw new Exception("Unsafe flags");
        var other = Example();
        other.Owner = "other-account";
        Verify(!other.IsSafe(true) && Example().IsSafe(true) && Example(0x2080).IsSafe(true)
                && Example(0x2004).IsSafe(true), "owner and status filters");
        Verify(Example(0x2004).IsSafe(true) && !Example(0x2006).IsSafe(true)
                && !Example(0x2005).IsSafe(true) && !Example(0x2014).IsSafe(true),
                "skip retained deletion during error, pause or printing");
        var driver = Example();
        driver.DriverStatus = "busy";
        Verify(!driver.IsSafe(true), "skip unrecognized driver state");
        Verify(!Cleanup.Preview(this).Any(), "empty queue");
        string result = Simulate(cmd => jobs.Clear());
        Verify(result.StartsWith("已核实") && calls.SequenceEqual(new [] {9}), "release only");
        result = Simulate(cmd => { if (cmd == 9) jobs[0] = Example(0x1000); else jobs.Clear(); });
        Verify(result.StartsWith("已核实") && calls.SequenceEqual(new [] {9,5}), "release then delete");
        result = Simulate(cmd => {
            if (cmd == 5) jobs[0] = Example(0x2004);
            else if (jobs[0].Status == 0x2004) jobs.Clear();
        });
        Verify(result.StartsWith("已核实") && calls.SequenceEqual(new [] {9,5,9}), "retained after delete");
        result = Simulate(cmd => { jobs[0] = Example(); jobs[0].Submitted = jobs[0].Submitted.AddMilliseconds(1); });
        Verify(calls.SequenceEqual(new [] {9}) && jobs.Count == 1, "reused ID after release");
        result = Simulate(cmd => { jobs[0] = Example(0x3010); });
        Verify(result.Contains("#7") && calls.SequenceEqual(new [] {9}), "became active");
        result = Simulate(cmd => { throw new Win32Exception(5); });
        Verify(result.Contains("#7") && !result.StartsWith("已核实"), "access denied remains visible");
        result = Simulate(cmd => { jobs.Clear(); throw new Win32Exception(87); });
        Verify(result.StartsWith("已核实") && calls.SequenceEqual(new [] {9}), "job already gone");
        var snapshot = new List<Job> { Example() };
        jobs.Add(Example());
        jobs[0].Document = "new.doc";
        jobs.Add(Example());
        jobs[1].Id++;
        calls.Clear();
        Cleanup.Run(this, snapshot, ms => {});
        Verify(calls.Count == 0 && jobs.Count == 2, "new submissions and changed document");
        bool failed = false;
        try { Simulate(cmd => unavailable = true); }
        catch (Win32Exception) { failed = true; }
        Verify(failed, "failed recheck never counted as success");
    }
    static List<T> Controls<T>(DependencyObject parent) where T : DependencyObject
    {
        var result = new List<T>();
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T) result.Add((T)child);
            else result.AddRange(Controls<T>(child));
        }
        return result;
    }
    static void Capture(Border root, string dir, string name)
    {
        root.Measure(new Size(592, Double.PositiveInfinity));
        root.Arrange(new Rect(0, 0, 592, root.DesiredSize.Height));
        root.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(2 * root.ActualWidth),
            (int)Math.Ceiling(2 * root.ActualHeight), 192, 192, PixelFormats.Pbgra32);
        image.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using (var output = File.Create(Path.Combine(dir, name + ".png"))) png.Save(output);
    }
    static void Click(Button button, Button refresh)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        DateTime deadline = DateTime.UtcNow.AddSeconds(4);
        while (!refresh.IsEnabled) {
            if (DateTime.UtcNow >= deadline) throw new Exception("UI timed out");
            button.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => {}));
            System.Threading.Thread.Sleep(5);
        }
    }
    static Checks SampleQueue(string name)
    {
        var q = new Checks();
        var j = Example();
        j.Printer = name;
        q.jobs.Add(j);
        q.after = cmd => q.jobs.RemoveAll(x => x.Id == 7);
        return q;
    }
    static void Layout(string dir)
    {
        const string a = "一楼前台打印机", b = "二楼会议室打印机";
        var one = SampleQueue(a);
        var two = SampleQueue(b);
        Verify(!one.jobs[0].Same(two.jobs[0]), "identical job IDs are scoped to printer");
        two.jobs[0].Document = "培训签到表.pdf";
        two.jobs[0].Status = 0x2004;
        two.jobs[0].Pages = 1;
        var active = Example(0x3010);
        active.Printer = b;
        active.Id = 8;
        two.jobs.Add(active);
        var devices = new Dictionary<string, Checks> {
            {"Microsoft Print to PDF", new Checks()}, {a, one}, {b, two},
            {"测试共享打印机", new Checks { unavailable = true }}
        };
        var source = new Printers(() => devices.Keys.ToArray(), name => devices[name], ms => {}, 2000);
        var rows = source.Scan().GetAwaiter().GetResult();
        Verify(rows.Count == 4 && rows[0].Name == a && rows[1].Name == b && rows[2].Problem
               && rows.Sum(x => x.Jobs.Count) == 2, "independent scans, errors and active job");
        var app = new App(source);
        var window = app.Window;
        var clear = (Button)window.FindName("Clear");
        var refresh = (Button)window.FindName("Refresh");
        var heading = (TextBlock)window.FindName("Heading");
        var content = (FrameworkElement)window.Content;
        window.Content = null;
        var root = new Border { Child = content, Background = window.Background, Resources = window.Resources };
        TextBlock.SetFontFamily(root, window.FontFamily);
        TextBlock.SetFontSize(root, window.FontSize);
        TextBlock.SetForeground(root, window.Foreground);
        app.ShowPreview(rows);
        Capture(root, dir, "preview");
        var single = Controls<Button>(root).Where(x => Object.Equals(x.Tag, "One") && x.Visibility == Visibility.Visible).ToList();
        Verify(single.Count == 2 && clear.Content.ToString() == "全部清理（2 条）", "two individual buttons and clear all");
        System.Threading.SynchronizationContext.SetSynchronizationContext(
            new System.Windows.Threading.DispatcherSynchronizationContext(root.Dispatcher));
        Click(single.First(x => ((PrinterRow)x.DataContext).Name == a), refresh);
        Verify(one.calls.SequenceEqual(new [] {9}) && two.calls.Count == 0 && two.jobs.Count == 2
            && heading.Text == "所选记录已清理", "single button targets only selected queue");
        Capture(root, dir, "result");
        Click(refresh, refresh);
        Capture(root, dir, "one");
        Verify(clear.Content.ToString() == "清理 1 条" && clear.Visibility == Visibility.Visible,
            "refresh shows remaining queue");
        devices[a] = one = SampleQueue(a);
        Click(refresh, refresh);
        var later = Example();
        later.Printer = a;
        later.Id = 9;
        one.jobs.Add(later);
        Click(clear, refresh);
        Verify(heading.Text == "所选记录已清理" && one.calls.SequenceEqual(new [] {9}) &&
            two.calls.SequenceEqual(new [] {9}) && one.jobs.Single() == later && two.jobs.Single() == active,
            "all button preserves later and active jobs");
        one.jobs.Clear();
        devices.Remove("测试共享打印机");
        Click(refresh, refresh);
        Verify(clear.Visibility == Visibility.Collapsed && heading.Text == "没有需要清理的记录", "empty disables action");
        Capture(root, dir, "empty");
        devices["新安装的打印机"] = SampleQueue("新安装的打印机");
        Click(refresh, refresh);
        Verify(clear.Content.ToString() == "清理 1 条" && clear.Visibility == Visibility.Visible, "new printer discovered");
        devices["新安装的打印机"].unavailable = true;
        Click(clear, refresh);
        Verify(heading.Text.Contains("仍需检查"), "failed recheck reported in UI");
        devices.Clear();
        Click(refresh, refresh);
        Verify(heading.Text == "未发现打印机" && clear.Visibility == Visibility.Collapsed, "no printers installed");
        ForceLayout(window, root, dir, devices);
        System.Threading.SynchronizationContext.SetSynchronizationContext(null);
        var sourceSlow = new Printers(() => new [] {"slow", "ok"}, name => {
            if (name == "slow") System.Threading.Thread.Sleep(500);
            return SampleQueue(name);
        }, ms => {}, 120);
        var slowRows = sourceSlow.Scan().GetAwaiter().GetResult();
        Verify(slowRows[0].HasJobs && slowRows[1].Problem && slowRows[1].Status == "读取超时", "offline timeout isolated");
    }
    static void Toggle(CheckBox pick)
    {
        typeof(CheckBox).GetMethod("OnClick", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic).Invoke(pick, null);
    }
    static void ForceLayout(Window window, Border root, string dir, Dictionary<string, Checks> devices)
    {
        var force = (Button)window.FindName("Force");
        var normal = (Button)window.FindName("Normal");
        var clear = (Button)window.FindName("Clear");
        var refresh = (Button)window.FindName("Refresh");
        var back = (Button)window.FindName("Back");
        var confirm = (Button)window.FindName("ConfirmForce");
        var heading = (TextBlock)window.FindName("Heading");
        var hp = SampleQueue("HP · 办公室");
        var canon = SampleQueue("佳能 · 会议室");
        var h = hp.jobs[0];
        var c = canon.jobs[0];
        h.Status = 0x2005;
        c.Status = 0x2016;
        c.Document = "培训签到表.pdf";
        c.Pages = 1;
        canon.after = cmd => { if (cmd == 9) c.Status = 0x16; else canon.jobs.Remove(c); };
        var active = Example(0x10);
        active.Id = 12;
        active.Printer = h.Printer;
        hp.jobs.Add(active);
        devices.Add(h.Printer, hp);
        devices.Add(c.Printer, canon);
        Click(normal, refresh);
        Verify(heading.Text.Contains("2 条异常") && clear.Visibility != Visibility.Visible, "ordinary view flags both faults without offering bulk clean");
        Click(force, refresh);
        Capture(root, dir, "force-empty-selection");
        var picks = Controls<CheckBox>(root);
        Verify(picks.Count == 2 && picks.All(x => x.IsChecked == false) && !clear.IsEnabled &&
            confirm.Visibility != Visibility.Visible, "force defaults to no selection and excludes healthy printer work");
        Toggle(picks[0]);
        Verify(clear.IsEnabled && clear.Content.ToString().Contains("1 条"), "select one fault");
        Click(refresh, refresh);
        Capture(root, dir, "force-reset");
        picks = Controls<CheckBox>(root);
        Verify(picks.All(x => x.IsChecked == false) && !clear.IsEnabled, "refresh resets selections");
        Toggle(picks[0]);
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, clear));
        Capture(root, dir, "force-one");
        Verify(confirm.Visibility == Visibility.Visible && heading.Text.Contains("1 条") &&
            !refresh.IsEnabled && !normal.IsEnabled && hp.calls.Count == 0 && canon.calls.Count == 0,
            "review does not cancel any job");
        Click(back, refresh);
        Capture(root, dir, "force-back");
        picks = Controls<CheckBox>(root);
        Verify(picks[0].IsChecked == true && picks[1].IsChecked == false && hp.calls.Count == 0 &&
            canon.calls.Count == 0, "back preserves checked items without sending a command");
        Toggle(picks[1]);
        Capture(root, dir, "force");
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, clear));
        Capture(root, dir, "force-confirm");
        Verify(heading.Text.Contains("2 条") && hp.calls.Count + canon.calls.Count == 0,
            "both historical printer states require explicit confirmation");
        var later = Example(0x2005);
        later.Printer = h.Printer;
        later.Id = 9;
        hp.jobs.Add(later);
        Click(confirm, refresh);
        Capture(root, dir, "force-result");
        Verify(hp.calls.SequenceEqual(new [] {9}) && canon.calls.SequenceEqual(new [] {9,5}) &&
            hp.jobs.SequenceEqual(new [] {active, later}) && !canon.jobs.Any() && heading.Text.Contains("已离开队列"),
            "UI confirmed HP and Canon only, preserved healthy and later tasks");
        Click(force, refresh);
        Capture(root, dir, "force-later");
        Verify(!clear.IsEnabled && Controls<CheckBox>(root).Single().IsChecked == false,
            "new fault visible and unchecked after rescan");
        var extra = Example(0x20);
        extra.Id = 7;
        extra.Printer = h.Printer;
        hp.jobs.Add(extra);
        Click(refresh, refresh);
        Capture(root, dir, "force-multiple");
        var selected = Controls<CheckBox>(root).Single(x => ((JobLine)x.DataContext).Record.Id == 7);
        Toggle(selected);
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, clear));
        Click(confirm, refresh);
        Verify(hp.calls.SequenceEqual(new [] {9, 5}) && hp.jobs.SequenceEqual(new [] {active, later}) &&
            heading.Text.Contains("已离开队列"), "UI keeps the unchecked fault on the same printer");
    }
    [STAThread]
    static int Main(string[] args)
    {
        try {
            new Checks().Test();
            ForceChecks.Run();
            Layout(args[0]);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
