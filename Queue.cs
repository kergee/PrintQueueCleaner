using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;

internal sealed class Job
{
    internal const int Deleting = 0x4, Printed = 0x80, Complete = 0x1000, Retained = 0x2000;
    internal int Id, Status, Pages;
    internal string Printer, Owner, Machine, Document, DriverStatus;
    internal DateTime Submitted;
    static readonly string Account = WindowsIdentity.GetCurrent().Name;

    internal bool IsSafe(bool needRetention)
    {
        // 仅接受明确的结束状态。遇到活动标记、未知标记或驱动自定义状态就跳过。
        return (String.Equals(Owner, Environment.UserName, StringComparison.OrdinalIgnoreCase)
                || String.Equals(Owner, Account, StringComparison.OrdinalIgnoreCase))
            && Id > 0 && Submitted != DateTime.MinValue && String.IsNullOrWhiteSpace(DriverStatus)
            && (!needRetention || (Status & Retained) != 0)
            && (Status & (Complete | Printed | Deleting)) != 0
            && (Status & ~(Complete | Printed | Deleting | Retained)) == 0;
    }

    internal bool Same(Job other)
    {
        return String.Equals(Printer, other.Printer, StringComparison.OrdinalIgnoreCase)
            && Id == other.Id && Submitted == other.Submitted && Machine == other.Machine
            && Owner == other.Owner && Document == other.Document;
    }

    public string Title { get { return String.IsNullOrWhiteSpace(Document) ? "未命名文档" : Document; } }
    public string Detail
    {
        get {
            string state = (Status & Deleting) != 0 ? "正在删除，仍保留" :
                (Status & Printed) != 0 ? "已打印，仍保留" : "已发送，仍保留";
            return String.Format("#{0}    {1:MM-dd HH:mm}    {2}{3}", Id, Submitted.ToLocalTime(),
                Pages > 0 ? Pages + " 页    " : "", state);
        }
    }
}

internal interface IQueue
{
    List<Job> Read();
    void Control(int id, int command);
}

internal sealed class PrinterQueue : IQueue, IDisposable
{
    internal readonly string Name;
    IntPtr handle;

