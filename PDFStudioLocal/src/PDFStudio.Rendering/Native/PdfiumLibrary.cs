using System.Reflection;
using System.Runtime.InteropServices;

namespace PDFStudio.Rendering.Native;

/// <summary>
/// Carregamento e inicializacao do PDFium.
///
/// O PDFium e uma biblioteca global de processo: precisa ser inicializada
/// uma unica vez. Todo acesso passa por <see cref="EnsureInitialized"/>,
/// que e thread-safe.
/// </summary>
internal static class PdfiumLibrary
{
    /// <summary>
    /// Variavel de escape: permite apontar outro pdfium.dll sem rebuild
    /// (usado em diagnostico e em maquinas sem a pasta native/).
    /// </summary>
    internal const string PathEnvironmentVariable = "PDFSTUDIO_PDFIUM_PATH";

    private const string RelativeDllPath = "native/pdfium/pdfium.dll";
    private const int MaxParentLookup = 8;

    private static readonly object Sync = new();
    private static bool _initialized;

    /// <summary>
    /// Ponto unico de serializacao do PDFium neste processo.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Descoberta da S04 (ressalva R1 da revisao S01-S03).</b> A revisao deixou
    /// em aberto duas opcoes: pool de handles <c>FPDF_DOCUMENT</c> (paralelismo
    /// real) ou fila serializada. Nós <b>medimos</b> e a primeira opcao nao existe:
    /// render simultaneo derruba o processo.
    /// </para>
    /// <para>
    /// Evidencia: 2 documentos em 2 threads (400 renders cada) e 4 documentos em
    /// 4 threads (200 cada) terminam com <c>0xC0000005</c> (access violation)
    /// dentro de <c>FPDF_RenderPageBitmap</c>. Os mesmos casos serializados
    /// passam. Nao e cenario exotico: acontece em poucos segundos.
    /// </para>
    /// <para>
    /// Conclusao: o PDFium nao e thread-safe nem entre documentos distintos —
    /// o estado compartilhado (cache de fontes, modulos internos) e global.
    /// Portanto TODO acesso nativo passa por este gate, inclusive de sessoes
    /// futuras (miniaturas na S05, merge na S16, OCR). Um handle por documento e
    /// um gate por processo e a unica combinacao segura.
    /// </para>
    /// </remarks>
    internal static SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>Inicializa o PDFium (idempotente e thread-safe).</summary>
    internal static void EnsureInitialized()
    {
        lock (Sync)
        {
            if (_initialized)
            {
                return;
            }

            // SetDllImportResolver so pode ser chamado uma vez por assembly.
            try
            {
                NativeLibrary.SetDllImportResolver(typeof(PdfiumLibrary).Assembly, Resolve);
            }
            catch (InvalidOperationException)
            {
                // Ja registrado por outra thread/execucao: seguir sem registrar.
            }

            PdfiumNative.FPDF_InitLibrary();
            _initialized = true;
        }
    }

    /// <summary>
    /// Localiza o pdfium.dll. Ordem:
    /// 1) variavel PDFSTUDIO_PDFIUM_PATH;
    /// 2) native/pdfium/pdfium.dll ao lado do executavel;
    /// 3) mesma pasta relativa procurando ate 8 niveis acima (cobre o caso de
    ///    rodar testes em tests/unit/.../bin/Debug);
    /// 4) null -> deixa o sistema resolver.
    /// </summary>
    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, PdfiumNative.LibraryName, StringComparison.Ordinal))
        {
            return IntPtr.Zero;
        }

        var candidate = FindPdfiumPath();
        return candidate is null ? IntPtr.Zero : NativeLibrary.Load(candidate);
    }

    internal static string? FindPdfiumPath()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(PathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && File.Exists(fromEnvironment))
        {
            return fromEnvironment;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var level = 0; level <= MaxParentLookup && directory is not null; level++)
        {
            var candidate = Path.Combine(directory.FullName, RelativeDllPath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
