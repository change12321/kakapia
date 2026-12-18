using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Kakapia;

internal partial class Dashboard
{
    private TextBlock MaintenanceStatus => SettingsElement<TextBlock>();
    private CheckBox AutomaticCheck => SettingsElement<CheckBox>();
    private bool checking;
    private string updateInfo = "";

    internal void ClearMemoryCache(object sender, RoutedEventArgs e) => Safely(() =>
    {
        int count = TranslationWindow.MemoCount;
        TranslationWindow.ClearMemo();
        lock (indexGate)
        {
            System.Threading.Interlocked.Increment(ref libraryLoadVersion);
            loadedDirectory = null;
            persistedPaths.Clear();
            persistedPaths.TrimExcess();
            lock (libraryText)
            {
                count += libraryText.Count;
                libraryText.Clear();
                libraryText.TrimExcess();
                recentSearches.Clear();
                cachedCharacters = 0;
            }
        }
        ResultWindows.ScheduleCleanup();
        RefreshMemorySummary();
        SettingsElement<TextBlock>("MemoryNotice").Text = count == 0
            ? "暂无缓存可清理。"
            : $"已清理 {count} 条内存缓存，文件和本地索引已保留。";
    });

    private void RefreshMemorySummary()
    {
        int entries;
        lock (libraryText) entries = libraryText.Count;
        SettingsElement<TextBlock>("StorageSummary").Text =
            $"搜图 {entries} 条    ·    翻译 {TranslationWindow.MemoCount} 条";
    }

    private void RefreshMaintenance()
    {
        RefreshMemorySummary();
        SettingsElement<TextBlock>("MemoryNotice").Text = "仅清理搜图和翻译的内存缓存，保留文件及本地索引。";
        AutomaticCheck.IsChecked = app.Settings.CheckForUpdates;
        MaintenanceStatus.Text = updateInfo;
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

    private static async Task<string> ReleaseJson(string suffix)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 2000000 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("kakapia/1.2");
        try { return await client.GetStringAsync("https://api.github.com/repos/change12321/kakapia/releases" + suffix); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            throw new IOException("无法连接 GitHub。可将官方完整 ZIP 和配套 SHA256.txt 放在同一目录后离线导入。", ex);
        }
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
                newest = LatestVersion(await ReleaseJson("?per_page=20"));
                if (newest != null && app.Settings.CheckForUpdates)
                    await File.WriteAllTextAsync(cache, newest.ToString());
            }
            var current = typeof(Dashboard).Assembly.GetName().Version!;
            updateInfo = newest == null ? "未找到公开版本。" : newest > current
                ? $"发现新版本 {newest}，可在 GitHub 下载后导入。" : $"当前无需更新。GitHub 最新公开版为 {newest}。";
            if (newest > current) { VersionBadge.Text = $"v{current.ToString(3)} ↑"; VersionBadge.ToolTip = updateInfo; }
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Record("update", ex);
            updateInfo = "暂时无法检查更新，可将完整 ZIP 与配套 SHA256.txt 放在同一目录后离线导入。";
        }
        finally
        {
            checking = false;
            if (IsLoaded && page == Page.Settings && PageAbout.IsVisible) RefreshMaintenance();
        }
    }
}
