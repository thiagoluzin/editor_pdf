using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFStudio.App.Services;
using PDFStudio.Security;
using Serilog;

namespace PDFStudio.App.ViewModels;

/// <summary>
/// View-model da janela de proteção e remoção de senha para o PDF atual
/// (ou outro PDF escolhido pelo usuário). Senhas nunca são armazenadas em
/// propriedades do view-model: são passadas apenas no momento da execução.
/// </summary>
public sealed class ProtectPdfViewModel : ObservableObject
{
    private readonly IPdfProtector _protector;
    private readonly IPdfUnprotector _unprotector;
    private readonly IFileDialogService _dialogs;

    private string? _sourcePath;
    private string? _destinationPath;
    private bool _isProtectMode = true;
    private bool _allowPrint = true;
    private bool _allowCopy = true;
    private bool _allowEdit = true;
    private bool _allowFillForms = true;
    private bool _use256Bits = true;
    private bool _hasUnsavedEdits;
    private bool _isBusy;
    private string _statusText = "Escolha os arquivos e defina a senha desejada.";

    public ProtectPdfViewModel(
        IPdfProtector protector,
        IPdfUnprotector unprotector,
        IFileDialogService dialogs)
    {
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(unprotector);
        ArgumentNullException.ThrowIfNull(dialogs);

        _protector = protector;
        _unprotector = unprotector;
        _dialogs = dialogs;

        BrowseSourceCommand = new RelayCommand(BrowseSource, () => !IsBusy);
        BrowseDestinationCommand = new RelayCommand(BrowseDestination, () => !IsBusy);
    }

    public IRelayCommand BrowseSourceCommand { get; }
    public IRelayCommand BrowseDestinationCommand { get; }

    public bool IsQpdfAvailable => _protector.IsAvailable && _unprotector.IsAvailable;

    public string? SourcePath
    {
        get => _sourcePath;
        set
        {
            if (SetProperty(ref _sourcePath, value))
            {
                SuggestDestinationIfNeeded();
                OnPropertyChanged(nameof(SourceSummary));
            }
        }
    }

    public string? DestinationPath
    {
        get => _destinationPath;
        set => SetProperty(ref _destinationPath, value);
    }

    public bool IsProtectMode
    {
        get => _isProtectMode;
        set
        {
            if (SetProperty(ref _isProtectMode, value))
            {
                OnPropertyChanged(nameof(IsUnprotectMode));
                SuggestDestinationIfNeeded(force: true);
                StatusText = value
                    ? "Defina senha de abertura, senha de permissões ou ambas."
                    : "Informe a senha atual do PDF para gravar uma cópia desbloqueada.";
            }
        }
    }

    public bool IsUnprotectMode
    {
        get => !IsProtectMode;
        set => IsProtectMode = !value;
    }

    public bool AllowPrint
    {
        get => _allowPrint;
        set => SetProperty(ref _allowPrint, value);
    }

    public bool AllowCopy
    {
        get => _allowCopy;
        set => SetProperty(ref _allowCopy, value);
    }

    public bool AllowEdit
    {
        get => _allowEdit;
        set => SetProperty(ref _allowEdit, value);
    }

    public bool AllowFillForms
    {
        get => _allowFillForms;
        set => SetProperty(ref _allowFillForms, value);
    }

    public bool Use256Bits
    {
        get => _use256Bits;
        set => SetProperty(ref _use256Bits, value);
    }

