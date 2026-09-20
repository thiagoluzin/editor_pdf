using Xunit;

namespace PDFStudio.Tests.Unit.Imaging;

/// <summary>
/// Agrupa os testes do ImageEngine (S18) numa unica colecao, serializada.
/// </summary>
/// <remarks>
/// <b>Por que serializar.</b> <c>Processa_50_paginas_sem_estourar_memoria</c>
/// mede o crescimento do <b>working set do processo inteiro</b> numa janela de
/// 50 iteracoes. Solto em colecao paralela, testes vizinhos (bitmaps de ~33 MB
/// do OCR, Mats do OpenCV) alocam DENTRO da janela e estouram os 256 MB sem
/// vazamento nenhum — a 4a ocorrencia da familia "a medicao nao e hermetica"
/// (S10a: tempo; S11ba: tempo; S17: tempo; aqui: memoria). Passa 5/5 isolado;
/// a falha da suíte era influxo de vizinhos, nao defeito.
/// </remarks>
/// <para>
/// <b>Por que nao afrouxar a margem.</b> Os 256 MB sao a definicao de "sem Mat
/// vazado" da S18 (~1,2 MB por pagina processada); amplia-los para caber o
/// paralelismo esconderia um vazamento real dezenas de vezes maior. O custo
/// tem de ficar com quem chegou depois — o mesmo principio da OcrCollection./// </para>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ImageEngineCollection
{
    public const string Name = "ImageEngine (S18)";
}
