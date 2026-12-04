using ClassManager.Core;

var failures = 0;

void Check(string name, bool ok)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
    if (!ok) failures++;
}

// 1. 默认每堂课 40 分钟
var cfg = ConfigStore.CreateDefault();
cfg.DefaultClassMinutes = 40;
var entry = new CourseEntry { Time = "08:00", Subject = "语文" };
var session = ClassSessionEngine.GetSessionsForDate(cfg, new DateTime(2026, 12, 7)).First();
Check("默认课堂时长 40 分钟", session.End - session.Start == TimeSpan.FromMinutes(40));

// 2. 固定下课时间优先
var withEnd = new CourseEntry { Time = "08:00", EndTime = "08:45", DurationMinutes = 30 };
Check("固定下课时间优先于时长", ClassSessionEngine.GetDuration(cfg, withEnd) == TimeSpan.FromMinutes(45));

// 3. 条目时长覆盖默认值
var withDuration = new CourseEntry { Time = "08:00", DurationMinutes = 25 };
Check("条目时长覆盖默认值", ClassSessionEngine.GetDuration(cfg, withDuration) == TimeSpan.FromMinutes(25));

// 4. 恢复时间计划：上课前 3 分钟，检查 -18s，弹窗 -15s，弹窗结束 -2s
cfg.SnapshotLeadMinutes = 3;
var next = new ClassSession { Start = new DateTime(2026, 12, 7, 9, 0, 0), Subject = "数学" };
var plan = ClassSessionEngine.BuildPlan(cfg, next)!;
Check("恢复时刻 = 上课前 3 分钟", plan.RestoreAt == new DateTime(2026, 12, 7, 8, 57, 0));
Check("静默检查 = 恢复前 18 秒", plan.CheckAt == plan.RestoreAt.AddSeconds(-18));
Check("弹窗开始 = 恢复前 15 秒", plan.PromptAt == plan.RestoreAt.AddSeconds(-15));
Check("弹窗结束 = 恢复前 2 秒", plan.PromptEnd == plan.RestoreAt.AddSeconds(-2));

// 5. JSON 导入/保存后科目与条目仍完整（回归：导入后保存不显示课程）
var json = ConfigStore.Serialize(cfg);
var imported = ConfigStore.Deserialize(json)!;
ConfigStore.Normalize(imported);
var importedEntry = imported.Timetables[0].Entries[0];
Check("导入后科目列表完整", imported.Subjects.Contains(importedEntry.Subject));
Check("导入后课程条目不丢失", imported.Timetables[0].Entries.Count == cfg.Timetables[0].Entries.Count);
Check("导入后条目科目非空", !string.IsNullOrWhiteSpace(importedEntry.Subject));

// 6. 规范化边界
var clamp = new AppConfig { DefaultClassMinutes = 500 };
ConfigStore.Normalize(clamp);
Check("默认课堂时长上限 300", clamp.DefaultClassMinutes == 300);
clamp.DefaultClassMinutes = 0;
ConfigStore.Normalize(clamp);
Check("默认课堂时长 0 回落为 40", clamp.DefaultClassMinutes == 40);

var bad = new CourseEntry { Time = "08:00", EndTime = "25:99", DurationMinutes = 999 };
ConfigStore.Normalize(new AppConfig { Timetables = new List<Timetable> { new() { Id = "t", Entries = new List<CourseEntry> { bad } } } });
Check("非法下课时间被清空", bad.EndTime == "");
Check("时长上限 300", bad.DurationMinutes == 300);

Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;
