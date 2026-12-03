using System.Windows.Controls;
using PDFStudio.App.Services;

namespace PDFStudio.App;

public partial class SpeechOptionsControl : UserControl
{
    public SpeechOptionsControl() => InitializeComponent();

    internal void LoadPreferences(ReadingPreferences preferences,IReadOnlyList<SpeechVoice> installed)
    {
        Rate.Value = preferences.Rate;
        Tone.Value = preferences.Tone;
        Volume.Value = preferences.Volume;
        var options = new List<SpeechVoice> { new("","Padrão do Windows") };
        options.AddRange(installed);
        if (!options.Any(v => v.Id == preferences.Voice))
            options.Add(new(preferences.Voice,"Voz salva indisponível (usar padrão do Windows)"));
        Voice.ItemsSource = options;
        Voice.SelectedValue = preferences.Voice;
    }

    internal ReadingPreferences Read(ReadingPreferences preferences) => preferences with {
        Rate = (int)Rate.Value, Tone = (int)Tone.Value, Volume = (int)Volume.Value,
        Voice = Voice.SelectedValue as string ?? preferences.Voice
    };

    internal int VoiceIndex(LocalSpeech speech)
    {
        for (int i=0;i<speech.Voices.Count;i++)
            if (speech.Voices[i].Id == Voice.SelectedValue as string) return i;
        return speech.DefaultVoice;
    }
}
