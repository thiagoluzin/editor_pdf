using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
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
    private string? _currentRevisionPath;
    private string? _documentPath;
    private string? ReadableSource => SamePath(SourcePath, _documentPath)
        ? _currentRevisionPath ?? SourcePath : SourcePath;
    private static bool SamePath(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second)) return false;
        try { return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    private readonly IPdfUnprotector _unprotector;
    private readonly IFileDialogService _dialogs;

    private string? _sourcePath;
    private string? _destinationPath;
    private bool _isProtectMode = true;
    private bool _allowPrint = true;
    private bool _allowCopy = true;
    private bool _allowEdit = true;
    private bool _allowFillForms = true;
    private bool _encryptMetadata = true;
    private bool _encryptAttachmentsOnly;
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

    public bool EncryptMetadata
    {
        get => _encryptMetadata;
        set => SetProperty(ref _encryptMetadata, value);
    }

    public bool EncryptAttachmentsOnly
    {
        get => _encryptAttachmentsOnly;
        set => SetProperty(ref _encryptAttachmentsOnly, value);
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

    public void Initialize(string? sourcePath, bool protectMode = true, bool hasUnsavedEdits = false, string? currentRevisionPath = null)
    {
        _currentRevisionPath = currentRevisionPath;
        _documentPath = sourcePath;
        HasUnsavedEdits = hasUnsavedEdits;
        IsProtectMode = protectMode;
        DestinationPath = null;
        SourcePath = sourcePath;
        SuggestDestinationIfNeeded();

        if (!IsQpdfAvailable)
        {
            StatusText = "Atenção: o utilitário qpdf não foi localizado; proteção/remoção indisponível.";
        }
    }

    private sealed record Policy(
        [property: JsonRequired] int Version,
        [property: JsonRequired] bool Use256Bits,
        [property: JsonRequired] bool EncryptMetadata,
        [property: JsonRequired] bool AllowPrint,
        [property: JsonRequired] bool AllowCopy,
        [property: JsonRequired] bool AllowEdit,
        [property: JsonRequired] bool AllowFillForms);

    internal void SavePolicy(string path)
    {
        var policy = new Policy(1, Use256Bits, EncryptMetadata, AllowPrint, AllowCopy, AllowEdit, AllowFillForms);
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".pdfpolitica-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(policy, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
            StatusText = $"Política salva em {Path.GetFileName(path)}.";
        }
        finally { File.Delete(temporary); }
    }

    internal void LoadPolicy(string path)
    {
        using var stream = File.OpenRead(path);
        var policy = JsonSerializer.Deserialize<Policy>(stream);
        if (policy?.Version != 1) throw new InvalidDataException("Versão de política de proteção desconhecida.");
        Use256Bits = policy.Use256Bits;
        EncryptMetadata = policy.EncryptMetadata;
        AllowPrint = policy.AllowPrint;
        AllowCopy = policy.AllowCopy;
        AllowEdit = policy.AllowEdit;
        AllowFillForms = policy.AllowFillForms;
        StatusText = $"Política carregada de {Path.GetFileName(path)}.";
    }

    public async Task<SecurityOperationResult> ProtectAsync(
        string? openPassword,
        string? permissionPassword,
        CancellationToken cancellationToken = default)
    {
        var destination = DestinationPath;
        if (IsBusy) return SecurityOperationResult.Falha(destination ?? "", "Aguarde a operação em andamento.");
        var input = ReadableSource;
        if (string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(SourcePath) || !File.Exists(input))
        {
            var err = SecurityOperationResult.Falha(SourcePath ?? string.Empty, "Escolha um PDF de origem válido.");
            StatusText = err.Mensagem;
            return err;
        }

        if (string.IsNullOrWhiteSpace(destination))
        {
            var err = SecurityOperationResult.Falha(SourcePath, "Escolha o arquivo PDF de destino.");
            StatusText = err.Mensagem;
            return err;
        }

        if (SamePath(SourcePath, destination))
        {
            var err = SecurityOperationResult.Falha(destination, "O arquivo de destino deve ser diferente do arquivo de origem.");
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
                PreencherFormulario: AllowFillForms))
            {
                CriptografarMetadados = EncryptAttachmentsOnly ? false : EncryptMetadata,
                SomenteAnexos = EncryptAttachmentsOnly
            };

        IsBusy = true;
        StatusText = "Aplicando criptografia no PDF...";
        try
        {
            var result = await Task.Run(
                () => _protector.Protect(input, destination, options, cancellationToken),
                cancellationToken).ConfigureAwait(true);

            StatusText = result.Sucesso
                ? $"PDF protegido gravado em \"{result.Arquivo}\"."
                : $"Falha ao proteger: {result.Mensagem}";

            return result;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Erro ao proteger PDF {Arquivo}", SourcePath);
            var err = SecurityOperationResult.Falha(destination, ex.Message);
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
        var destination = DestinationPath;
        if (IsBusy) return SecurityOperationResult.Falha(destination ?? "", "Aguarde a operação em andamento.");
        var input = ReadableSource;
        if (string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(SourcePath) || !File.Exists(input))
        {
            var err = SecurityOperationResult.Falha(SourcePath ?? string.Empty, "Escolha um PDF de origem válido.");
            StatusText = err.Mensagem;
            return err;
        }

        if (string.IsNullOrWhiteSpace(destination))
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

        if (SamePath(SourcePath, destination))
        {
            var err = SecurityOperationResult.Falha(destination, "O arquivo de destino deve ser diferente do arquivo de origem.");
            StatusText = err.Mensagem;
            return err;
        }

        IsBusy = true;
        StatusText = "Removendo senha do PDF...";
        try
        {
            var result = await Task.Run(
                () => _unprotector.RemoverSenha(input, destination, password, cancellationToken),
                cancellationToken).ConfigureAwait(true);

            StatusText = result.Sucesso
                ? $"PDF sem senha gravado em \"{result.Arquivo}\"."
                : $"Falha ao remover senha: {result.Mensagem}";

            return result;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Erro ao remover senha de {Arquivo}", SourcePath);
            var err = SecurityOperationResult.Falha(destination, ex.Message);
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
            SuggestDestinationIfNeeded();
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
