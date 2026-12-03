using PDFStudio.Core;
using SkiaSharp;

namespace PDFStudio.Rendering;

/// <summary>
/// Cache de miniaturas em disco: <c>%LOCALAPPDATA%\PDFStudioLocal\cache\thumbs\{chave}.pack</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Um arquivo por documento, nao um por pagina.</b> Motivo medido na S05:
/// criar um arquivo pequeno custa ~20 ms nesta maquina (verificacao de antivirus
/// na criacao) e renomear custa outros ~20 ms. Em 500 paginas, um PNG por pagina
/// gastaria ~22 segundos so em sistema de arquivos — contra 27 ms de render das
/// 120 paginas medidas. O gargalo era o disco, nao o PDFium.
/// </para>
/// <para>
/// O formato e um log de registros append-only:
/// </para>
/// <code>
///   "PSTH" | pageIndex (int32) | length (int32) | payload (length bytes)
/// </code>
/// <para>
/// Um registro final truncado (queda de energia, processo morto) e ignorado: o
/// leitor para no primeiro cabecalho invalido. Nao ha indice separado para
/// manter sincronizado — o indice e montado em memoria na abertura, percorrendo
/// o arquivo uma unica vez (alguns MB no pior caso).
/// </para>
/// </remarks>
public sealed class ThumbnailDiskCache : IDisposable
{
    /// <summary>Qualidade do PNG. Miniatura nao precisa de 100.</summary>
    private const int PngQuality = 80;

    /// <summary>"PSTH" em little-endian.</summary>
    private const uint RecordMagic = 0x48545350;

    private const int HeaderSize = 12;

    private readonly string _root;
    private readonly Dictionary<string, DocumentStore> _stores = new();
    private readonly object _sync = new();
    private bool _disposed;

    public ThumbnailDiskCache(string? root = null)
    {
        _root = root ?? AppPaths.ThumbnailsDirectory;
    }

    public string Root => _root;

    /// <summary>Caminho do pacote de um documento.</summary>
    public string GetPath(string contentKey) => Path.Combine(_root, contentKey + ".pack");

    /// <summary>
    /// Le a miniatura pronta. Devolve <c>null</c> quando ainda nao existe —
    /// nesse caso quem chama renderiza.
    /// </summary>
    public byte[]? TryGet(string contentKey, int pageIndex)
    {
        lock (_sync)
        {
            try { return GetStore(contentKey).TryGet(pageIndex); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>
    /// Grava a miniatura. Falha de disco aqui nao e fatal: no maximo o cache
    /// nao aproveita na proxima abertura.
    /// </summary>
    public bool TryPut(string contentKey, int pageIndex, SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, PngQuality);

        lock (_sync)
        {
            try { return data is not null && GetStore(contentKey).Put(pageIndex, data.AsSpan()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>Apaga as miniaturas de um documento.</summary>
    public void Clear(string contentKey)
    {
        lock (_sync)
        {
            if (_stores.Remove(contentKey, out var store))
            {
                store.Dispose();
            }
        }

        try
        {
            File.Delete(GetPath(contentKey));
        }
        catch (IOException ex)
        {
            Serilog.Log.Warning(ex, "Nao foi possivel apagar as miniaturas de {Chave}.", contentKey);
        }
    }

    /// <summary>
    /// Escala que faz a pagina caber na largura pedida. Miniatura e sempre
    /// proporcional — nao ha deformacao.
    /// </summary>
    public static double ScaleFor(PDFStudio.Core.Pdf.PdfSize pageSize, double targetWidth)
    {
        if (pageSize.Width <= 0)
        {
            return 0.15;
        }

        // 0.15 e a ordem de grandeza que a S05 pede; o teto evita ampliar
        // paginas pequenas (um cartao de visita viraria um gigante).
        return Math.Min(0.5, targetWidth / pageSize.Width);
    }

    private DocumentStore GetStore(string contentKey)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_stores.TryGetValue(contentKey, out var store))
            {
                Directory.CreateDirectory(_root);
                store = new DocumentStore(GetPath(contentKey));
                _stores[contentKey] = store;
            }

            return store;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            foreach (var store in _stores.Values)
            {
                store.Dispose();
            }

            _stores.Clear();
        }
    }

    /// <summary>
    /// Pacote de um unico documento: um FileStream aberto, um indice em memoria.
    /// Todas as operacoes sao serializadas — so o viewModel das miniaturas usa.
    /// </summary>
    private sealed class DocumentStore : IDisposable
    {
        private readonly FileStream _stream;
        private readonly Dictionary<int, (long Offset, int Length)> _index = new();
        private long _end;

        internal DocumentStore(string path)
        {
            try { _stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); }
            catch (IOException) { _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); }
            try { Scan(); }
            catch { _stream.Dispose(); throw; }
        }

        private void Scan()
        {
            _stream.Position = _end;
            var header = new byte[HeaderSize];

            while (true)
            {
                var position = _stream.Position;
                if (_stream.Read(header, 0, HeaderSize) != HeaderSize)
                {
                    break;
                }

                var magic = BitConverter.ToUInt32(header, 0);
                var pageIndex = BitConverter.ToInt32(header, 4);
                var length = BitConverter.ToInt32(header, 8);

                // Cabecalho invalido = fim util do arquivo (registro truncado
                // na ultima gravacao). Paramos aqui em vez de continuar lendo
                // lixo.
                if (magic != RecordMagic || length <= 0 || length > 16 * 1024 * 1024)
                {
                    break;
                }

                if (position + HeaderSize + length > _stream.Length)
                {
                    break;
                }

                // Republicacao de uma pagina: a ultima versao vale.
                _index[pageIndex] = (position + HeaderSize, length);
                _end = position + HeaderSize + length;
                _stream.Position = _end;
            }

            // Trunca qualquer sobra corrompida para o arquivo voltar a crescer limpo.
            if (_stream.CanWrite && _stream.Length != _end) _stream.SetLength(_end);
        }

        internal byte[]? TryGet(int pageIndex)
        {
            if (!_stream.CanWrite && _stream.Length > _end) Scan();
            if (!_index.TryGetValue(pageIndex, out var entry))
            {
                return null;
            }

            var buffer = new byte[entry.Length];
            _stream.Position = entry.Offset;
            _stream.ReadExactly(buffer);
            return buffer;
        }

        internal bool Put(int pageIndex, ReadOnlySpan<byte> payload)
        {
            if (!_stream.CanWrite) return false;
            try
            {
                _stream.Position = _end;

                Span<byte> header = stackalloc byte[HeaderSize];
                BitConverter.TryWriteBytes(header, RecordMagic);
                BitConverter.TryWriteBytes(header[4..], pageIndex);
                BitConverter.TryWriteBytes(header[8..], payload.Length);

                _stream.Write(header);
                _stream.Write(payload);
                _stream.Flush();

                var offset = _end + HeaderSize;
                _index[pageIndex] = (offset, payload.Length);
                _end = _stream.Position;
                return true;
            }
            catch (IOException ex)
            {
                Serilog.Log.Warning(ex, "Falha ao gravar a miniatura da pagina {Pagina}.", pageIndex + 1);

                // O arquivo pode estar em estado inconsistente: rele a partir
                // do disco na proxima operacao.
                _stream.Position = 0;
                Scan();
                return false;
            }
        }

        public void Dispose() => _stream.Dispose();
    }
}
