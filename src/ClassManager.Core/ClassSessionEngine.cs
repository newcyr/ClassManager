namespace ClassManager.Core;

/// <summary>一节课的起止时间（由课程表的开始时间 + 时长 / 下课时间计算得出）。</summary>
public sealed class ClassSession
{
    public DateTime Start { get; init; }
    public DateTime End { get; init; }
    public string Subject { get; init; } = "";
    public CourseEntry Entry { get; init; } = new();
    public string Key { get; init; } = "";
}

/// <summary>下一节课前的“快照恢复”时间计划。</summary>
public sealed class SnapshotRestorePlan
{
    public ClassSession Session { get; init; } = new();

    /// <summary>计划执行快照恢复的时刻（上课前 N 分钟）。</summary>
    public DateTime RestoreAt { get; init; }

    /// <summary>恢复前 18 秒：静默检查希沃登录状态。</summary>
    public DateTime CheckAt { get; init; }

    /// <summary>恢复前 15 秒：若已登录则弹窗提醒。</summary>
    public DateTime PromptAt { get; init; }

    /// <summary>弹窗持续 13 秒后关闭（恢复前 2 秒）。</summary>
    public DateTime PromptEnd { get; init; }
}

/// <summary>课堂时段计算：默认每堂课 40 分钟，条目可覆盖时长或指定下课时间。</summary>
public static class ClassSessionEngine
{
    public const int DefaultMinutes = 40;

    /// <summary>计算一节课的时长：优先使用固定下课时间，其次条目时长，最后全局默认。</summary>
    public static TimeSpan GetDuration(AppConfig cfg, CourseEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.EndTime))
        {
            var start = ConfigStore.ParseTime(entry.Time);
            var end = ConfigStore.ParseTime(entry.EndTime);
            if (start != null && end != null)
            {
                var span = end.Value - start.Value;
                if (span <= TimeSpan.Zero) span += TimeSpan.FromDays(1); // 跨天
                if (span > TimeSpan.Zero && span <= TimeSpan.FromHours(12)) return span;
            }
        }

        if (entry.DurationMinutes > 0) return TimeSpan.FromMinutes(entry.DurationMinutes);
        var fallback = cfg.DefaultClassMinutes > 0 ? cfg.DefaultClassMinutes : DefaultMinutes;
        return TimeSpan.FromMinutes(fallback);
    }

    public static List<ClassSession> GetSessionsForDate(AppConfig cfg, DateTime date)
    {
        var list = new List<ClassSession>();
        var tt = ScheduleEngine.GetTimetableForDate(cfg, date);
        if (tt == null) return list;

        foreach (var entry in tt.Entries)
        {
            var time = ConfigStore.ParseTime(entry.Time);
            if (time == null) continue;
            var start = date.Date + time.Value;
            list.Add(new ClassSession
            {
                Start = start,
                End = start + GetDuration(cfg, entry),
                Subject = entry.Subject,
                Entry = entry,
                Key = $"{date:yyyyMMdd}|{tt.Id}|{entry.Time}|{entry.Subject}"
            });
        }
        return list.OrderBy(s => s.Start).ToList();
    }

    /// <summary>从现在起（含今天剩余时段）查找下一节尚未开始的课。</summary>
    public static ClassSession? GetNextSession(AppConfig cfg, DateTime now)
    {
        for (int i = 0; i < 8; i++)
        {
            var day = now.Date.AddDays(i);
            var next = GetSessionsForDate(cfg, day).FirstOrDefault(s => s.Start > now);
            if (next != null) return next;
        }
        return null;
    }

    /// <summary>查找当前时间之前最近一节已经结束的课（用于判断“下课后”是否满足静默时长）。</summary>
    public static ClassSession? GetPreviousSession(AppConfig cfg, DateTime now)
    {
        for (int i = 0; i < 8; i++)
        {
            var day = now.Date.AddDays(-i);
            var prev = GetSessionsForDate(cfg, day).Where(s => s.End <= now).OrderByDescending(s => s.End).FirstOrDefault();
            if (prev != null) return prev;
        }
        return null;
    }

    public static SnapshotRestorePlan? BuildPlan(AppConfig cfg, ClassSession session)
    {
        var lead = Math.Clamp(cfg.SnapshotLeadMinutes, 1, 15);
        var restoreAt = session.Start - TimeSpan.FromMinutes(lead);
        return new SnapshotRestorePlan
        {
            Session = session,
            RestoreAt = restoreAt,
            CheckAt = restoreAt - TimeSpan.FromSeconds(18),
            PromptAt = restoreAt - TimeSpan.FromSeconds(15),
            PromptEnd = restoreAt - TimeSpan.FromSeconds(2)
        };
    }
}
