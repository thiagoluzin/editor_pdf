using System.Windows;
using System.Windows.Controls;

namespace PDFStudio.App;

public partial class UserGuideWindow : Window
{
    public sealed record GuideChapter(string Title, string Summary, string Body);

    private static readonly IReadOnlyList<GuideChapter> BuiltInChapters =
    [
        new("1. Primeiros passos e navegação",
            "Abertura, abas, miniaturas, histórico e pesquisa",
            """
            • Abra documentos por Arquivo → Abrir (Ctrl+O), arrastando arquivos para a janela ou criando novas abas (Ctrl+T).
            • Use Ctrl+F para localizar texto na página, Ctrl+Shift+F para pesquisar em uma pasta inteira com suporte a subpastas e índice booleano local, e Alt+Seta Esquerda/Direita para percorrer o histórico de visualização.
            • Em Exibir, alterne entre página única, contínua, duas páginas lado a lado, Modo de leitura e Apresentação em tela cheia.
            """),
        new("2. Edição de texto, imagens e páginas",
            "Editar PDF, alinhar objetos, recortar, inserir e organizar",
            """
            • Ative Editar PDF para alterar palavras e parágrafos preservando fontes e larguras originais, redimensionar caixas ou arrastar trechos entre páginas.
            • Use Inserir texto / imagem para acrescentar novos blocos e Página / Organizar para girar, excluir, reordenar, extrair, numerar (Bates), inserir de arquivo/scanner/área de transferência e recortar páginas.
            • Ctrl+Z e Ctrl+Y desfazem e refazem todas as edições em pilha unificada.
            """),
        new("3. Comentários e revisão colaborativa",
            "Destaques, notas adesivas, carimbos, tinta, linhas conectoras e comparação",
            """
            • Em Comentários → Anotar na página, crie destaques, sublinhados, tachados, notas, caixas de texto, retângulos, desenho à mão livre e carimbos da biblioteca local.
            • Ative Balão / Mostrar linhas conectoras para abrir e reposicionar janelas de comentário ligadas às marcações.
            • Use Comparar com outro PDF para inspecionar diferenças visuais e textuais página a página, ou Migrar comentários da versão anterior.
            """),
        new("4. Formulários e preenchimento rápido",
            "AcroForm, texto formatado, códigos de barras, validação e achatamento",
            """
            • Preencha campos de texto, caixas de seleção, listas e menus suspensos diretamente sobre a página ou no painel Formulários.
            • Use Preparar formulário para detectar e criar novos campos interativos, ações de visibilidade, mudança de seleção e códigos de barras 2D (QR Code, PDF417 e Data Matrix).
            • Para documentos digitalizados sem campos, utilize Preencher e assinar (Fill & Sign).
            """),
        new("5. Assinaturas digitais, PAdES B-T e carimbo de tempo",
            "PFX, repositório Windows, verificação temporal e limpeza",
            """
            • Assine PDFs em PAdES (CAdES destacado) ou PKCS#7 clássico usando certificados A1 (.pfx) ou do repositório do Windows (A1/A3).
            • Configure servidores de carimbo de tempo RFC 3161 em Editar → Preferências de documentos → Assinaturas e ative Incluir carimbo de tempo (PAdES B-T).
            • Em Segurança → Revisões assinadas, compare revisões assinadas e altere a data de verificação (Hora atual, Carimbo do tempo, Hora da assinatura ou Data personalizada), ou limpe campos assinados sem alterar o original até salvar uma cópia.
            """),
        new("6. Segurança, tarjas e Exibição Protegida",
            "Criptografia, tarjas irreversíveis, anexos seguros e proteção de origem",
            """
            • Proteja arquivos com senha AES, remova dados ocultos antes de fechar ou enviar por e-mail e aplique tarjas permanentes (que removem texto subjacente e queimam pixels em imagens).
            • Anexos potencialmente perigosos (.exe, .bat, .ps1, scripts) são bloqueados por padrão.
            • Arquivos marcados como vindos da internet (:Zone.Identifier) abrem no Modo de exibição protegida, bloqueando edição, links externos e anexos até Habilitar recursos ou Confiar nesta pasta.
            """),
        new("7. Acessibilidade, OCR e conformidade (PDF/A e PDF/UA)",
            "Tags, ordem de leitura, voz local, OCR offline e veraPDF",
            """
            • Use Acessibilidade → Tornar acessível ou o editor de Tags e Ordem de Leitura para marcar títulos, parágrafos, imagens (texto alternativo), tabelas e artefatos decorativos.
            • Leia o documento em voz alta com vozes instaladas no Windows (Ctrl+Shift+Y) ou reconheça páginas digitalizadas offline com OCR local.
            • Valide PDF/A e PDF/UA localmente com o veraPDF integrado.
            """),
        new("8. Pré-impressão, cores e otimização",
            "Separações CMYK, prévia de saída, transparências, camadas e PDF/X",
            """
            • Inspecione cobertura total de tinta, sobreimpressão, preto composto e separe chapas TIFF CMYK/Spot em Segurança → Prévia de saída.
            • Configure perfis de trabalho e intenção de renderização em Preferências → Cores, valide PDF/X-1a/X-3/X-4, achate transparências para PDF 1.3 (Prévia e achatamento de transparências) e descarte camadas OCG ocultas em Camadas do PDF.
            """),
        new("9. Automação e Assistente Local Offline",
            "Ações guiadas em lote e resumo com citações clicáveis",
            """
            • Em Automação → Ações em vários PDFs, execute e personalize sequências guiadas (OCR, compressão, Bates, assinatura de marca d'água, PDF/A-2b, web linearizada, acessibilidade) sobre pastas ou listas de arquivos.
            • No painel Assistente Local, gere resumos extrativos ou faça perguntas sobre o documento aberto para navegar diretamente até a página citada.
            """)
    ];

    private readonly IReadOnlyList<ShortcutListWindow.Row> _shortcuts;

    internal UserGuideWindow(IReadOnlyList<ShortcutListWindow.Row> shortcuts)
    {
        _shortcuts = shortcuts;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * 0.94);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.92);
        ApplyFilter(string.Empty);
        Loaded += (_, _) => GuideFilterBox.Focus();
    }

    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        if (GuideChaptersList is null || GuideShortcutsList is null) return;
        ApplyFilter(GuideFilterBox.Text.Trim());
    }

    private void ChapterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ChapterContentText is null) return;
        ChapterContentText.Text = GuideChaptersList.SelectedItem is GuideChapter ch
            ? $"{ch.Title}\n{ch.Summary}\n\n{ch.Body.Trim()}"
            : "Nenhum capítulo encontrado para o filtro atual.";
    }

    private void ApplyFilter(string query)
    {
        var chapters = string.IsNullOrEmpty(query)
            ? BuiltInChapters
            : BuiltInChapters.Where(c =>
                c.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                c.Summary.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                c.Body.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        GuideChaptersList.ItemsSource = chapters;
        if (chapters.Count > 0) GuideChaptersList.SelectedIndex = 0;
        else ChapterContentText.Text = "Nenhum capítulo corresponde ao termo digitado.";

        GuideShortcutsList.ItemsSource = string.IsNullOrEmpty(query)
            ? _shortcuts
            : _shortcuts.Where(r =>
                r.Action.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                r.Keys.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Section.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
    }
}
