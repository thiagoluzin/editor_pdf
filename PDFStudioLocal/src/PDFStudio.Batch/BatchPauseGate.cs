namespace PDFStudio.Batch;

/// <summary>
/// Segura e libera os itens de um lote em andamento.
/// </summary>
/// <remarks>
/// <para>
/// <b>A pausa vale ENTRE arquivos, nunca no meio de um.</b> Interromper uma
/// compressão pela metade deixaria o temporário e a sessão de PDFium em estado
/// imprevisível — é o mesmo motivo pelo qual o cancelamento da S19 é verificado
/// entre páginas e não durante a inferência. O arquivo em curso termina; os que
/// ainda não começaram esperam.
/// </para>
/// <para>
/// <b>Pausar não é cancelar.</b> O lote continua vivo, o que já saiu está
/// gravado e retomar continua de onde parou. Se os dois fossem a mesma coisa, o
/// usuário que pausa para atender o telefone perderia a fila inteira — e é
/// exatamente o que ele faria, porque "pausar" promete que nada se perde.
/// </para>
/// <para>
/// Fica no motor, e não na tela, porque <b>a única parte difícil é o estado
/// compartilhado</b>: quem pausa é a thread da interface, quem espera são as
/// threads do <see cref="BatchRunner"/>. Na tela, isso seria lógica sem teste.
/// </para>
/// </remarks>
public sealed class BatchPauseGate
{
    private readonly object _trava = new();

    /// <summary>Portão fechado, ou nulo quando o lote está correndo.</summary>
    private TaskCompletionSource? _portao;

    /// <summary>Se o lote está parado esperando o usuário mandar continuar.</summary>
    public bool EstaPausado
    {
        get
        {
            lock (_trava)
            {
                return _portao is not null;
            }
        }
    }

    /// <summary>
    /// Fecha o portão. Quem ainda não começou espera; quem está no meio termina.
    /// </summary>
    public void Pausar()
    {
        lock (_trava)
        {
            // `??=` e nao `=`: pausar duas vezes tem de ser inofensivo. Criar um
            // portao NOVO aqui deixaria os itens que ja esperavam presos no
            // antigo, e o `Retomar` seguinte so abriria a porta nova — um
            // travamento permanente causado por dois cliques.
            _portao ??= new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Abre o portão e libera quem estava esperando.</summary>
    public void Retomar()
    {
        TaskCompletionSource? portao;

        lock (_trava)
        {
            portao = _portao;
            _portao = null;
        }

        // Fora da trava: `TrySetResult` dispara as continuacoes, e uma delas
        // pode voltar a chamar `Pausar`/`Retomar`. Fazer isso dentro do lock
        // seria um deadlock esperando o momento certo.
        portao?.TrySetResult();
    }

    /// <summary>
    /// Espera enquanto estiver pausado; volta na hora se não estiver.
    /// </summary>
    public async Task EsperarAsync(CancellationToken ct = default)
    {
        Task espera;

        lock (_trava)
        {
            espera = _portao?.Task ?? Task.CompletedTask;
        }

        if (!espera.IsCompleted)
        {
            await espera.WaitAsync(ct).ConfigureAwait(false);
        }
    }
}
