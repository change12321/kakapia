using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace Kakapia;

// One playback per window. Keep the stream alive until playback has ended.
internal sealed class ReadAloud(Dispatcher dispatcher)
{
    private MediaPlayer? player;
    private MediaSource? source;
    private IRandomAccessStream? stream;
    private CancellationTokenSource? pending;
    private int generation;
    private dynamic? desktopVoice;
    private DispatcherTimer? completion;

    private bool TryDesktopVoice(string text, string language, Action<string> status)
    {
        var type = Type.GetTypeFromProgID("SAPI.SpVoice");
        if (type == null) return false;
        dynamic voice = Activator.CreateInstance(type)!;
        foreach (dynamic item in voice.GetVoices())
        {
            string hex = item.GetAttribute("Language");
            if (!int.TryParse(hex.Split(';')[0], System.Globalization.NumberStyles.HexNumber, null, out int id)) continue;
            var culture = System.Globalization.CultureInfo.GetCultureInfo(id);
            if (!culture.TwoLetterISOLanguageName.Equals(language.Split('-')[0], StringComparison.OrdinalIgnoreCase)) continue;
            voice.Voice = item;
            desktopVoice = voice;
            voice.Speak(text, 1 | 2 | 16); // asynchronous, purge previous speech, plain text
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            completion = timer;
            timer.Tick += (_, _) =>
            {
                if (timer != completion) return;
                try
                {
                    if (!voice.WaitUntilDone(0)) return;
                    Stop();
                    status("朗读完成");
                }
                catch (Exception) { Stop(); status("Windows 朗读失败，请检查音频设备"); }
            };
            timer.Start();
            status("Windows 本地朗读 · " + culture.Name);
            return true;
        }
        return false;
    }
    internal bool Active => pending != null;

    internal void Stop()
    {
        generation++;
        completion?.Stop();
        completion = null;
        if (desktopVoice != null)
        {
            try { desktopVoice.Speak("", 1 | 2 | 16); }
            catch (Exception) { }
            desktopVoice = null;
        }
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
        player?.Dispose();
        player = null;
        source?.Dispose();
        source = null;
        stream?.Dispose();
        stream = null;
    }

    internal static string Detect(string text)
    {
        if (Regex.IsMatch(text, @"[\u3040-\u30ff]")) return "ja";
        if (Regex.IsMatch(text, @"[\uac00-\ud7af]")) return "ko";
        if (Regex.IsMatch(text, @"\p{IsCyrillic}")) return "ru";
        return Regex.IsMatch(text, @"[\u3400-\u9fff]") ? "zh" : "en";
    }

    internal async void Play(string value, string language, Action<string> status,
        DesktopSettings? dictionary = null, int accent = 0)
    {
        Stop();
        int id = generation;
        string text = value.Trim();
        if (text.Length == 0) { status("没有可朗读的文字"); return; }
        pending = new CancellationTokenSource();
        var token = pending.Token;
        bool online = dictionary != null && accent != 0;
        void Fail()
        {
            if (id != generation) return;
            if (online) Play(text, accent == 1 ? "en-GB" : "en-US", status);
            else { Stop(); status("无法播放，请检查 Windows 语音包和输出设备"); }
        }
        status(online ? "正在获取发音…" : "正在合成语音…");
        try
        {
            string mime;
            if (online)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var url = $"https://dict.youdao.com/dictvoice?audio={Uri.EscapeDataString(text)}&type={accent}";
                var bytes = await Cloud.Client(dictionary!).GetByteArrayAsync(url, timeout.Token);
                if (id != generation) return;
                if (bytes.Length < 128 || (bytes[0] != 0xff && bytes[0] != 'I')) { Fail(); return; }
                stream = new MemoryStream(bytes, writable: false).AsRandomAccessStream();
                mime = "audio/mpeg";
            }
            else
            {
                if (language == "auto") language = Detect(text);
                string prefix = language.Split('-')[0] + "-";
                var voices = SpeechSynthesizer.AllVoices;
                var voice = voices.FirstOrDefault(v => v.Language.Equals(language, StringComparison.OrdinalIgnoreCase))
                    ?? voices.FirstOrDefault(v => v.Language.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                if (voice == null && TryDesktopVoice(text, language, status)) return;
                if (voice == null) { Stop(); status($"请在 Windows 语音设置中安装 {language} 语音包"); return; }
                using var synth = new SpeechSynthesizer { Voice = voice };
                var audio = await synth.SynthesizeTextToStreamAsync(text).AsTask(token);
                if (id != generation) { audio.Dispose(); return; }
                stream = audio;
                mime = audio.ContentType;
            }
            player = new MediaPlayer { AutoPlay = false };
            player.MediaFailed += (_, _) => dispatcher.BeginInvoke(Fail);
            player.MediaEnded += (_, _) => dispatcher.BeginInvoke(() =>
            {
                if (id != generation) return;
                Stop();
                status("朗读完成");
            });
            source = MediaSource.CreateFromStream(stream, mime);
            player.Source = source;
            player.Play();
            status(online ? (accent == 1 ? "英式发音" : "美式发音") : "Windows 本地朗读");
        }
        catch (Exception) { Fail(); }
    }
}
