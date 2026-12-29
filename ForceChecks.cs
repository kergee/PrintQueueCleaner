using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

// 全程使用内存队列。复现的是历史状态组合，文档名、时间和作业编号均为模拟值。
internal static class ForceChecks
{
    const int HP = 0x2005, Canon = 0x2016;
    const int Release = 9, Delete = 5;

    static Job Sample(int status, int id = 7, string name = "Test printer")
    {
        return new Job {
            Printer = name, Machine = "Test PC", Id = id, Owner = Environment.UserName,
            Document = "Sample " + id + ".pdf", Status = status, Pages = 1,
            Submitted = new DateTime(2026, 3, 18, 9, 30, 0, DateTimeKind.Utc)
        };
    }

    sealed class Simulated : IQueue
    {
        internal readonly List<Job> Jobs;
        internal readonly List<int> Commands = new List<int>();
        internal readonly List<int> Ids = new List<int>();
        internal Action<Job, int> OnCommand;
        internal bool Unreadable;
        int reads, lastControlRead;

        internal Simulated(params Job[] jobs) { Jobs = jobs.ToList(); }

        public List<Job> Read()
        {
            if (Unreadable) throw new Win32Exception(5);
            if (++reads > 100) throw new Exception("Unbounded queue polling");
            // 每次返回独立快照，使作业恢复、替换等变化不影响已确认的选择。
            return Jobs.Select(j => new Job {
                Printer = j.Printer, Machine = j.Machine, Id = j.Id, Owner = j.Owner,
                Document = j.Document, Status = j.Status, DriverStatus = j.DriverStatus,
                Pages = j.Pages, Submitted = j.Submitted
            }).ToList();
        }

        public void Control(int id, int command)
        {
            if (command != Release && command != Delete) throw new Exception("Unexpected control");
            if (reads == lastControlRead) throw new Exception("Control without fresh read");
            lastControlRead = reads;
            var live = Jobs.Single(j => j.Id == id);
            Commands.Add(command);
            Ids.Add(id);
            if (OnCommand != null) OnCommand(live, command);
        }

        internal QueueResult Cancel(List<Job> selected)
        {
            return Cleanup.Run(this, selected, ms => {}, true);
        }
    }

