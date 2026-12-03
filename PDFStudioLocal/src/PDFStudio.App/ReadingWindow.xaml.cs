using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PDFStudio.Analysis;
using PDFStudio.App.Services;
using PDFStudio.Rendering;

namespace PDFStudio.App;

public partial class ReadingWindow : Window
{
    private readonly string _path;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private LocalSpeech? _speech;
    private AccessibleReadingPage? _page;
    private bool _busy, _closeRequested, _throughEnd, _paused;
    private string? _voiceError;

    private readonly DocumentHistory? _history;
    private ReadingPreferences _initial;

    internal ReadingWindow(string path, int firstPage, DocumentHistory? history = null)
    {
        InitializeComponent();
        MaxWidth = Math.Max(MinWidth,SystemParameters.WorkArea.Width);
        MaxHeight = Math.Max(MinHeight,SystemParameters.WorkArea.Height);
        SizeChanged += (_,_) => ReadingOptionsScroll.MaxHeight = Math.Max(64,ActualHeight * .38);
        _path = path;
        _history = history;
        _initial = ReadingPreferences.Read(history?.Read().ReadingOptions);
        TypeSize.Value = _initial.TextSize;
        if (history == null) SaveReadingDefaults.Visibility = Visibility.Collapsed;
        if (_initial.Colors != PageReadingColors.Original)
        {
            bool light = _initial.Colors == PageReadingColors.BlackOnWhite;
            Body.Background = light ? Brushes.White : Brushes.Black;
            Body.Foreground = light ? Brushes.Black : _initial.Colors == PageReadingColors.YellowOnBlack ? Brushes.Yellow : Brushes.White;
        }
        Loaded += async (_, _) =>
        {
            try
            {
                _speech = new LocalSpeech();
                if (_speech.DefaultVoice < 0) _voiceError = "O Windows não tem voz local disponível.";
            }
            catch (Exception ex) { _voiceError = "Voz local indisponível. " + ex.Message; }
            SpeechOptions.LoadPreferences(_initial,_speech?.Voices ?? []);
            await OpenPage(Math.Max(1, firstPage));
        };
        _timer.Tick += OnSpeechTick;
        Closing += OnClosing;
        Closed += (_, _) => { _timer.Stop(); _speech?.Dispose(); _lifetime.Dispose(); };
    }

    private void SaveDefaults(object sender,RoutedEventArgs e)
    {
        var current = SpeechOptions.Read(_initial) with { TextSize = (int)TypeSize.Value };
        if (_history?.SetDocumentPreferences(null,null,reading:(_initial,current)) == true)
        {
            _initial = current;
            Status.Text = "Tamanho do texto e opções de voz salvos para a próxima leitura.";
        }
        else Status.Text = "Não foi possível salvar as preferências de leitura.";
    }

    private async Task OpenPage(int number)
    {
        if (_busy) return;
        _busy = true;
        Controls();
        Status.Text = $"Abrindo página {number}…";
        try
        {
            var page = await Task.Run(() => AccessibleReadingPage.Read(_path,number,_lifetime.Token,_initial.ContentOrder));
            if (_closeRequested) return;
            _page = page;
            Body.Text = page.Text;
            Body.ScrollToHome();
            PageLabel.Text = $"Página {number} de {page.Count}";
            Status.Text = page.Text.Length == 0 ? "Página sem texto para leitura. Use o OCR para reconhecer uma digitalização." : page.Order;
            if (_voiceError is not null) Status.Text += " · " + _voiceError;
        }
        catch (OperationCanceledException) when (_closeRequested) { }
        catch (Exception ex) { _throughEnd = false; Status.Text = ex.Message; }
        finally { _busy = false; Controls(); if (_closeRequested) Close(); }
    }