    public bool HasUnsavedEdits
    {
        get => _hasUnsavedEdits;
        private set => SetProperty(ref _hasUnsavedEdits, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                BrowseSourceCommand.NotifyCanExecuteChanged();
                BrowseDestinationCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string SourceSummary => string.IsNullOrWhiteSpace(SourcePath)
        ? "Nenhum PDF selecionado."
        : Path.GetFileName(SourcePath);

    public void Initialize(string? sourcePath, bool protectMode = true, bool hasUnsavedEdits = false)
    {
        HasUnsavedEdits = hasUnsavedEdits;
        IsProtectMode = protectMode;
        DestinationPath = null;
        SourcePath = sourcePath;

        if (!IsQpdfAvailable)
        {
            StatusText = "Atenção: o utilitário qpdf não foi localizado; proteção/remoção indisponível.";
        }
    }

    public async Task<SecurityOperationResult> ProtectAsync(
        string? openPassword,
        string? permissionPassword,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(SourcePath) || !File.Exists(SourcePath))
        {
            var err = SecurityOperationResult.Falha(SourcePath ?? string.Empty, "Escolha um PDF de origem válido.");
            StatusText = err.Mensagem;
            return err;
        }

        if (string.IsNullOrWhiteSpace(DestinationPath))
        {
            var err = SecurityOperationResult.Falha(SourcePath, "Escolha o arquivo PDF de destino.");
            StatusText = err.Mensagem;
            return err;
        }

        if (string.Equals(Path.GetFullPath(SourcePath), Path.GetFullPath(DestinationPath), StringComparison.OrdinalIgnoreCase))
        {
            var err = SecurityOperationResult.Falha(DestinationPath, "O arquivo de destino deve ser diferente do arquivo de origem.");
            StatusText = err.Mensagem;
            return err;
        }

        var options = new ProtectionOptions(
            SenhaAbertura: string.IsNullOrWhiteSpace(openPassword) ? null : openPassword,
            SenhaPermissao: string.IsNullOrWhiteSpace(permissionPassword) ? null : permissionPassword,
            Bits: Use256Bits ? 256 : 128,
            Permissoes: new PdfPermissions(
                Imprimir: AllowPrint,
                Copiar: AllowCopy,
                Editar: AllowEdit,
                PreencherFormulario: AllowFillForms));

        IsBusy = true;
        StatusText = "Aplicando criptografia no PDF...";
        try
        {
            var result = await Task.Run(
                () => _protector.Protect(SourcePath, DestinationPath, options, cancellationToken),
                cancellationToken).ConfigureAwait(true);

            StatusText = result.Sucesso
                ? $"PDF protegido gravado em \"{result.Arquivo}\"."
                : $"Falha ao proteger: {result.Mensagem}";

            return result;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Erro ao proteger PDF {Arquivo}", SourcePath);
            var err = SecurityOperationResult.Falha(DestinationPath, ex.Message);
            StatusText = $"Erro ao proteger: {ex.Message}";
            return err;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<SecurityOperationResult> UnprotectAsync(
        string password,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(SourcePath) || !File.Exists(SourcePath))
        {
            var err = SecurityOperationResult.Falha(SourcePath ?? string.Empty, "Escolha um PDF de origem válido.");
            StatusText = err.Mensagem;
            return err;
        }

        if (string.IsNullOrWhiteSpace(DestinationPath))
        {
            var err = SecurityOperationResult.Falha(SourcePath, "Escolha o arquivo PDF de destino.");
            StatusText = err.Mensagem;
            return err;
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            var err = SecurityOperationResult.Falha(SourcePath, "Informe a senha atual do PDF.");
            StatusText = err.Mensagem;
            return err;
        }

        if (string.Equals(Path.GetFullPath(SourcePath), Path.GetFullPath(DestinationPath), StringComparison.OrdinalIgnoreCase))
        {
            var err = SecurityOperationResult.Falha(DestinationPath, "O arquivo de destino deve ser diferente do arquivo de origem.");
            StatusText = err.Mensagem;
            return err;
        }

        IsBusy = true;
        StatusText = "Removendo senha do PDF...";
        try
        {
            var result = await Task.Run(
                () => _unprotector.RemoverSenha(SourcePath, DestinationPath, password, cancellationToken),
                cancellationToken).ConfigureAwait(true);

            StatusText = result.Sucesso
                ? $"PDF sem senha gravado em \"{result.Arquivo}\"."
                : $"Falha ao remover senha: {result.Mensagem}";

            return result;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Erro ao remover senha de {Arquivo}", SourcePath);
            var err = SecurityOperationResult.Falha(DestinationPath, ex.Message);
            StatusText = $"Erro ao remover senha: {ex.Message}";
            return err;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void BrowseSource()
    {
        var chosen = _dialogs.OpenPdf();
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            DestinationPath = null;
            SourcePath = chosen;
            HasUnsavedEdits = false;
        }
    }

    private void BrowseDestination()
    {
        var chosen = _dialogs.SavePdfAs(DestinationPath ?? SourcePath);
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            DestinationPath = chosen;
        }
    }

    private void SuggestDestinationIfNeeded(bool force = false)
    {
        if (string.IsNullOrWhiteSpace(SourcePath))
        {
            return;
        }

        if (!force && !string.IsNullOrWhiteSpace(DestinationPath))
        {
            return;
        }

        var dir = Path.GetDirectoryName(SourcePath) ?? string.Empty;
        var baseName = Path.GetFileNameWithoutExtension(SourcePath);
        var suffix = IsProtectMode ? "_protegido.pdf" : "_sem_senha.pdf";
        DestinationPath = Path.Combine(dir, baseName + suffix);
    }
}
