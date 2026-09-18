namespace PDFStudio.Core.Pdf;

/// <summary>
/// Base das falhas de leitura de PDF.
/// O codigo nativo (PDFium) reporta erro por um enum; a camada de render
/// traduz esse codigo para uma destas excecoes tipadas.
/// </summary>
public class PdfException : Exception
{
    public PdfException(string message) : base(message) { }

    public PdfException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// O PDF exige senha e a senha nao foi informada (ou esta incorreta).
/// Nunca tentamos burlar protecao: apenas avisamos quem chamou.
/// </summary>
public sealed class PdfPasswordException : PdfException
{
    public PdfPasswordException(string message) : base(message) { }

    public PdfPasswordException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// O arquivo nao e um PDF valido, esta truncado, com xref quebrado ou ilegivel.
/// </summary>
public sealed class PdfCorruptedException : PdfException
{
    public PdfCorruptedException(string message) : base(message) { }

    public PdfCorruptedException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// O PDF usa um recurso que nao suportamos (ex.: esquema de seguranca
/// desconhecido, pagina que nao pode ser carregada).
/// </summary>
public sealed class PdfUnsupportedException : PdfException
{
    public PdfUnsupportedException(string message) : base(message) { }

    public PdfUnsupportedException(string message, Exception innerException) : base(message, innerException) { }
}
