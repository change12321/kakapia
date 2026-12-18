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
            throw new InvalidDataException("升级包 SHA-256 不匹配。");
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

    internal static string OfflineHash(string manifest, string name)
    {
        if (new FileInfo(manifest).Length > 65536) throw new InvalidDataException("校验文件过大。");
        var rows = File.ReadLines(manifest).Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length == 2 && parts[1] == name).Take(2).ToArray();
        if (rows.Length != 1 || rows[0][0].Length != 64 || !rows[0][0].All(Uri.IsHexDigit))
            throw new InvalidDataException("校验文件缺少唯一匹配的完整包记录。");
        return rows[0][0];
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
            var path = picker.FileName;
            var manifest = Path.Combine(Path.GetDirectoryName(path)!, $"kakapia-{version}-SHA256.txt");
            string hash;
            if (File.Exists(manifest))
            {
                hash = OfflineHash(manifest, picker.SafeFileName);
                if (MessageBox.Show(this, $"离线校验只能检查完整性，不能验证来源。请确认 ZIP 和校验文件均来自官方发布页。继续解压 v{version}？", "离线导入", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            else
            {
                MaintenanceStatus.Text = "未找到本地校验文件，正在向 GitHub 核对…";
                hash = ReleaseHash("[" + await ReleaseJson("/tags/v" + version) + "]", version);
            }
            MaintenanceStatus.Text = "正在校验并解压到独立目录…";
            await Task.Run(() => ImportPortable(path, version, hash, parent));
            MaintenanceStatus.Text = updateInfo = $"新版已解压到 {Path.Combine(parent, Path.GetFileNameWithoutExtension(path))}。从托盘退出后运行新版，沿用本机配置。开机启动路径可在常规中修复。";
        }
        catch (Exception ex) { MaintenanceStatus.Text = "未升级：" + ex.Message; }
        finally { checking = false; }
    }
}
