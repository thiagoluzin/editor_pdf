using System.Runtime.CompilerServices;

// S16a: `LibreOfficeConverter.BuildArguments` e `PrimeiraLinhaUtil` sao as duas
// decisoes que esta sessao tem de medir, e nao sao API publica do produto —
// ninguem de fora precisa montar a linha de comando do soffice nem decidir qual
// linha do stderr e o erro de verdade.
//
//   BuildArguments    -> a INVOCACAO e a unica coisa que podemos errar aqui (o
//                        filtro e escolhido pelo LibreOffice, pelo tipo do
//                        documento), entao a ordem dos argumentos e o contrato.
//   PrimeiraLinhaUtil -> sem isso, o ruido do Python embutido ("Could not find
//                        platform independent libraries", presente em TODA
//                        execucao, inclusive nas que dao certo) seria relatado
//                        ao usuario como o motivo da falha.
//
// Mesmo padrao de `PDFStudio.ImageEngine` (S18), `PDFStudio.LayoutEngine` e
// `PDFStudio.Rendering`.
[assembly: InternalsVisibleTo("PDFStudio.Tests.Unit")]
