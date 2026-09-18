using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using PDFStudio.Imaging;

namespace PDFStudio.UI.Viewing;

/// <summary>Um perfil com o rótulo em pt-BR que a interface mostra.</summary>
public sealed record ProfileChoice(PreprocessProfile Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Preview lado a lado (antes/depois) do pré-processamento — S18.
/// </summary>
/// <remarks>
/// <para>
/// O ViewModel não processa nada: manda no <see cref="PreprocessOptions"/> e em
/// <see cref="ImagePreprocessor"/>. Toda a decisão mora no motor
/// (<c>PDFStudio.ImageEngine</c>), que é testável sem WPF.
/// </para>
/// <para>
/// <b>Por que gravar o PNG e converter, em vez de expor o Mat.</b> WPF só
/// entende <c>BitmapSource</c>, e o <c>BitmapSource</c> precisa ser congelado
/// para sair da thread que o criou — daí o <c>Freeze()</c>.
/// </para>
/// <para>
/// <b>Posse do Mat.</b> <see cref="SetSource"/> clona: quem chama pode dispor o
/// dele na hora. Um processamento novo cancela o anterior (trocar de perfil não
/// empilha trabalho).
/// </para>
/// </remarks>
public sealed class ImagePreprocessViewModel : ObservableObject, IDisposable
{
    private Mat? _source;
    private ProfileChoice? _selectedProfile;
    private BitmapSource? _before;
    private BitmapSource? _after;
    private bool _isBusy;
    private string? _error;
    private string? _report;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public ImagePreprocessViewModel()
    {
        ApplyCommand = new AsyncRelayCommand(ApplyAsync, () => _source is not null && !_isBusy);

        // Rótulo em pt-BR aqui, não no XAML: o contrato manda texto de
        // interface em pt-BR e o enum é em inglês (nome de código).
        Profiles = new ObservableCollection<ProfileChoice>(new[]
        {
            new ProfileChoice(PreprocessProfile.Original, "Original (sem alteração)"),
            new ProfileChoice(PreprocessProfile.Scanner, "Scanner (limpo e uniforme)"),
            new ProfileChoice(PreprocessProfile.PhonePhoto, "Foto de celular (sombra/perspectiva)"),
        });
        _selectedProfile = Profiles[1];
    }

    public ObservableCollection<ProfileChoice> Profiles { get; }

    public AsyncRelayCommand ApplyCommand { get; }

    public ProfileChoice? SelectedProfile
    {
        get => _selectedProfile;
        set => SetProperty(ref _selectedProfile, value);
    }

    public BitmapSource? BeforeImage
    {
        get => _before;
        private set => SetProperty(ref _before, value);
    }

    public BitmapSource? AfterImage
    {
        get => _after;
        private set => SetProperty(ref _after, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                ApplyCommand.NotifyCanExecuteChanged();
        }
    }

    public string? ErrorMessage
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    /// <summary>O que o motor detectou/corrigiu (orientação, inclinação).</summary>
    public string? Report
    {
        get => _report;
        private set => SetProperty(ref _report, value);
    }

    /// <summary>Define a imagem de origem (o Mat é clonado).</summary>
    public void SetSource(Mat source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _source?.Dispose();
        _source = source.Clone();
        ErrorMessage = null;
        Report = null;
        ApplyCommand.NotifyCanExecuteChanged();
    }

    public async Task ApplyAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_source is null)
            return;

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _cts.Token;

        var options = PreprocessOptions.FromProfile(_selectedProfile?.Value ?? PreprocessProfile.Original);
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            // Uma única passagem pelo pipeline: ProcessWithReport devolve a
            // imagem E o relatório (processar duas vezes só para ter os dois
            // seria o dobro do trabalho a cada troca de perfil).
            var (before, after, report) = await Task.Run(
                () =>
                {
                    token.ThrowIfCancellationRequested();
                    byte[] beforePng = _source!.ImEncode(".png");

                    var (processed, info) = ImagePreprocessor.ProcessWithReport(_source!, options, token);
                    using (processed)
                    {
                        byte[] afterPng = processed.ImEncode(".png");
                        return (beforePng, afterPng, info);
                    }
                },
                token);

            BeforeImage = ToBitmapSource(before);
            AfterImage = ToBitmapSource(after);
            Report = Describe(report);
        }
        catch (OperationCanceledException)
        {
            // Troca de perfil no meio: não é erro, é o pedido mais recente vencendo.
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _source?.Dispose();
        _source = null;
    }

    private static string Describe(PreprocessReport report)
    {
        var orientation = (int)report.Orientation.Orientation;
        var skew = report.SkewAngle.ToString("F1", CultureInfo.CurrentCulture);
        var perspective = report.PerspectiveCorrected ? "perspectiva corrigida" : "sem correção de perspectiva";
        return string.Create(
            CultureInfo.CurrentCulture,
            $"orientação: {orientation}° · inclinação: {skew}° · {perspective}");
    }

    private static BitmapSource ToBitmapSource(byte[] png)
    {
        using var stream = new MemoryStream(png);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