    static void Verify(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static void HistoricalCases()
    {
        var hp = new Simulated(Enumerable.Range(1, 7).Select(id => Sample(HP, id, "HP")).ToArray());
        var canon = new Simulated(Sample(Canon, 7, "Canon"));
        Verify(!Cleanup.Preview(hp).Any() && !Cleanup.Preview(canon).Any(),
            "normal preview excludes HP 0x2005 and Canon 0x2016");
        var hpTargets = Cleanup.Preview(hp, true);
        var canonTargets = Cleanup.Preview(canon, true);
        Verify(hpTargets.Count == 7 && canonTargets.Count == 1 &&
            hpTargets.All(j => j.ForceDetail.Contains("0x2005")) && canonTargets[0].ForceDetail.Contains("0x2016"),
            "force preview includes both historical states with status codes");
        Cleanup.Run(hp, hpTargets, ms => {});
        Cleanup.Run(canon, canonTargets, ms => {});
        Verify(hp.Commands.Count == 0 && canon.Commands.Count == 0,
            "normal execution cannot cancel either historical fault");

        hp.OnCommand = (j, command) => { if (command == Release) hp.Jobs.Remove(j); };
        var result = hp.Cancel(hpTargets);
        Verify(result.Total == 7 && result.Remaining == 0 && hp.Jobs.Count == 0 &&
            hp.Ids.OrderBy(x => x).SequenceEqual(Enumerable.Range(1, 7)) &&
            hp.Commands.All(c => c == Release), "HP release removes each original without redundant deletion");
        Console.WriteLine("TRACE simulated HP: 7 x 0x2005 -> RELEASE(9) x {0} -> {1} remaining",
            hp.Commands.Count, hp.Jobs.Count);

        canon.OnCommand = (j, command) => {
            if (command == Release) j.Status &= ~Job.Retained;
            else if (command == Delete && j.Status == 0x0016) canon.Jobs.Remove(j);
        };
        result = canon.Cancel(canonTargets);
        Verify(result.Total == 1 && result.Remaining == 0 && canon.Jobs.Count == 0 &&
            canon.Commands.SequenceEqual(new[] { Release, Delete }), "Canon rechecks 0x0016 before deleting");
        Console.WriteLine("TRACE simulated Canon: 0x2016 -> RELEASE(9) -> 0x0016 -> DELETE(5) -> {0} remaining",
            canon.Jobs.Count);
    }

    static void Selection()
    {
        int[] faults = { 1, 2, 4, 0x20, 0x40, 0x200, 0x400, 0x12, 0x2006 };
        Verify(faults.All(s => Sample(s).CanForce()), "paused, error, deleting, offline, paper and attention cases");
        int[] excluded = { 0, 8, 0x10, 0x80, 0x1000, 0x2000, 0x3010, 0x3000, 0x102, 0x802, 0x4002, 0x8002 };
        Verify(excluded.All(s => !Sample(s).CanForce()), "ordinary, deleted, restarting, rendering and unknown states excluded");
        var driver = Sample(Canon);
        driver.DriverStatus = "Printer error";
        bool withFlags = driver.CanForce();
        driver.Status = 0;
        Verify(withFlags && !driver.CanForce(), "driver text alone cannot authorize cancellation");
        var other = Sample(HP, 12);
        other.Owner = Environment.UserName + "-other";
        var invalid = Sample(Canon, 9);
        invalid.Submitted = DateTime.MinValue;
        var blocked = new Simulated(other, invalid, Sample(2, 0), Sample(0x10), Sample(0, 10), Sample(2, 11, ""));
        Verify(!Cleanup.Preview(blocked, true).Any(), "other owners, invalid IDs and timestamps excluded");
        blocked.Cancel(blocked.Read());
        Verify(blocked.Commands.Count == 0, "force execution checks eligibility even for an invalid selection");

        var selected = new Simulated(Sample(2), Sample(HP, 8), other, Sample(0x10, 10));
        var target = Cleanup.Preview(selected, true).Where(j => j.Id == 7).ToList();
        selected.Jobs.Add(Sample(Canon, 11));
        selected.OnCommand = (j, c) => selected.Jobs.Remove(j);
        var result = selected.Cancel(target);
        Verify(result.Total == 1 && result.Remaining == 0 && selected.Ids.SequenceEqual(new[] { 7 }) &&
            selected.Commands.SequenceEqual(new[] { Delete }) && selected.Jobs.Count == 4,
            "direct deletion preserves unselected, new, other-owner and printing jobs");
    }

    static void ChangesAndFailures()
    {
        var q = new Simulated(Sample(Canon));
        var selected = q.Read();
        q.Jobs[0].Status = 0x10;
        Verify(q.Cancel(selected).Remaining == 1 && q.Commands.Count == 0, "recovered printing before first control");
        q.Jobs[0].Status = Canon;
        q.OnCommand = (j, c) => j.Status = 0x10;
        Verify(q.Cancel(selected).Remaining == 1 && q.Commands.SequenceEqual(new[] { Release }),
            "recovered printing after release prevents deletion");

        q = new Simulated(Sample(HP));
        q.OnCommand = (j, c) => j.Submitted = j.Submitted.AddMilliseconds(1);
        q.Cancel(q.Read());
        Verify(q.Commands.SequenceEqual(new[] { Release }) && q.Jobs.Count == 1, "force preserves a reused ID");
        q = new Simulated(Sample(2));
        selected = q.Read();
        q.Jobs[0].Owner += "-other";
        var changedOwner = q.Cancel(selected);
        Verify(q.Commands.Count == 0 && changedOwner.Unverified == 1 &&
            PrinterRow.Finished("Test printer", changedOwner).Verified == 0, "changed owner blocks cancellation and any success claim");
        q = new Simulated(Sample(Canon));
        q.OnCommand = (j, c) => j.Document = "Renamed.pdf";
        var renamed = q.Cancel(q.Read());
        Verify(renamed.Unverified == 1 && renamed.Message.Contains("#7") &&
            q.Commands.SequenceEqual(new[] { Release }), "changed metadata after release is not success");
        q = new Simulated(Sample(HP));
        selected = q.Read();
        q.Jobs[0].Printer = "Other queue";
        q.Cancel(selected);
        Verify(q.Commands.Count == 0, "force ignores a different queue with the same job ID");

        q = new Simulated(Sample(2));
        q.OnCommand = (j, c) => { throw new Win32Exception(5); };
        var result = q.Cancel(q.Read());
        Verify(result.Remaining == 1 && result.Message.Contains("#7") && q.Commands.SequenceEqual(new[] { Delete }),
            "force access denied reports original still present");
        q = new Simulated(Sample(HP));
        q.OnCommand = (j, c) => { q.Jobs.Clear(); throw new Win32Exception(87); };
        Verify(q.Cancel(q.Read()).Remaining == 0 && q.Commands.SequenceEqual(new[] { Release }),
            "error 87 after disappearance verified without second control");
        q = new Simulated(Sample(HP));
        q.OnCommand = (j, c) => q.Unreadable = true;
        bool failed = false;
        try { q.Cancel(q.Read()); }
        catch (Win32Exception) { failed = true; }
        Verify(failed && q.Commands.SequenceEqual(new[] { Release }), "unreadable queue never treated as empty");

        q = new Simulated(Sample(2));
        q.OnCommand = (j, c) => {
            if (c == Delete) j.Status = HP;
            else q.Jobs.Remove(j);
        };
        Verify(q.Cancel(q.Read()).Remaining == 0 && q.Commands.SequenceEqual(new[] { Delete, Release }),
            "fault becoming retained during deletion receives follow-up release");
        q = new Simulated(Sample(Canon));
        result = q.Cancel(q.Read());
        Verify(result.Remaining == 1 && result.Message.Contains("#7") &&
            q.Commands.SequenceEqual(new[] { Release, Delete, Release, Delete }),
            "persistent cancellation is bounded and reported as remaining");
    }

    internal static void Run()
    {
        HistoricalCases();
        Selection();
        ChangesAndFailures();
    }
}
