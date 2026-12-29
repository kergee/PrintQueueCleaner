using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;

internal sealed class Job
{
    internal const int Deleting = 0x4, Printed = 0x80, Complete = 0x1000, Retained = 0x2000;
    const int Paused = 0x1, Error = 0x2, Spooling = 0x8, Printing = 0x10,
              Offline = 0x20, PaperOut = 0x40, Blocked = 0x200, Intervention = 0x400;
    const int FaultOrDeleting = Paused | Error | Deleting | Offline | PaperOut | Blocked | Intervention;
    internal int Id, Status, Pages;
    internal string Printer, Owner, Machine, Document, DriverStatus;
    internal DateTime Submitted;
    static readonly string Account = WindowsIdentity.GetCurrent().Name;

    bool IsMine()
    {
        return Id > 0 && Submitted != DateTime.MinValue && !String.IsNullOrWhiteSpace(Owner)
            && (String.Equals(Owner, Environment.UserName, StringComparison.OrdinalIgnoreCase)
                || String.Equals(Owner, Account, StringComparison.OrdinalIgnoreCase));
    }

    internal bool IsSafe(bool needRetention)
    {
        // 普通清理仍然只接受明确的结束状态。
        return IsMine() && String.IsNullOrWhiteSpace(DriverStatus)
            && (!needRetention || (Status & Retained) != 0)
            && (Status & (Complete | Printed | Deleting)) != 0
            && (Status & ~(Complete | Printed | Deleting | Retained)) == 0;
    }

    internal bool CanForce()
    {
        // 只有明确的异常或删除标志才允许用户选择。驱动文字本身不能触发取消。
        // Printing 可以和 Error、Deleting 同时存在。已删除、重启、渲染或未知标记均跳过。
        return IsMine() && !String.IsNullOrWhiteSpace(Printer)
            && (Status & FaultOrDeleting) != 0
            && (Status & ~(FaultOrDeleting | Printing | Spooling | Printed | Complete | Retained)) == 0;
    }

    internal bool DeletingRetained
    {
        get { return (Status & (Deleting | Retained)) == (Deleting | Retained); }
    }

    internal bool Same(Job other)
    {
        return SameSubmission(other) && Machine == other.Machine
            && Owner == other.Owner && Document == other.Document;
    }
    internal bool SameSubmission(Job other)
    {
        return String.Equals(Printer, other.Printer, StringComparison.OrdinalIgnoreCase)
            && Id == other.Id && Submitted == other.Submitted;
    }

    public string Title { get { return String.IsNullOrWhiteSpace(Document) ? "未命名文档" : Document; } }
    public string ForceDetail
    {
        get {
            var states = new List<string>();
            if ((Status & Error) != 0) states.Add("错误");
            if ((Status & Paused) != 0) states.Add("暂停");
            if ((Status & Offline) != 0) states.Add("脱机");
            if ((Status & PaperOut) != 0) states.Add("缺纸");
            if ((Status & Blocked) != 0) states.Add("阻塞");
            if ((Status & Intervention) != 0) states.Add("需人工处理");
            if ((Status & Deleting) != 0) states.Add("正在删除");
            if ((Status & Spooling) != 0) states.Add("缓冲中");
            if ((Status & Printing) != 0) states.Add("打印中");
            if ((Status & Printed) != 0) states.Add("已打印");
            if ((Status & Complete) != 0) states.Add("已发送");
            if ((Status & Retained) != 0) states.Add("保留");
            return String.Format("#{0}    {1:MM-dd HH:mm}    {2}{3}    0x{4:X4}", Id, Submitted.ToLocalTime(),
                Pages > 0 ? Pages + " 页    " : "", String.Join("、", states), Status);
        }
    }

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
    internal int Total, Remaining, Unverified;
    internal string Message;
}

internal static class Cleanup
{
    const int Release = 9, Delete = 5;

    internal static List<Job> Preview(IQueue queue, bool force = false)
    {
        return queue.Read().Where(j => force ? j.CanForce() : j.IsSafe(true))
            .OrderByDescending(j => j.Submitted).ToList();
    }

