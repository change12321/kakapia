using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace Kakapia;

internal partial class Dashboard
{
    internal static string ReleaseHash(string json, Version version)
    {
        using var data = JsonDocument.Parse(json);
        string file = $"kakapia-{version}-win-x64.zip";
        foreach (var release in data.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean() || release.GetProperty("tag_name").GetString() != "v" + version) continue;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != file) continue;
                var digest = asset.GetProperty("digest").GetString();
                if (digest?.Length == 71 && digest.StartsWith("sha256:", StringComparison.Ordinal) && digest[7..].All(Uri.IsHexDigit))
                    return digest[7..];
            }
        }
        throw new InvalidDataException("GitHub 未提供该版本完整包的 SHA-256。");
    }

    internal static void ImportPortable(string path, Version version, string hash, string parent)
    {
        using var file = File.OpenRead(path);
        if (!Convert.ToHexString(SHA256.HashData(file)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("文件与 GitHub 发布记录不符。");
        file.Position = 0;
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        string name = $"kakapia-{version}-win-x64";
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            var part = entry.FullName.Replace('\\','/');
            if (!part.StartsWith(name + "/", StringComparison.Ordinal) || part.Contains(':') ||
                part.Split('/').Any(x => x is ".." or ".") || entry.Length > 1073741824 - total)
                throw new InvalidDataException("压缩包路径或体积异常。");
            total += entry.Length;
        }
        foreach (var item in new[] { "kakapia.exe", "kakapia-worker.exe", "kakapia.dll", "wco_data/WeChatOCR.exe" })
            if (!archive.Entries.Any(e => e.FullName.Replace('\\','/') == name + "/" + item && e.Length > 0))
                throw new InvalidDataException("完整包缺少 " + item);
        var dest = Path.Combine(parent, name);
        if (Directory.Exists(dest)) throw new IOException("该版本目录已经存在。");
        var staging = Path.Combine(parent, ".upgrade-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            archive.ExtractToDirectory(staging);
            Directory.Move(Path.Combine(staging, name), dest);
        }
        finally { Directory.Delete(staging, true); }
    }

    private async void ImportUpgrade(object sender, RoutedEventArgs e)
    {
        if (checking) return;
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "kakapia 完整便携包|kakapia-*-win-x64.zip", Title = "选择从 GitHub 下载的新版完整包" };
        if (picker.ShowDialog(this) != true) return;
        checking = true;
        try
        {
            var match = System.Text.RegularExpressions.Regex.Match(picker.SafeFileName, @"^kakapia-(\d+\.\d+\.\d+)-win-x64\.zip$");
            if (!Version.TryParse(match.Groups[1].Value, out var version) || version <= typeof(Dashboard).Assembly.GetName().Version!)
                throw new InvalidDataException("请选择版本号更高的完整便携包。");
            var parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))?.FullName
                ?? throw new IOException("请将软件放入独立目录。");
            MaintenanceStatus.Text = "正在核对 GitHub 版本与 SHA-256…";
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 2000000 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("kakapia/1.0");
            var json = await client.GetStringAsync("https://api.github.com/repos/change12321/kakapia/releases/tags/v" + version);
            var hash = ReleaseHash("[" + json + "]", version);
            var path = picker.FileName;
            await Task.Run(() => ImportPortable(path, version, hash, parent));
            MaintenanceStatus.Text = $"新版已解压到 {Path.Combine(parent, Path.GetFileNameWithoutExtension(path))}。从托盘退出后运行新版，沿用本机配置。开机启动路径可在常规中修复。";
        }
        catch (Exception ex) { MaintenanceStatus.Text = "未升级：" + ex.Message; }
        finally { checking = false; }
    }
}
