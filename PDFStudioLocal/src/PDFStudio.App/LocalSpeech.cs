using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;

namespace PDFStudio.App;

internal sealed record SpeechVoice(string Id,string Name);

internal sealed class LocalSpeech : IDisposable
{
    private readonly dynamic _voice;
    private readonly dynamic _tokens;
    public IReadOnlyList<SpeechVoice> Voices { get; }
    public int DefaultVoice { get; } = -1;
    public bool Finished => _voice.WaitUntilDone(0);

    public LocalSpeech()
    {
        _voice = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice", true)!)!;
        try
        {
            _tokens = _voice.GetVoices();
            var names = new List<SpeechVoice>();
            if ((int)_tokens.Count == 0) { Voices = names; return; }
            dynamic preferred = _voice.Voice;
            string id;
            try { id = preferred.Id; } finally { Marshal.ReleaseComObject(preferred); }
            for (int i = 0; i < (int)_tokens.Count; i++)
            {
                dynamic item = _tokens.Item(i);
                try
                {
                    names.Add(new((string)item.Id,(string)item.GetDescription()));
                    if ((string)item.Id == id) DefaultVoice = i;
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            Voices = names;
            if (DefaultVoice < 0) DefaultVoice = 0;
        }
        catch { Dispose(); throw; }
    }

    public void Speak(string text, int voice, int speed, int pitch, int volume)
    {
        dynamic item = _tokens.Item(voice);
        try { _voice.Voice = item; } finally { Marshal.ReleaseComObject(item); }
        _voice.Rate = Math.Clamp(speed, -10, 10);
        _voice.Volume = Math.Clamp(volume, 0, 100);
        if (pitch == 0) { _voice.Speak(text, 1 | 2 | 16); return; }
        var plain = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
            if (rune.Value is 9 or 10 or 13 or (>= 32 and <= 0xD7FF) or (>= 0xE000 and <= 0xFFFD) or >= 0x10000)
                plain.Append(rune);
        string value = Math.Clamp(pitch, -10, 10).ToString(CultureInfo.InvariantCulture);
        _voice.Speak($"<pitch absmiddle=\"{value}\">{SecurityElement.Escape(plain.ToString())}</pitch>", 1 | 2 | 8 | 128);
    }
    public void Pause() => _voice.Pause();
    public void Resume() => _voice.Resume();
    public void Stop() => _voice.Speak("", 1 | 2 | 16);
    internal void SetAudioStream(object stream) => _voice.AudioOutputStream = stream;

    internal bool TrySynthesizeToWav(string text, string wavPath)
    {
        try
        {
            var streamType = Type.GetTypeFromProgID("SAPI.SpFileStream", throwOnError: false);
            if (streamType is null || Voices.Count == 0) return false;
            dynamic? fileStream = Activator.CreateInstance(streamType);
            if (fileStream is null) return false;
            try
            {
                fileStream.Open(wavPath, 3, false);
                _voice.AudioOutputStream = fileStream;
                _voice.Speak(text, 0);
                fileStream.Close();
                return File.Exists(wavPath) && new FileInfo(wavPath).Length > 44;
            }
            finally
            {
                _voice.AudioOutputStream = null;
                Marshal.ReleaseComObject(fileStream);
            }
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_tokens is not null) Marshal.ReleaseComObject(_tokens);
        Marshal.ReleaseComObject(_voice);
    }
}
