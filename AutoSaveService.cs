using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using KLineStudio.Models;

namespace KLineStudio.Services;

/// <summary>用户设置：自动存档开关与时机（0=每次数据变更后，-1=仅退出时，>0=间隔分钟数）。</summary>
public sealed class AppSettings
{
    public bool AutoSaveEnabled { get; set; } = true;
    public int AutoSaveScheduleMinutes { get; set; } = 3;
}

public sealed class SnapshotMa
{
    public int Period { get; set; } = 5;
    public bool Visible { get; set; } = true;
}

public sealed class SnapshotBar
{
    public DateTime D { get; set; }
    public double O { get; set; }
    public double H { get; set; }
    public double L { get; set; }
    public double C { get; set; }
    public double V { get; set; }
}

public sealed class SnapshotEntry
{
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Badge { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Kind { get; set; } = "edit";
    public List<SnapshotBar> Bars { get; set; } = new();
}

/// <summary>自动存档快照：每次存档直接覆盖同一个 autosave.json。</summary>
public sealed class WorkspaceSnapshot
{
    public int Version { get; set; } = 1;
    public DateTime SavedAt { get; set; } = DateTime.Now;
    public int CurrentIndex { get; set; }
    public string Frame { get; set; } = "Daily";
    public List<SnapshotMa> Ma { get; set; } = new();
    public bool MacdVisible { get; set; } = true;
    public int MacdFast { get; set; } = 12;
    public int MacdSlow { get; set; } = 26;
    public int MacdSignal { get; set; } = 9;
    public List<SnapshotEntry> Entries { get; set; } = new();
}

/// <summary>
/// 自动存档服务。数据位于 %LocalAppData%\KLineStudio：
/// autosave.json（覆盖式工作区快照）、settings.json（设置）、temp（复制 PNG 的临时原图）。
/// </summary>
public static class AutoSaveService
{
    public static readonly int[] AllowedSchedules = { 0, 1, 3, 5, 15, 30, -1 };
    public static readonly string[] ScheduleLabels =
    {
        "每次数据变更后（实时）", "每 1 分钟", "每 3 分钟", "每 5 分钟", "每 15 分钟", "每 30 分钟", "仅退出时"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private static readonly JsonSerializerOptions SettingsOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KLineStudio");

    public static string AutoSavePath => Path.Combine(DataDir, "autosave.json");
    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string TempDir => Path.Combine(DataDir, "temp");

    public static string DescribeSchedule(int scheduleMinutes) => scheduleMinutes switch
    {
        0 => "每次数据变更后存档",
        -1 => "退出时存档",
        _ => $"每 {Math.Max(1, scheduleMinutes)} 分钟自动存档"
    };

    public static int ScheduleIndex(int scheduleMinutes)
    {
        int idx = Array.IndexOf(AllowedSchedules, scheduleMinutes);
        return idx >= 0 ? idx : 2; // 默认每 3 分钟
    }

    // ---------------- 设置 ----------------

    public static AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath, Encoding.UTF8), SettingsOptions);
                if (settings != null)
                {
                    if (Array.IndexOf(AllowedSchedules, settings.AutoSaveScheduleMinutes) < 0)
                    {
                        settings.AutoSaveScheduleMinutes = 3;
                    }

                    return settings;
                }
            }
        }
        catch
        {
            // 读取失败时回退默认设置
        }

        return new AppSettings();
    }

    public static void SaveSettings(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            string tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, SettingsOptions), new UTF8Encoding(false));
            File.Move(tmp, SettingsPath, true);
        }
        catch
        {
            // 设置写入失败不影响本次运行
        }
    }

    // ---------------- 自动存档 ----------------

    public static bool SaveAutoSave(WorkspaceSnapshot snapshot, out string error)
    {
        error = string.Empty;
        try
        {
            Directory.CreateDirectory(DataDir);
            snapshot.Version = 1;
            snapshot.SavedAt = DateTime.Now;
            string json = JsonSerializer.Serialize(snapshot, JsonOptions);
            string tmp = AutoSavePath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, AutoSavePath, true); // 覆盖旧存档
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static void DeleteAutoSave()
    {
        try
        {
            if (File.Exists(AutoSavePath)) File.Delete(AutoSavePath);
            if (File.Exists(AutoSavePath + ".tmp")) File.Delete(AutoSavePath + ".tmp");
        }
        catch
        {
            // 忽略删除失败
        }
    }

    public static WorkspaceSnapshot? LoadAutoSave()
    {
        try
        {
            if (!File.Exists(AutoSavePath)) return null;
            string json = File.ReadAllText(AutoSavePath, Encoding.UTF8);
            var snap = JsonSerializer.Deserialize<WorkspaceSnapshot>(json, JsonOptions);
            if (snap == null || snap.Version != 1) return null;

            // 规范化均线
            var ma = new List<SnapshotMa>();
            if (snap.Ma != null && snap.Ma.Count == 4)
            {
                foreach (var m in snap.Ma)
                {
                    int p = Math.Clamp(m.Period, 2, 500);
                    ma.Add(new SnapshotMa { Period = p, Visible = m.Visible });
                }
            }
            else
            {
                foreach (int p in new[] { 5, 10, 20, 60 }) ma.Add(new SnapshotMa { Period = p, Visible = true });
            }

            snap.Ma = ma;

            // 规范化 MACD
            snap.MacdFast = Math.Clamp(snap.MacdFast, 2, 100);
            snap.MacdSlow = Math.Clamp(snap.MacdSlow, 3, 200);
            snap.MacdSignal = Math.Clamp(snap.MacdSignal, 1, 100);
            if (snap.MacdFast >= snap.MacdSlow)
            {
                snap.MacdFast = 12;
                snap.MacdSlow = 26;
                snap.MacdSignal = 9;
            }

            if (snap.Entries == null) return null;
            var cleanEntries = new List<SnapshotEntry>();
            foreach (var entry in snap.Entries)
            {
                if (entry == null || entry.Bars == null || entry.Bars.Count == 0) return null;
                var cleanBars = new List<SnapshotBar>(entry.Bars.Count);
                foreach (var bar in entry.Bars)
                {
                    if (bar == null || bar.D.Year is < 1980 or > 2100) return null;
                    if (!double.IsFinite(bar.O) || !double.IsFinite(bar.H) || !double.IsFinite(bar.L) ||
                        !double.IsFinite(bar.C) || !double.IsFinite(bar.V)) return null;
                    if (bar.O <= 0 || bar.H <= 0 || bar.L <= 0 || bar.C <= 0 || bar.V < 0) return null;
                    cleanBars.Add(new SnapshotBar
                    {
                        D = bar.D.Date,
                        O = bar.O,
                        H = Math.Max(bar.H, Math.Max(bar.O, bar.C)),
                        L = Math.Min(bar.L, Math.Min(bar.O, bar.C)),
                        C = bar.C,
                        V = bar.V
                    });
                }

                cleanBars.Sort((a, b) => a.D.CompareTo(b.D));
                entry.Bars = cleanBars;
                entry.Name = string.IsNullOrWhiteSpace(entry.Name) ? "未命名" : entry.Name;
                entry.Code = string.IsNullOrWhiteSpace(entry.Code) ? "—" : entry.Code;
                entry.Kind = string.IsNullOrWhiteSpace(entry.Kind) ? "edit" : entry.Kind;
                entry.Badge ??= string.Empty;
                entry.Source ??= string.Empty;
                cleanEntries.Add(entry);
            }

            snap.Entries = cleanEntries;
            snap.CurrentIndex = snap.Entries.Count == 0 ? -1 : Math.Clamp(snap.CurrentIndex, 0, snap.Entries.Count - 1);
            if (snap.SavedAt == default) snap.SavedAt = File.GetLastWriteTime(AutoSavePath);
            return snap;
        }
        catch
        {
            return null;
        }
    }

    public static List<DatasetEntry> ToDatasetEntries(WorkspaceSnapshot snapshot)
    {
        var list = new List<DatasetEntry>(snapshot.Entries.Count);
        foreach (var item in snapshot.Entries)
        {
            var bars = new List<Kline>(item.Bars.Count);
            foreach (var b in item.Bars.OrderBy(x => x.D))
            {
                bars.Add(new Kline
                {
                    Date = b.D.Date,
                    Open = b.O,
                    High = b.H,
                    Low = b.L,
                    Close = b.C,
                    Volume = b.V,
                    Amount = 0
                });
            }

            IndicatorService.ComputeChangePercents(bars);
            list.Add(new DatasetEntry
            {
                Name = item.Name,
                Code = item.Code,
                Badge = string.IsNullOrWhiteSpace(item.Badge) ? KindBadge(item.Kind) : item.Badge,
                Source = string.IsNullOrWhiteSpace(item.Source) ? KindSource(item.Kind) : item.Source,
                Kind = item.Kind,
                Data = bars,
                Factory = null
            });
        }

        return list;
    }

    private static string KindBadge(string kind) => kind switch
    {
        "demo" => "示例",
        "fetch" => "实时",
        "gen" => "模拟",
        "csv" => "CSV",
        _ => "编辑"
    };

    private static string KindSource(string kind) => kind switch
    {
        "demo" => "示例数据 · 离线可用",
        "fetch" => "联网行情",
        "gen" => "模拟生成",
        "csv" => "CSV 导入",
        _ => "手动编辑"
    };

    // ---------------- 临时原图清理 ----------------

    /// <summary>清理本程序 temp 目录中超过指定时间的 KLineSnapshot_*.png（只操作本程序自己的临时目录）。</summary>
    public static void CleanupOldTempFiles(TimeSpan olderThan)
    {
        try
        {
            if (!Directory.Exists(TempDir)) return;
            DateTime cutoff = DateTime.UtcNow - olderThan;
            foreach (string file in Directory.EnumerateFiles(TempDir, "KLineSnapshot_*.png"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
                }
                catch
                {
                    // 文件可能仍被占用，忽略
                }
            }
        }
        catch
        {
            // 忽略清理失败
        }
    }
}
