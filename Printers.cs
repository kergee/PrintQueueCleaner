using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

// 选择只属于本次预览，和打印机返回的作业信息分开。
internal sealed class JobLine
{
    internal Job Record;
    internal bool Force;
    public bool Selectable { get; set; }
    public bool Selected { get; set; }
    public string Title { get { return Record.Title; } }
    public string Detail { get { return Force ? Record.ForceDetail : Record.Detail; } }
}

internal sealed class PrinterRow
{
    public string Name { get; private set; }
    public List<Job> Jobs { get; private set; }
    public List<JobLine> Lines { get; private set; }
    public string Status { get; private set; }
    public string Detail { get; private set; }
    public bool Problem { get; private set; }
    public bool CanClearOne { get; set; }
    public bool HasJobs { get { return Jobs.Count != 0; } }
    internal int Verified;
    internal int FaultCount;
    internal readonly bool Force;

    internal PrinterRow(string name, List<Job> jobs, bool force = false, bool review = false)
    {
        Name = name;
        Jobs = jobs;
        Force = force;
        Lines = jobs.Select(j => new JobLine { Record = j, Force = force, Selectable = force && !review }).ToList();
        Status = force ? (HasJobs ? jobs.Count + (review ? " 条已选" : " 条异常") : "无异常任务")
            : (HasJobs ? jobs.Count + " 条可清理" : "无需清理");
    }
    internal static PrinterRow Scan(string name, IQueue queue, bool force)
    {
        var jobs = queue.Read().OrderByDescending(j => j.Submitted).ToList();
        var faults = jobs.Where(j => j.CanForce()).ToList();
        var row = new PrinterRow(name, force ? faults : jobs.Where(j => j.IsSafe(true)).ToList(), force);
        row.FaultCount = faults.Count;
        if (!force && !row.HasJobs && faults.Count > 0)
            row.Status = faults.Count + " 条异常 · 可强制取消";
        return row;
    }
    internal static PrinterRow Failed(string name, string status, string detail)
    {
        return new PrinterRow(name, new List<Job>()) { Problem = true, Status = status, Detail = detail };
    }
    internal static PrinterRow Finished(string name, QueueResult result)
    {
        int verified = result.Total - result.Remaining - result.Unverified;
        bool issues = result.Total != verified;
        return new PrinterRow(name, new List<Job>()) {
            Problem = issues, Verified = verified,
            Status = !issues ? verified + " 条已离队" : result.Unverified != 0 ?
                (result.Total - verified) + " 条需检查" : result.Remaining + " 条仍在队列",
            Detail = issues ? result.Message : null
        };
    }
}

internal sealed class Printers
{
    readonly Func<string[]> enumerate;
    readonly Func<string, IQueue> open;
    readonly Action<int> wait;
    readonly int timeout;

    internal Printers() : this(PrinterQueue.Names, name => new PrinterQueue(name), Thread.Sleep, 5000) {}
    internal Printers(Func<string[]> names, Func<string, IQueue> factory, Action<int> pause, int readTimeout)
    {
        enumerate = names;
        open = factory;
        wait = pause;
        timeout = readTimeout;
    }
    async Task<PrinterRow> ScanOne(string name, bool force)
    {
        // 慢速或不可达的网络队列不能阻止用户处理其他打印机。超时的后台操作仅能读取。
        var read = Task.Run(() => {
            try {
                var queue = open(name);
                using (queue as IDisposable) return PrinterRow.Scan(name, queue, force);
            }
            catch (Exception e) { return PrinterRow.Failed(name, "无法读取", e.Message); }
        });
        if (await Task.WhenAny(read, Task.Delay(timeout)) != read)
            return PrinterRow.Failed(name, "读取超时", "请检查连接后刷新。");
        return await read;
    }
    internal async Task<List<PrinterRow>> Scan(bool force = false)
    {
        string[] names = await Task.Run(enumerate);
        var rows = await Task.WhenAll(names.Select(name => ScanOne(name, force)));
        var ordered = rows.OrderByDescending(x => x.HasJobs).ThenByDescending(x => x.FaultCount > 0 && !x.HasJobs)
            .ThenByDescending(x => x.Problem).ToList();
        if (!force && ordered.Count(x => x.HasJobs) > 1)
            foreach (var row in ordered) row.CanClearOne = row.HasJobs;
        return ordered;
    }
    PrinterRow RunOne(PrinterRow row, bool force)
    {
        try {
            if (row.Force != force || row.Jobs.Any(j => !String.Equals(j.Printer, row.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("打印机名称不匹配，请刷新后重试。");
            var queue = open(row.Name);
            using (queue as IDisposable)
                return PrinterRow.Finished(row.Name, Cleanup.Run(queue, row.Jobs, wait, force));
        }
        catch (Exception e) { return PrinterRow.Failed(row.Name, "未能核实", e.Message); }
    }
    internal async Task<List<PrinterRow>> Clean(List<PrinterRow> selected, bool force = false)
    {
        return (await Task.WhenAll(selected.Where(x => x.HasJobs)
            .Select(row => Task.Run(() => RunOne(row, force))))).ToList();
    }
}
