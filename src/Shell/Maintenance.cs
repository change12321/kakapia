using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Kakapia;

internal partial class Dashboard
{
    private const string BackupFilter = "kakapia 加密配置|*.kapbackup";
    private TextBlock MaintenanceStatus => SettingsElement<TextBlock>();
    private CheckBox AutomaticCheck => SettingsElement<CheckBox>();
    private bool checking;
    private string updateInfo = "";

    private void ClearSearchCache(object sender, RoutedEventArgs e) => Safely(() =>
    {
        lock (indexGate)
        {
            System.Threading.Interlocked.Increment(ref libraryLoadVersion);
            File.Delete(IndexFile);
            loadedDirectory = null;
            persistedPaths.Clear();
            lock (libraryText)
            {
                libraryText.Clear();
                recentSearches.Clear();
                cachedCharacters = 0;
            }
        }
        RefreshMaintenance();
        MaintenanceStatus.Text = "已清理搜图缓存。截图、录屏和设置均保留。";
    });

    private void RefreshMaintenance()
    {
        var index = new FileInfo(IndexFile);
        lock (libraryText)
            SettingsElement<TextBlock>("StorageSummary").Text = $"搜图缓存 · 内存 {libraryText.Count} 条 · 本地索引 {(index.Exists ? index.Length : 0) / 1024.0:0.#} KB";
        AutomaticCheck.IsChecked = app.Settings.CheckForUpdates;
        MaintenanceStatus.Text = File.Exists(SettingsBackup.Pending)
            ? "已安排恢复。请从托盘退出并重启，恢复前会自动备份当前配置。"
            : updateInfo.Length > 0 ? updateInfo : "备份含密钥和工具栏，仅限本机当前 Windows 用户恢复。截图和录屏不包含在内。";
    }

    private void ExportSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = BackupFilter,
            FileName = $"kakapia-{DateTime.Now:yyyyMMdd-HHmmss}.kapbackup" };
        if (dialog.ShowDialog(this) != true) return;
        if (!dialog.FileName.EndsWith(".kapbackup", StringComparison.OrdinalIgnoreCase))
        {
            MaintenanceStatus.Text = "请选择 .kapbackup 格式保存，避免覆盖其他文件。";
            return;
        }
        if (Safely(() => SettingsBackup.Export(dialog.FileName, UserData.Root)))
            MaintenanceStatus.Text = "已导出加密配置，请妥善保管。";
    }

    private void RestoreSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = BackupFilter };
        if (dialog.ShowDialog(this) == true) QueueRestore(dialog.FileName);
    }

    private void QueueRestore(string path)
    {
        if (!File.Exists(path)) { MaintenanceStatus.Text = "还没有可回退的配置。"; return; }
        if (MessageBox.Show(this, "下次启动将用备份替换设置和工具栏。仅导入自己创建的备份。继续吗？",
            "恢复配置", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (Safely(() => SettingsBackup.Stage(path, UserData.Root))) RefreshMaintenance();
    }

    private void UndoRestore(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(SettingsBackup.Pending)) { QueueRestore(SettingsBackup.Previous); return; }
        if (Safely(() => File.Delete(SettingsBackup.Pending))) MaintenanceStatus.Text = "已取消待恢复任务。";
    }

    private void OpenDiagnostics(object sender, RoutedEventArgs e) => Safely(() =>
    {
        Directory.CreateDirectory(UserData.Root);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UserData.Root) { UseShellExecute = true });
    });

    private void SetAutoCheck(object sender, RoutedEventArgs e)
    {
        if (!Safely(() => app.UpdateSettings(app.Settings with { CheckForUpdates = AutomaticCheck.IsChecked == true }, false)))
            AutomaticCheck.IsChecked = app.Settings.CheckForUpdates;
    }

    internal static Version? LatestVersion(string json)
    {
        using var releases = JsonDocument.Parse(json);
        Version? latest = null;
        foreach (var release in releases.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            var tag = release.GetProperty("tag_name").GetString()?.TrimStart('v');
            if (Version.TryParse(tag, out var value) && (latest == null || value > latest)) latest = value;
        }
        return latest;
    }

    private async void CheckVersion(object sender, RoutedEventArgs e) => await CheckVersionAsync(false);

    private async Task CheckVersionAsync(bool automatic)
    {
        if (checking) return;
        checking = true;
        if (!automatic) MaintenanceStatus.Text = "正在查询 GitHub 公开版本…";
        try
        {
            string cache = Path.Combine(UserData.Root, "release-version.txt");
            Version? newest;
            if (automatic && File.Exists(cache) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cache) < TimeSpan.FromDays(1))
                Version.TryParse(await File.ReadAllTextAsync(cache), out newest);
            else
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 2_000_000 };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("kakapia/1.0");
                newest = LatestVersion(await client.GetStringAsync("https://api.github.com/repos/change12321/kakapia/releases?per_page=20"));
                if (newest != null && app.Settings.CheckForUpdates)
                    await File.WriteAllTextAsync(cache, newest.ToString());
            }
            var current = typeof(Dashboard).Assembly.GetName().Version!;
            updateInfo = newest == null ? "未找到公开版本。" : newest > current
                ? $"发现新版本 {newest}，可到「下载与历史版本」查看。" : $"当前无需更新。GitHub 最新公开版为 {newest}。";
            if (newest > current) { VersionBadge.Text = $"v{current.ToString(3)} ↑"; VersionBadge.ToolTip = updateInfo; }
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Record("update", ex);
            updateInfo = "暂时无法检查更新，可直接查看下载与历史版本。";
        }
        finally
        {
            checking = false;
            if (IsLoaded && page == Page.Settings && PageAbout.IsVisible) RefreshMaintenance();
        }
    }
}
