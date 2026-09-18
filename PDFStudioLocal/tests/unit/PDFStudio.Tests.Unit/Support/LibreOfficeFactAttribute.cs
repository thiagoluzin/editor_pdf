using PDFStudio.Office;
using Xunit;

namespace PDFStudio.Tests.Unit.Support;

/// <summary>
/// Um <see cref="FactAttribute"/> que só roda onde o LibreOffice está instalado.
/// </summary>
/// <remarks>
/// <b>Por que um atributo e não um <c>if</c> dentro do teste.</b> Um
/// <c>if (!conversor.IsAvailable) return;</c> transforma "não deu para medir"
/// em <b>verde</b> — que é exatamente o tipo de teste que passa por vacuidade.
/// Marcando <c>Skip</c> no próprio atributo, a ausência do LibreOffice aparece
/// no relatório da suíte como <i>ignorado, com motivo</i>, e não como sucesso.
/// </remarks>
public sealed class LibreOfficeFactAttribute : FactAttribute
{
    public LibreOfficeFactAttribute()
    {
        if (!LibreOfficeProbe.Instalado)
        {
            Skip = LibreOfficeProbe.Motivo;
        }
    }
}

/// <summary>Mesma ideia do <see cref="LibreOfficeFactAttribute"/>, para teorias.</summary>
public sealed class LibreOfficeTheoryAttribute : TheoryAttribute
{
    public LibreOfficeTheoryAttribute()
    {
        if (!LibreOfficeProbe.Instalado)
        {
            Skip = LibreOfficeProbe.Motivo;
        }
    }
}

/// <summary>
/// Responde "o LibreOffice existe nesta máquina?" <b>sem abrir processo</b>.
/// </summary>
/// <remarks>
/// O atributo é construído na descoberta da suíte, uma vez por teste marcado:
/// abrir o <c>soffice</c> só para perguntar custaria ~1 s por teste. O
/// <see cref="LibreOfficeConverter.IsAvailable"/> é só um <c>File.Exists</c>.
/// </remarks>
internal static class LibreOfficeProbe
{
    internal const string Motivo =
        "LibreOffice nao instalado nesta maquina (ver docs/INSTALACAO.md).";

    internal static bool Instalado { get; } = new LibreOfficeConverter().IsAvailable;
}