    [StructLayout(LayoutKind.Sequential)]
    struct PrinterInfo4
    {
        public IntPtr Printer, Server;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PrinterOptions
    {
        public int Size, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Info1
    {
        public int Id;
        public IntPtr Printer, Machine, Owner, Document, DataType, StatusText;
        public int Status, Priority, Position, Pages, Printed;
        public ushort Year, Month, Weekday, Day, Hour, Minute, Second, Millis;
    }

    [DllImport("winspool.drv", ExactSpelling=true, SetLastError=true)]
    static extern bool EnumPrintersW(int flags, IntPtr name, int level, IntPtr buffer,
                                     int size, out int needed, out int returned);
    [DllImport("winspool.drv", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr settings);
    [DllImport("winspool.drv", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    static extern bool OpenPrinter2W(string name, out IntPtr handle, IntPtr settings, ref PrinterOptions options);
    [DllImport("winspool.drv", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool EnumJobs(IntPtr printer, int first, int count, int level, IntPtr buffer,
                                int size, out int needed, out int returned);
    [DllImport("winspool.drv", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool SetJob(IntPtr printer, int id, int level, IntPtr data, int command);
    [DllImport("winspool.drv")]
    static extern bool ClosePrinter(IntPtr printer);

    internal static string[] Names()
    {
        // Level 4 只枚举已安装的打印机与当前用户已连接的共享队列。
        const int Local = 2, Connections = 4;
        int size = 4096;
        for (int attempt = 0; attempt < 4; attempt++) {
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try {
                int count, needed;
                if (!EnumPrintersW(Local | Connections, IntPtr.Zero, 4, buffer, size, out needed, out count)) {
                    int error = Marshal.GetLastWin32Error();
                    if (error != 122 || needed <= size) throw new Win32Exception(error);
                    size = needed;
                    continue;
                }
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int stride = Marshal.SizeOf(typeof(PrinterInfo4));
                for (int i = 0; i < count; i++) {
                    var info = (PrinterInfo4)Marshal.PtrToStructure(IntPtr.Add(buffer, i * stride), typeof(PrinterInfo4));
                    string name = Marshal.PtrToStringUni(info.Printer);
                    if (!String.IsNullOrWhiteSpace(name)) names.Add(name);
                }
                return names.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new InvalidOperationException("打印机列表发生变化，请刷新后重试。");
    }

    public PrinterQueue(string name)
    {
        if (String.IsNullOrWhiteSpace(name)) throw new ArgumentException("请选择打印机。", "name");
        Name = name;
        if (Name.StartsWith(@"\\", StringComparison.Ordinal)) {
            // 共享队列必须从打印服务器复核，不使用可能过期的客户端缓存。
            const int PrinterOptionNoCache = 1;
            var options = new PrinterOptions { Size = Marshal.SizeOf(typeof(PrinterOptions)), Flags = PrinterOptionNoCache };
            if (!OpenPrinter2W(Name, out handle, IntPtr.Zero, ref options))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        else if (!OpenPrinter(Name, out handle, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public void Dispose()
    {
        if (handle != IntPtr.Zero) ClosePrinter(handle);
        handle = IntPtr.Zero;
    }
    public List<Job> Read()
    {
        int size = 8192;
        for (int attempt = 0; attempt < 4; attempt++) {
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try {
                int count, needed;
                if (!EnumJobs(handle, 0, -1, 1, buffer, size, out needed, out count)) {
                    int error = Marshal.GetLastWin32Error();
                    if (error != 122 || needed <= size) throw new Win32Exception(error);
                    size = needed;
                    continue;
                }
                var jobs = new List<Job>();
                int stride = Marshal.SizeOf(typeof(Info1));
                for (int i = 0; i < count; i++) {
                    var j = (Info1)Marshal.PtrToStructure(IntPtr.Add(buffer, i * stride), typeof(Info1));
                    DateTime utc;
                    try { utc = new DateTime(j.Year, j.Month, j.Day, j.Hour, j.Minute, j.Second, j.Millis, DateTimeKind.Utc); }
                    catch (ArgumentOutOfRangeException) { utc = DateTime.MinValue; }
                    jobs.Add(new Job {
                        Printer = Name, Id = j.Id, Owner = Marshal.PtrToStringUni(j.Owner), Status = j.Status,
                        Document = Marshal.PtrToStringUni(j.Document), Machine = Marshal.PtrToStringUni(j.Machine),
                        DriverStatus = Marshal.PtrToStringUni(j.StatusText), Submitted = utc, Pages = j.Pages
                    });
                }
                return jobs;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new InvalidOperationException("队列变化较快，请刷新后重试。");
    }
    public void Control(int id, int command)
    {
        if (!SetJob(handle, id, 0, IntPtr.Zero, command))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}

internal sealed class QueueResult
{
    internal int Total, Remaining;
    internal string Message;
}

internal static class Cleanup
{
    const int Release = 9, Delete = 5;

    internal static List<Job> Preview(IQueue queue)
    {
        return queue.Read().Where(j => j.IsSafe(true)).OrderByDescending(j => j.Submitted).ToList();
    }

    internal static QueueResult Run(IQueue queue, List<Job> targets, Action<int> wait)
    {
        var printer = queue as PrinterQueue;
        if (printer != null && targets.Any(j => !String.Equals(j.Printer, printer.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("任务与选中的打印机不匹配，请刷新后重试。");
        var pending = new List<Job>();
        var errors = new Dictionary<int, string>();
        foreach (var original in targets) {
            if (!original.IsSafe(true)) continue;
            Job live = queue.Read().FirstOrDefault(original.Same);
            if (live == null || !live.IsSafe(true)) continue;
            pending.Add(original);
            try { queue.Control(live.Id, Release); }
            catch (Win32Exception ex) { errors[live.Id] = ex.Message; }
        }
        if (pending.Count > 0) wait(500);
        foreach (var original in pending) {
            // 解除保留后作业可能已自行消失。同编号的新作业绝不能被删除。
            Job live = queue.Read().FirstOrDefault(original.Same);
            if (live == null || !live.IsSafe(false)) continue;
            try { queue.Control(live.Id, Delete); errors.Remove(live.Id); }
            catch (Win32Exception ex) { errors[live.Id] = ex.Message; }
        }
        for (int i = 0; ; i++) {
            var now = queue.Read();
            var left = targets.Where(t => now.Any(t.Same)).ToList();
            if (left.Count == 0)
                return new QueueResult {
                    Total = targets.Count, Remaining = 0,
                    Message = String.Format("已核实，{0} 条记录均已离开队列。", targets.Count)
                };
            // 某些驱动在删除后才进入 Deleting + Retained。对此状态只补一次解除保留。
            if (i == 1) {
                foreach (var original in left.Where(x => pending.Contains(x))) {
                    var live = queue.Read().FirstOrDefault(original.Same);
                    if (live == null || !live.IsSafe(true) || (live.Status & Job.Deleting) == 0) continue;
                    try { queue.Control(live.Id, Release); errors.Remove(live.Id); }
                    catch (Win32Exception ex) { errors[live.Id] = ex.Message; }
                }
                continue;
            }
            if (i >= 10 || !left.Any(x => pending.Contains(x))) {
                string ids = String.Join("、", left.Select(x => "#" + x.Id));
                string error = left.Where(x => errors.ContainsKey(x.Id)).Select(x => errors[x.Id]).FirstOrDefault();
                return new QueueResult {
                    Total = targets.Count, Remaining = left.Count,
                    Message = "仍在队列中  " + ids + "\n" + (error ?? "状态有变化或尚未移除，请稍后刷新。")
                };
            }
            wait(400);
        }
    }
}
