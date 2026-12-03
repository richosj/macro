using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

public sealed class DailyWork
{
    public int ResetHour;
    public DailyTask Attendance = new DailyTask();
    public DailyTask Donation = new DailyTask();

    internal bool Active { get { return (Attendance != null && Attendance.Enabled) || (Donation != null && Donation.Enabled); } }

    internal string Day(DateTime local)
    {
        return local.AddHours(-ResetHour).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

public sealed class DailyTask
{
    public bool Enabled;
    public string Menu, Action, Confirm, Done, Close;
}

internal sealed class DailyLedger : IDisposable
{
    public sealed class Entry
    {
        public string Day { get; set; }
        public bool Done { get; set; }
    }

    private readonly Action<string> save;
    private readonly IDisposable lease;
    private Dictionary<string, Entry> items;

    internal DailyLedger(string json = null, Action<string> save = null, IDisposable lease = null)
    {
        this.save = save;
        this.lease = lease;
        items = json == null ? new Dictionary<string, Entry>() : LdPlan.Codec().Deserialize<Dictionary<string, Entry>>(json);
        if (items == null) throw new InvalidDataException("일일 작업 완료 기록을 읽지 못했습니다.");
    }

    public void Dispose() { if (lease != null) lease.Dispose(); }

    internal bool Recorded(string name, string day)
    {
        Entry entry;
        return items.TryGetValue(name, out entry) && entry.Day == day;
    }

    internal bool Set(string name, string day, bool done)
    {
        if (!done && Recorded(name, day)) return false;
        var copy = new Dictionary<string, Entry>(items);
        copy[name] = new Entry { Day = day, Done = done };
        if (save != null) save(LdPlan.Codec().Serialize(copy));
        items = copy;
        return true;
    }
}
