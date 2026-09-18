using Serilog;

namespace PDFStudio.Security;

/// <summary>
/// Um fato sobre segurança, registrado no log.
/// </summary>
/// <param name="Operacao">O que foi feito (proteger, remover, inspecionar...).</param>
/// <param name="Arquivo">Sobre qual arquivo.</param>
/// <param name="Sucesso">Se terminou bem.</param>
/// <param name="Detalhe">
/// Complemento já redigido — tipicamente a linha de comando do qpdf depois do
/// <see cref="SecretRedactor"/>.
/// </param>
/// <remarks>
/// <b>O tipo é a garantia.</b> Não existe campo de senha aqui, então "esqueci
/// de não logar a senha" não é um erro possível: o compilador não deixa passar
/// o que não cabe no registro. A definição de pronto "nenhuma senha escrita em
/// log" é satisfeita por construção, e o teste existe para provar que a
/// construção não foi contornada depois.
/// </remarks>
public sealed record SecurityEvent(
    string Operacao,
    string Arquivo,
    bool Sucesso,
    string? Detalhe = null);

/// <summary>Registra fatos de segurança sem nunca registrar a senha.</summary>
public interface ISecurityAudit
{
    /// <summary>Escreve o evento no log.</summary>
    /// <param name="evento">Fato a registrar.</param>
    void Registrar(SecurityEvent evento);
}

/// <inheritdoc cref="ISecurityAudit"/>
/// <remarks>
/// <b>Duplo destino de propósito.</b> Todo evento vai para o Serilog (o arquivo
/// de log que a definição de pronto manda conferir) e, quando existe um
/// <paramref name="destino"/> adicional, também para ele. O segundo existe para
/// o teste capturar as linhas e verificar que nenhuma contém a senha — sem
/// depender de ler o arquivo de log de verdade.
/// </remarks>
public sealed class SecurityAudit : ISecurityAudit
{
    private readonly Action<string>? _destino;

    /// <param name="destino">
    /// Receptor extra das linhas (usado em teste). Nulo: só o Serilog.
    /// </param>
    public SecurityAudit(Action<string>? destino = null)
    {
        _destino = destino;
    }

    /// <inheritdoc />
    public void Registrar(SecurityEvent evento)
    {
        ArgumentNullException.ThrowIfNull(evento);

        var linha = Descrever(evento);

        // O nome do arquivo entra; a senha não tem por onde entrar.
        if (evento.Sucesso)
        {
            Log.Information("{Operacao} em {Arquivo}: ok. {Detalhe}",
                evento.Operacao, evento.Arquivo, evento.Detalhe ?? "-");
        }
        else
        {
            Log.Warning("{Operacao} em {Arquivo}: falhou. {Detalhe}",
                evento.Operacao, evento.Arquivo, evento.Detalhe ?? "-");
        }

        _destino?.Invoke(linha);
    }

    /// <summary>
    /// Formata o evento como uma linha. Pura, para o teste poder comparar.
    /// </summary>
    /// <param name="evento">Fato a descrever.</param>
    /// <returns>Uma linha de log, sempre redigida.</returns>
    public static string Descrever(SecurityEvent evento)
    {
        ArgumentNullException.ThrowIfNull(evento);

        var detalhe = SecretRedactor.Redigir(evento.Detalhe);
        return detalhe.Length == 0
            ? $"{evento.Operacao} {evento.Arquivo} {(evento.Sucesso ? "ok" : "falhou")}"
            : $"{evento.Operacao} {evento.Arquivo} " +
              $"{(evento.Sucesso ? "ok" : "falhou")}: {detalhe}";
    }
}
