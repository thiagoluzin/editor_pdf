using System.Runtime.CompilerServices;

// Os testes precisam ver o que e interno de proposito: `LineBuilder`,
// `TableDetector`, `ColumnDetector` e `ParagraphBuilder` sao as decisoes que a
// sessao tem de medir, e elas nao sao API publica do produto. Mesmo padrao de
// `PDFStudio.ImageEngine` (S18) e `PDFStudio.Rendering`.
[assembly: InternalsVisibleTo("PDFStudio.Tests.Unit")]
