using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

// 每个条目是一台打印机的预览快照或复查结果。界面只把预览中的原始记录交给清理流程。
internal sealed class PrinterRow
{
    public string Name { get; private set; }
    public List<Job> Jobs { get; private set; }
    public string Status { get; private set; }
    public string Detail { get; private set; }
    public bool Problem { get; private set; }
    public bool CanClearOne { get; set; }
    public bool HasJobs { get { return Jobs.Count != 0; } }
    internal int Verified;

    internal PrinterRow(string name, List<Job> jobs)
    {
        Name = name;
        Jobs = jobs;
        Status = HasJobs ? jobs.Count + " 条可清理" : "无需清理";
    }
    internal static PrinterRow Failed(string name, string status, string detail)
    {
        return new PrinterRow(name, new List<Job>()) { Problem = true, Status = status, Detail = detail };
    }
    internal static PrinterRow Finished(string name, QueueResult result)
    {
        int verified = result.Total - result.Remaining;
        return new PrinterRow(name, new List<Job>()) {
            Problem = result.Remaining != 0, Verified = verified,
            Status = result.Remaining == 0 ? verified + " 条已移除" : result.Remaining + " 条仍在队列",
            Detail = result.Remaining == 0 ? null : result.Message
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
    async Task<PrinterRow> ScanOne(string name)
    {
        // 慢速或不可达的网络队列不能阻止用户处理其他打印机。超时的后台操作仅能读取。
        var read = Task.Run(() => {
            try {
                var queue = open(name);
                using (queue as IDisposable) return new PrinterRow(name, Cleanup.Preview(queue));
            }
            catch (Exception e) { return PrinterRow.Failed(name, "无法读取", e.Message); }
        });
        if (await Task.WhenAny(read, Task.Delay(timeout)) != read)
            return PrinterRow.Failed(name, "读取超时", "请检查连接后刷新。");
        return await read;
    }
    internal async Task<List<PrinterRow>> Scan()
    {
        string[] names = await Task.Run(enumerate);
        var rows = await Task.WhenAll(names.Select(ScanOne));
        var ordered = rows.OrderByDescending(x => x.HasJobs).ThenByDescending(x => x.Problem).ToList();
        if (ordered.Count(x => x.HasJobs) > 1)
            foreach (var row in ordered) row.CanClearOne = row.HasJobs;
        return ordered;
    }
    PrinterRow RunOne(PrinterRow row)
    {
        try {
            if (row.Jobs.Any(j => !String.Equals(j.Printer, row.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("打印机名称不匹配，请刷新后重试。");
            var queue = open(row.Name);
            using (queue as IDisposable)
                return PrinterRow.Finished(row.Name, Cleanup.Run(queue, row.Jobs, wait));
        }
        catch (Exception e) { return PrinterRow.Failed(row.Name, "未能核实", e.Message); }
    }
    internal async Task<List<PrinterRow>> Clean(List<PrinterRow> selected)
    {
        return (await Task.WhenAll(selected.Where(x => x.HasJobs)
            .Select(row => Task.Run(() => RunOne(row))))).ToList();
    }
}
