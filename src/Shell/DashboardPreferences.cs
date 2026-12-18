using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Kakapia;

internal partial class Dashboard
{
    private static readonly Dictionary<string,string> OptionIndex = new()
    {
        ["Regular"]="常规 · 外观 主题 深色 浅色 跟随系统 启动 自启 性能 网络 代理 首页",
        ["Keys"]="快捷键 · 热键 冲突", ["Storage"]="保存与素材 · 目录 格式 临时复制 缓存 搜图",
        ["Capture"]="截图 · 选区 窗口识别 放大镜", ["Recording"]="录屏 · 帧率 画质 声音 高亮 回显 倒计时",
        ["Toolbar"]="截图工具栏 · 更多 排序", ["Services"]="文字识别 · OCR 引擎",
        ["Qr"]="二维码 · 扫码 打开链接", ["TranslationServices"]="翻译服务 · 引擎 分配 备用 测速",
        ["Preferences"]="翻译偏好 · 语言 术语 排版 对照 覆盖", ["Api"]="自定义 API · 模型 密钥",
        ["About"]="关于 · 更新 内存 清理 诊断"
    };
    private void OpenSection(string id)
    {
        ShowPage(Page.Settings, true);
        SwitchSettingsTab(id);
    }
    private void JumpKeys(object sender, MouseButtonEventArgs e) => OpenSection("Keys");
    private void FindOptionChanged(object sender, TextChangedEventArgs e)
    {
        if (settingsRoot == null) return;
        var query = ((TextBox)sender).Text.Trim();
        int count = 0;
        foreach (var (id, name) in OptionIndex)
        {
            bool match = name.Contains(query, StringComparison.OrdinalIgnoreCase);
            if (match) count++;
            SettingsElement<RadioButton>("Nav" + id).Visibility = match ? Visibility.Visible : Visibility.Collapsed;
        }
        SettingsElement<TextBlock>("SavedState").Text = count == 0 ? "无匹配" : "";
    }
    private void FindOptionKey(object sender, KeyEventArgs e)
    {
        var input = (TextBox)sender;
        if (e.Key == Key.Escape) { input.Clear(); e.Handled=true; return; }
        if (e.Key != Key.Enter) return;
        e.Handled=true;
        var key = OptionIndex.FirstOrDefault(i=>i.Value.Contains(input.Text.Trim(),StringComparison.OrdinalIgnoreCase)).Key;
        if (key == null) return;
        input.Clear();
        SwitchSettingsTab(key);
    }
    private readonly DispatcherTimer savedTimer = new() { Interval = TimeSpan.FromSeconds(1.6) };
    internal void NotifySaved()
    {
        if (settingsRoot == null || page != Page.Settings) return;
        SettingsElement<TextBlock>("SavedState").Text = "已保存";
        savedTimer.Stop();
        savedTimer.Tick -= FinishNotice;
        savedTimer.Tick += FinishNotice;
        savedTimer.Start();
    }
    private void FinishNotice(object? sender, EventArgs e)
    {
        savedTimer.Stop();
        if (SettingsElement<TextBlock>("SavedState").Text == "已保存")
            SettingsElement<TextBlock>("SavedState").Text = "";
    }
    private static readonly (int fps, int rate)[] VideoOptions = [(15,4),(30,8),(30,16),(60,32)];
    private void SyncMedia(DesktopSettings s)
    {
        SettingsElement<CheckBox>("OptionWindowRecognition").IsChecked = s.WindowRecognition;
        SettingsElement<CheckBox>("OptionCaptureLens").IsChecked = s.CaptureLens;
        SettingsElement<CheckBox>("OptionRecordSound").IsChecked = s.RecordSound;
        SettingsElement<CheckBox>("OptionRecordCountdown").IsChecked = s.RecordCountdown;
        SettingsElement<CheckBox>("OptionRecordClicks").IsChecked = s.RecordClicks;
        SettingsElement<CheckBox>("OptionRecordKeys").IsChecked = s.RecordKeys;
        SettingsElement<CheckBox>("OptionRecordLens").IsChecked = s.RecordLens;
        for (int i=0;i<VideoOptions.Length;i++)
            SettingsElement<RadioButton>("VideoPreset"+i).IsChecked = VideoOptions[i] == (s.RecordingFps,s.RecordingMbps);
        SettingsElement<TextBlock>("QualitySummary").Text = $"当前 {s.RecordingFps} FPS · {s.RecordingMbps} Mbps，录制前仍可调整。";
    }
    private void PickQuality(object sender, RoutedEventArgs e)
    {
        var (fps, rate) = VideoOptions[int.Parse((string)((RadioButton)sender).Tag)];
        Safely(()=>app.UpdateSettings(app.Settings with { RecordingFps=fps, RecordingMbps=rate }));
        SyncMedia(app.Settings);
    }
    private void SaveMedia(object sender, RoutedEventArgs e)
    {
        bool Read(string key) => SettingsElement<CheckBox>("Option"+key).IsChecked == true;
        Safely(()=>app.UpdateSettings(app.Settings with {
            WindowRecognition=Read("WindowRecognition"),
            CaptureLens=Read("CaptureLens"),
            RecordSound=Read("RecordSound"),
            RecordCountdown=Read("RecordCountdown"),
            RecordClicks=Read("RecordClicks"),
            RecordKeys=Read("RecordKeys"),
            RecordLens=Read("RecordLens")
        }));
        SyncMedia(app.Settings);
    }
    private void ResetMedia(object sender, RoutedEventArgs e)
    {
        var s = app.Settings;
        Safely(()=>app.UpdateSettings((string)((Button)sender).Tag == "Capture"
            ? s with { WindowRecognition=true, CaptureLens=false }
            : s with { RecordingFps=30, RecordingMbps=8, RecordSound=false, RecordCountdown=false,
                RecordKeys=false, RecordClicks=false, RecordLens=false }));
        SyncMedia(app.Settings);
    }
}