    private void Controls()
    {
        Previous.IsEnabled = !_busy && _page is { Number: > 1 };
        Next.IsEnabled = !_busy && _page is not null && _page.Number < _page.Count;
        Export.IsEnabled = !_busy && _page is not null;
        ReadAll.IsEnabled = !_busy && _page is not null && _speech is { DefaultVoice: >= 0 };
        ReadPage.IsEnabled = ReadAll.IsEnabled && _page!.Text.Length > 0;
        PauseButton.IsEnabled = _timer.IsEnabled;
        StopButton.IsEnabled = _timer.IsEnabled || _throughEnd;
        PauseButton.Content = _paused ? "_Retomar" : "Pau_sar";
    }
    private async void Back(object sender, RoutedEventArgs e) { Stop(); if (_page is { Number: > 1 } page) await OpenPage(page.Number - 1); }
    private async void Forward(object sender, RoutedEventArgs e) { Stop(); if (_page is { } page && page.Number < page.Count) await OpenPage(page.Number + 1); }
    private void StartPage(object sender, RoutedEventArgs e) { Stop(); Speak(); }
    private void StartAll(object sender, RoutedEventArgs e) { Stop(); _throughEnd = true; Speak(); }
    private void StopReading(object sender, RoutedEventArgs e) => Stop();
    private void Speak()
    {
        if (_page is null || _speech is not { DefaultVoice: >= 0 }) return;
        try
        {
            if (_page.Text.Length > 0)
                _speech.Speak(_page.Text,SpeechOptions.VoiceIndex(_speech),(int)SpeechOptions.Rate.Value,
                    (int)SpeechOptions.Tone.Value,(int)SpeechOptions.Volume.Value);
            _timer.Start();
            Status.Text = $"Lendo a página {_page.Number}.";
            Controls();
        }
        catch (Exception ex) { Stop(); Status.Text = ex.Message; }
    }
    private void TogglePause(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_paused) _speech!.Resume(); else _speech!.Pause();
            _paused = !_paused;
            Status.Text = _paused ? "Leitura pausada." : $"Lendo a página {_page!.Number}.";
            Controls();
        }
        catch (Exception ex) { Stop(); Status.Text = ex.Message; }
    }
    private void Stop()
    {
        _throughEnd = false;
        if (_timer.IsEnabled)
        {
            _timer.Stop();
            try { if (_paused) _speech?.Resume(); _speech?.Stop(); }
            catch (Exception ex) { Status.Text = ex.Message; }
        }
        _paused = false;
        Controls();
        if (_page is not null) Status.Text = _page.Order;
    }
    private async void OnSpeechTick(object? sender, EventArgs e)
    {
        if (_paused || _page is null || _speech is null) return;
        try
        {
            if (_page.Text.Length > 0 && !_speech.Finished) return;
            _timer.Stop();
            if (_throughEnd && _page.Number < _page.Count)
            {
                await OpenPage(_page.Number + 1);
                if (!_closeRequested && _throughEnd) Speak();
            }
            else { Stop(); Status.Text = "Leitura concluída."; }
        }
        catch (Exception ex) { Stop(); Status.Text = ex.Message; }
    }
    private async void ExportText(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.SaveFileDialog { Title = "Exportar na ordem de leitura",
            Filter = "Texto UTF-8|*.txt|XML com imagens incorporadas|*.xml|XML sem imagens|*.xml", AddExtension = true };
        if (_busy || picker.ShowDialog(this) != true) return;
        Stop();
        _busy = true;
        Controls();
        Status.Text = "Exportando texto…";
        try
        {
            if (picker.FilterIndex == 1)
                await Task.Run(() => AccessibleReadingPage.ExportText(_path,picker.FileName,_lifetime.Token,_initial.ContentOrder));
            else
            {
                bool includeImages = picker.FilterIndex == 2;
                await Task.Run(() => AccessibleReadingPage.ExportXml(_path,picker.FileName,includeImages,_lifetime.Token,_initial.ContentOrder));
            }
            Status.Text = $"Arquivo salvo em {picker.FileName}.";
        }
        catch (OperationCanceledException) when (_closeRequested) { }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { _busy = false; Controls(); if (_closeRequested) Close(); }
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _closeRequested = true;
        _lifetime.Cancel();
        Stop();
        e.Cancel = _busy;
    }
}
