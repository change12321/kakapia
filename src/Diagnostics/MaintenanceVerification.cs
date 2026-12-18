using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private static void VerifyMaintenance(StringBuilder log)
    {
        var folder = Directory.CreateTempSubdirectory("kap-restore-");
        try
        {
            if (ValidFps(0) != 30 || ValidFps(60) != 60 || ValidBitrate(99) != 8 || ValidBitrate(16) != 16)
                throw new InvalidOperationException("录制参数越界");
            if (RecordingTime(TimeSpan.FromSeconds(3599)) != "59:59" || RecordingTime(TimeSpan.FromSeconds(3601)) != "01:00:01")
                throw new InvalidOperationException("录屏计时跨小时错误");
            var options = Path.Combine(folder.FullName,"audio.json");
            new DesktopSettings { AudioOffsetMs = -100 }.Save(options);
            if (DesktopSettings.Read(options).AudioOffsetMs != -100) throw new InvalidOperationException("声音偏移没有保存");
            log.AppendLine("声音偏移配置读写与录屏跨小时计时通过");
            var zip = Path.Combine(folder.FullName, "sample.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
                foreach (var name in new[] { "kakapia.exe", "kakapia-worker.exe", "kakapia.dll", "wco_data/WeChatOCR.exe" })
                {
                    using var part = archive.CreateEntry("kakapia-1.2.3-win-x64/" + name).Open();
                    part.WriteByte(1);
                }
            var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip)));
            var json = """[{"draft":false,"tag_name":"v1.2.3","assets":[{"name":"kakapia-1.2.3-win-x64.zip","digest":"sha256:HASH"}]}]""".Replace("HASH",digest);
            var version = new Version(1,2,3);
            var manifest = Path.Combine(folder.FullName, "SHA256.txt");
            File.WriteAllText(manifest, digest + "  sample.zip");
            if (Dashboard.OfflineHash(manifest, "sample.zip") != digest) throw new InvalidOperationException("离线校验错误");
            try { Dashboard.OfflineHash(manifest, "other.zip"); throw new InvalidOperationException("文件名校验失败"); }
            catch (InvalidDataException) { }
            try { Dashboard.ImportPortable(zip, version, "bad", folder.FullName); throw new InvalidOperationException("未拦截错误哈希"); }
            catch (InvalidDataException) { }
            Dashboard.ImportPortable(zip, version, Dashboard.ReleaseHash(json,version), folder.FullName);
            if (!File.Exists(Path.Combine(folder.FullName, "kakapia-1.2.3-win-x64", "kakapia.dll"))) throw new InvalidOperationException("升级目录不完整");
            log.AppendLine("录屏参数边界、模拟升级包校验、拒绝错误哈希和独立解压通过");
            var broken = Path.Combine(folder.FullName, "interrupted.mp4");
            var recovered = Path.Combine(folder.FullName, "copy.mp4");
            byte[] sample = [0,0,0,8, .. "ftyp"u8, 0,0,0,8, .. "moov"u8,
                0,0,0,8, .. "moof"u8, 0,0,0,9, .. "mdat"u8, 1,
                0,0,0,8, .. "moof"u8, 0,0,0,60, .. "mdat"u8, 2];
            File.WriteAllBytes(broken, sample);
            Dashboard.ExtractFragments(broken, recovered);
            if (!File.ReadAllBytes(recovered).AsSpan().SequenceEqual(sample.AsSpan(0,33))
                || !File.ReadAllBytes(broken).AsSpan().SequenceEqual(sample))
                throw new InvalidOperationException("分段恢复边界错误");
            try { Dashboard.ExtractFragments(broken, recovered); throw new InvalidOperationException("覆盖已有文件"); }
            catch (IOException) { }
            log.AppendLine("分段录屏恢复：保留完整片段、丢弃截断尾部、保护原文件及已有文件通过");
            var desktop = Path.Combine(folder.FullName, "desktop.json");
            var backup = Path.Combine(folder.FullName, "sample.kapbackup");
            var toolbar = Path.Combine(folder.FullName, "toolbar.json");
            var settings = new DesktopSettings { ApiKey = "fixture-key", Theme = "dark" };
            settings.Save(desktop);
            File.WriteAllText(toolbar, """{"Order":["rect","pen"]}""");
            SettingsBackup.Export(backup, folder.FullName);
            var data = File.ReadAllBytes(backup);
            if (Encoding.UTF8.GetString(data).Contains(settings.ApiKey))
                throw new InvalidOperationException("配置备份含明文凭据");
            (settings with { Theme = "light" }).Save(desktop);
            File.WriteAllText(toolbar, "{}");
            SettingsBackup.Stage(backup, folder.FullName);
            SettingsBackup.ApplyPending(folder.FullName);
            var restored = DesktopSettings.Read(desktop);
            if (restored.Theme != "dark" || restored.ApiKey != settings.ApiKey || !File.ReadAllText(toolbar).Contains("rect"))
                throw new InvalidOperationException("配置或工具栏还原失败");
            SettingsBackup.Stage(Path.Combine(folder.FullName, "previous.kapbackup"), folder.FullName);
            SettingsBackup.ApplyPending(folder.FullName);
            if (DesktopSettings.Read(desktop).Theme != "light" || File.ReadAllText(toolbar) != "{}")
                throw new InvalidOperationException("配置回退失败");
            data[data.Length / 2] ^= 1;
            File.WriteAllBytes(backup, data);
            try
            {
                SettingsBackup.Stage(backup, folder.FullName);
                throw new InvalidOperationException("损坏备份被接受");
            }
            catch (CryptographicException) { }
        }
        finally { folder.Delete(true); }
        if (Dashboard.LatestVersion("""[{"draft":true,"tag_name":"v2.0.0"},{"draft":false,"tag_name":"v1.0.10"},{"draft":false,"tag_name":"v1.0.9"}]""")
            != new Version(1, 0, 10) || !Dashboard.ChangedEndpoint("https://a/v1", "https://b/v1") ||
            Dashboard.ChangedEndpoint("https://a/v1/", "https://a/v1"))
            throw new InvalidOperationException("更新版本或接口地址判断失败");
        log.AppendLine("配置加密备份、工具栏恢复、撤销、损坏拒绝、公开版本比较与接口变更通过");
    }
}
