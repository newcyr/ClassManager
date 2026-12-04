using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using ClassManager.Core;

namespace ClassManager.Seewo;

public sealed class SeewoSnapshotManifest
{
    public int Version { get; set; } = 1;
    public DateTime CapturedAt { get; set; }
    public string MachineName { get; set; } = "";
    public List<SeewoSnapshotRoot> Roots { get; set; } = new();
}

public sealed class SeewoSnapshotRoot
{
    public int Index { get; set; }
    public string Path { get; set; } = "";
}

/// <summary>
/// 希沃白板5的快照采集与恢复：安装目录 + 常见数据目录整体打包为 zip，
/// 恢复时结束希沃进程、删除现有目录，再按清单还原。
/// </summary>
public sealed class SeewoSnapshotService
{
    public static string ResolvePath(string configured) =>
        string.IsNullOrWhiteSpace(configured) ? AppPaths.SnapshotFile : configured;

    public static bool Exists(string configured)
    {
        var path = ResolvePath(configured);
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    public Task<(bool ok, string message)> CaptureAsync(string path, CancellationToken ct = default) =>
        Task.Run(() => Capture(path, ct), ct);

    public Task<(bool ok, string message)> RestoreAsync(string path, CancellationToken ct = default) =>
        Task.Run(() => Restore(path, ct), ct);

    public (bool ok, string message) Capture(string path, CancellationToken ct = default)
    {
        try
        {
            var roots = DiscoverRoots();
            if (roots.Count == 0)
                return (false, "未找到希沃白板5的安装目录或数据目录，无法采样。");

            KillSeewoProcesses();
            Thread.Sleep(800);

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);

            var manifest = new SeewoSnapshotManifest
            {
                CapturedAt = DateTime.Now,
                MachineName = Environment.MachineName
            };
            var fileCount = 0;

            using (var fs = File.Create(tmp))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                for (var i = 0; i < roots.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var root = roots[i];
                    manifest.Roots.Add(new SeewoSnapshotRoot { Index = i, Path = root });
                    if (!Directory.Exists(root)) continue;

                    foreach (var file in EnumerateFilesSafe(root))
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                            var entry = zip.CreateEntry($"files/{i}/{rel}", CompressionLevel.Fastest);
                            using var es = entry.Open();
                            using var src = File.OpenRead(file);
                            src.CopyTo(es);
                            fileCount++;
                        }
                        catch
                        {
                            // 单个文件被占用或权限不足时跳过，不影响整体采样
                        }
                    }
                }

                var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Fastest);
                using var ms = manifestEntry.Open();
                JsonSerializer.Serialize(ms, manifest, new JsonSerializerOptions { WriteIndented = true });
            }

            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);

            AppPaths.Log("snapshot", $"采样完成：{roots.Count} 个目录，{fileCount} 个文件 → {path}");
            return (true, $"采样完成：{fileCount} 个文件");
        }
        catch (Exception ex)
        {
            AppPaths.Log("snapshot", "采样失败：" + ex);
            return (false, "采样失败：" + ex.Message);
        }
    }

    public (bool ok, string message) Restore(string path, CancellationToken ct = default)
    {
        try
        {
            if (!File.Exists(path))
                return (false, "快照文件不存在：" + path);

            SeewoSnapshotManifest? manifest;
            using (var fs = File.OpenRead(path))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var me = zip.GetEntry("manifest.json");
                if (me == null) return (false, "快照缺少 manifest.json。");
                using var ms = me.Open();
                manifest = JsonSerializer.Deserialize<SeewoSnapshotManifest>(ms);
            }
            if (manifest == null || manifest.Roots.Count == 0)
                return (false, "快照清单为空。");

            KillSeewoProcesses();
            Thread.Sleep(1200);

            // 先彻底删除现有希沃文件（相当于卸载），再还原快照
            foreach (var root in manifest.Roots.OrderByDescending(r => r.Path.Length))
            {
                ct.ThrowIfCancellationRequested();
                DeleteDirectory(root.Path);
            }

            var restored = 0;
            using (var fs = File.OpenRead(path))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (var root in manifest.Roots)
                {
                    ct.ThrowIfCancellationRequested();
                    var prefix = $"files/{root.Index}/";
                    foreach (var entry in zip.Entries)
                    {
                        if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal)) continue;
                        var rel = entry.FullName.Substring(prefix.Length).Replace('/', Path.DirectorySeparatorChar);
                        if (string.IsNullOrEmpty(rel)) continue;
                        var dest = Path.Combine(root.Path, rel);
                        var destDir = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                        try
                        {
                            entry.ExtractToFile(dest, overwrite: true);
                            restored++;
                        }
                        catch (Exception ex)
                        {
                            AppPaths.Log("snapshot", $"还原文件失败（{dest}）：{ex.Message}");
                        }
                    }
                }
            }

            AppPaths.Log("snapshot", $"快照恢复完成：{restored} 个文件 ← {path}");
            return (true, $"快照恢复完成：{restored} 个文件");
        }
        catch (Exception ex)
        {
            AppPaths.Log("snapshot", "快照恢复失败：" + ex);
            return (false, "快照恢复失败：" + ex.Message);
        }
    }

    /// <summary>结束全部希沃相关进程，便于安全删除/覆盖文件。</summary>
    public static void KillSeewoProcesses()
    {
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var name = process.ProcessName;
                if (!name.StartsWith("EasiNote", StringComparison.OrdinalIgnoreCase) &&
                    !name.StartsWith("Seewo", StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals("SeewoLink", StringComparison.OrdinalIgnoreCase))
                    continue;
                process.Kill(true);
            }
            catch
            {
                // 忽略无法结束的进程
            }
            finally
            {
                try { process.Dispose(); } catch { }
            }
        }
    }

    private static List<string> DiscoverRoots()
    {
        var roots = new List<string>();
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            var full = p.TrimEnd('\\', '/');
            if (!roots.Contains(full, StringComparer.OrdinalIgnoreCase)) roots.Add(full);
        }

        var exe = SeewoLocator.FindExecutable();
        if (!string.IsNullOrEmpty(exe)) Add(Path.GetDirectoryName(exe));

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        Add(Path.Combine(pf, "Seewo"));
        Add(Path.Combine(pf86, "Seewo"));
        Add(Path.Combine(local, "Programs", "Seewo"));
        Add(Path.Combine(local, "Seewo"));
        Add(Path.Combine(roaming, "Seewo"));
        Add(Path.Combine(programData, "Seewo"));
        Add(Path.Combine(documents, "Seewo"));

        // 去掉被其它目录包含的子目录（避免重复打包同一批文件）
        return roots
            .Where(r => Directory.Exists(r))
            .Where(r => !roots.Any(other =>
                !string.Equals(other, r, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(other) &&
                IsSubPathOf(r, other)))
            .ToList();
    }

    private static bool IsSubPathOf(string path, string parent)
    {
        var p = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var c = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> EnumerateFilesSafe(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch { files = Array.Empty<string>(); }
            foreach (var f in files) yield return f;

            string[] children;
            try { children = Directory.GetDirectories(dir); }
            catch { children = Array.Empty<string>(); }
            foreach (var child in children) stack.Push(child);
        }
    }

    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex)
        {
            AppPaths.Log("snapshot", $"删除目录失败（{path}）：{ex.Message}");
        }
    }
}
