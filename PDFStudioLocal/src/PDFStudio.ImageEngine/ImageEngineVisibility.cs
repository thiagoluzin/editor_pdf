using System.Runtime.CompilerServices;

// Os testes unitários precisam dos helpers internos (ImageStats) para montar
// imagens sintéticas com inclinação/orientação conhecidas.
[assembly: InternalsVisibleTo("PDFStudio.Tests.Unit")]