    static void Send(IQueue queue, Job live, int command, Dictionary<int, string> errors)
    {
        try {
            queue.Control(live.Id, command);
            errors.Remove(live.Id);
        }
        catch (Win32Exception ex) {
            string action = command == Release ? "解除保留" : "取消";
            errors[live.Id] = String.Format("#{0} {1}失败（{2}）  {3}", live.Id, action, ex.NativeErrorCode, ex.Message);
        }
    }

    static void DeleteAfterRelease(IQueue queue, List<Job> released, Action<int> wait, bool force,
                                   HashSet<Job> pending, Dictionary<int, string> errors)
    {
        if (released.Count == 0) return;
        wait(500);
        foreach (var original in released) {
            // 解除保留可能已经让作业离队；若同号任务换了、恢复正常或不再符合条件，就停止。
            Job live = queue.Read().FirstOrDefault(original.Same);
            if (live == null || !(force ? live.CanForce() : live.IsSafe(false))) {
                pending.Remove(original);
                if (live != null) errors[live.Id] = "状态已变化，未继续取消。";
                continue;
            }
            Send(queue, live, Delete, errors);
        }
    }

    internal static QueueResult Run(IQueue queue, List<Job> targets, Action<int> wait, bool force = false)
    {
        var printer = queue as PrinterQueue;
        if (printer != null && targets.Any(j => !String.Equals(j.Printer, printer.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("任务与选中的打印机不匹配，请刷新后重试。");
        var pending = new HashSet<Job>();
        var released = new List<Job>();
        var errors = new Dictionary<int, string>();
        foreach (var original in targets) {
            if (!(force ? original.CanForce() : original.IsSafe(true))) continue;
            Job live = queue.Read().FirstOrDefault(original.Same);
            if (live == null) continue;
            if (!(force ? live.CanForce() : live.IsSafe(true))) {
                errors[live.Id] = "状态已变化，已跳过。";
                continue;
            }
            pending.Add(original);
            // 故障作业若尚未进入“正在删除且保留”，先逐项请求删除。
            if (force && !live.DeletingRetained) {
                Send(queue, live, Delete, errors);
            } else {
                Send(queue, live, Release, errors);
                released.Add(original);
            }
        }
        DeleteAfterRelease(queue, released, wait, force, pending, errors);
        for (int i = 0; ; i++) {
            var now = queue.Read();
            var left = targets.Where(t => now.Any(t.Same)).ToList();
            // 同一提交的文档名、所有者等信息变了，不能把未找到完整匹配误报成已离队。
            var changed = targets.Where(t => !left.Contains(t) && now.Any(t.SameSubmission)).ToList();
            if (left.Count == 0 && changed.Count == 0)
                return new QueueResult {
                    Total = targets.Count, Remaining = 0,
                    Message = String.Format("已核实，{0} 条记录均已离开队列。", targets.Count)
                };
            // 部分驱动在删除后才进入 Deleting + Retained。只补一轮，取消被拒绝时不反复发命令。
            if (i == 1) {
                released.Clear();
                foreach (var original in left.Where(x => pending.Contains(x))) {
                    if (force && errors.ContainsKey(original.Id)) continue;
                    var live = queue.Read().FirstOrDefault(original.Same);
                    if (live == null || !live.DeletingRetained || !(force ? live.CanForce() : live.IsSafe(true))) continue;
                    Send(queue, live, Release, errors);
                    if (force && !errors.ContainsKey(live.Id)) released.Add(original);
                }
                if (force) DeleteAfterRelease(queue, released, wait, true, pending, errors);
                continue;
            }
            if (i >= 10 || !left.Any(x => pending.Contains(x))) {
                string ids = String.Join("、", left.Select(x => "#" + x.Id));
                string error = left.Where(x => errors.ContainsKey(x.Id)).Select(x => errors[x.Id]).FirstOrDefault();
                string hint = force ? "尚未取消，请检查打印机、驱动或权限后刷新。" : "状态有变化或尚未移除，请稍后刷新。";
                var details = new List<string>();
                if (left.Count != 0) details.Add("仍在队列中  " + ids + "\n" + (error ?? hint));
                if (changed.Count != 0) details.Add("作业信息已变化，无法核实是否离队  " +
                    String.Join("、", changed.Select(x => "#" + x.Id)));
                return new QueueResult {
                    Total = targets.Count, Remaining = left.Count, Unverified = changed.Count,
                    Message = String.Join("\n", details)
                };
            }
            wait(400);
        }
    }
}
