using System.Runtime.CompilerServices;

// O projeto de testes precisa exercitar detalhes internos do render
// (por exemplo o calculo do tamanho do pool) sem que eles virem API publica.
[assembly: InternalsVisibleTo("PDFStudio.Tests.Unit")]
