using System.Diagnostics;
using System.Globalization;
using System.Text;
using PDFStudio.Analysis;
using PDFStudio.Core.Editing;
using PDFStudio.Core.Editing.Commands;
using Xunit.Abstractions;

namespace PDFStudio.Tests.Unit.Editing;

/// <summary>
/// S15 — Page Manager.
/// </summary>
/// <remarks>
/// <para>
/// <b>O terreno foi medido antes de escrever o codigo</b> (registrado em
/// <c>SESSOES/S15_PageManager.md</c>): nenhum PDF do corpus tem mais de uma
/// pagina nem <c>/Outlines</c>, entao todo caso multipagina usa
/// <see cref="Support.LargePdfFactory"/> ou um sintetico construido aqui.
/// </para>
/// <para>
/// A ordem depois de gravar e conferida <b>por leitura do arquivo salvo</b>
/// (PdfPig, via <see cref="PdfAnalyzer"/>), nao por inspecao do plano: um plano
/// correto gravado no lugar errado passaria em tudo o mais.
/// </para>
/// </remarks>
public sealed class S15PageManagerTests(ITestOutputHelper output)
{
    private static readonly Encoding Latin1 = Encoding.Latin1;

    // ==================================================================
    //  PageSequence — o estado da sessao
    // ==================================================================

    [Fact]
    public void Mover_uma_pagina_muda_a_ordem_visivel()
    {
        var sequence = new PageSequence(5);
        var id = sequence.All[4].Id;   // ultima pagina

        sequence.ApplyMove(id, 0);

        Assert.Equal(id, sequence.Visible[0].Id);
        Assert.Equal(5, sequence.VisibleCount);
    }

    [Fact]
    public void Excluir_marca_em_vez_de_remover_e_undo_devolve_a_posicao()
    {
        var sequence = new PageSequence(4);
        var victim = sequence.All[1].Id;

        var command = new DeletePageCommand(sequence, [victim]);
        command.Execute();

        Assert.Equal(3, sequence.VisibleCount);
        Assert.DoesNotContain(victim, sequence.Visible.Select(e => e.Id));

        command.Undo();

        // O DoD pede posicao exata — e o id tem de ser o mesmo objeto de antes.
        Assert.Equal(4, sequence.VisibleCount);
        Assert.Equal(victim, sequence.Visible[1].Id);
        Assert.False(sequence.ById(victim)!.IsDeleted);
    }

    [Fact]
    public void Girar_quatro_voltas_volta_ao_delta_zero()
    {
        var sequence = new PageSequence(1);
        var id = sequence.All[0].Id;

        for (var i = 0; i < 4; i++)
        {
            sequence.ApplyRotate([id], 1);
        }

        Assert.Equal(0, sequence.ById(id)!.RotationDelta);
        Assert.False(sequence.HasChanges);
    }

    [Fact]
    public void Girar_tres_voltas_e_o_mesmo_que_uma_para_tras()
    {
        var a = new PageSequence(1);
        var b = new PageSequence(1);
        a.ApplyRotate([a.All[0].Id], 3);
        b.ApplyRotate([b.All[0].Id], -1);

        Assert.Equal(a.All[0].RotationDelta, b.All[0].RotationDelta);
    }

    [Fact]
    public void Undo_de_girar_devolve_a_rotacao_e_de_mover_devolve_a_ordem()
    {
        var sequence = new PageSequence(4);
        var rotated = sequence.All[2].Id;
        var moved = sequence.All[0].Id;

        var rotate = new RotatePageCommand(sequence, [rotated], 1);
        rotate.Execute();
        var move = new MovePageCommand(sequence, [moved], 3);
        move.Execute();

        Assert.Equal(1, sequence.ById(rotated)!.RotationDelta);
        Assert.Equal(moved, sequence.Visible[3].Id);

        move.Undo();
        rotate.Undo();

        Assert.Equal(0, sequence.ById(rotated)!.RotationDelta);
        Assert.Equal(moved, sequence.Visible[0].Id);
        Assert.False(sequence.HasChanges);
    }

    /// <summary>
    /// O memento guarda o estado <b>como ele estava</b>, nao "o zero".
    /// </summary>
    /// <remarks>
    /// <b>Armadilha descoberta pela mutacao P01.</b> O teste acima conferia que
    /// o undo de um giro devolvia <c>RotationDelta == 0</c>. Um <c>Clone()</c>
    /// que esquecesse o campo devolve 0 — e passa. Por isso o valor verificado
    /// aqui e <b>intermediario</b>: o undo tem de devolver 1, que nao e nem o
    /// valor apos o comando (2) nem o zero que um retrato vazio produziria.
    /// </remarks>
    [Fact]
    public void Undo_de_girar_devolve_o_valor_intermediario_e_nao_o_zero()
    {
        var sequence = new PageSequence(3);
        var id = sequence.All[0].Id;

        new RotatePageCommand(sequence, [id], 1).Execute();
        Assert.Equal(1, sequence.ById(id)!.RotationDelta);

        // O retrato tirado aqui tem delta 1. Undo abaixo tem de devolver 1.
        var second = new RotatePageCommand(sequence, [id], 1);
        second.Execute();
        Assert.Equal(2, sequence.ById(id)!.RotationDelta);

        second.Undo();

        Assert.Equal(1, sequence.ById(id)!.RotationDelta);
    }

    /// <summary>
    /// O retrato e copia: mexer na sequencia depois nao altera o que foi salvo.
    /// </summary>
    /// <remarks>
    /// Metade do memento e o <c>Clone</c>. Se o retrato guardasse as mesmas
    /// instancias, o undo devolveria o estado <b>final</b> — o replay inverso
    /// que a armadilha 1 da S10 proibe, chegando aqui por aliasing.
    /// </remarks>
    [Fact]
    public void Snapshot_e_copia_profunda_e_sobrevive_a_mudancas_posteriores()
    {
        var sequence = new PageSequence(3);
        var id = sequence.All[0].Id;
        var snapshot = sequence.Snapshot();

        new RotatePageCommand(sequence, [id], 2).Execute();
        new DeletePageCommand(sequence, [sequence.All[1].Id]).Execute();

        Assert.Equal(0, snapshot[0].RotationDelta);
        Assert.Equal(3, snapshot.Count);
        Assert.DoesNotContain(snapshot, e => e.IsDeleted);

        sequence.Restore(snapshot);

        Assert.Equal(0, sequence.ById(id)!.RotationDelta);
        Assert.Equal(3, sequence.VisibleCount);
        Assert.False(sequence.HasChanges);
    }

    [Fact]
    public void Rotacao_nao_vaza_para_outra_pagina_da_mesma_origem()
    {
        var sequence = new PageSequence(3);
        var original = sequence.All[0].Id;
        var copy = sequence.ApplyDuplicate(original);

        new RotatePageCommand(sequence, [copy], 1).Execute();

        // Duplicata e pagina de origem compartilham o SourceIndex — se a
        // rotacao vivesse nele, girar a copia giraria a original.
        Assert.Equal(1, sequence.ById(copy)!.RotationDelta);
        Assert.Equal(0, sequence.ById(original)!.RotationDelta);
    }

    // ==================================================================
    //  Alvo do arrasto (matematica pura)
    // ==================================================================

    /// <summary>
    /// Onde cai o item arrastado: a conta que a view faz sem ter como conferir.
    /// </summary>
    /// <remarks>
    /// Estes casos matam a mutacao classica desta armadilha: trocar o
    /// desconto das paginas arrastadas por zero. Sem o teste, "escorregar
    /// duas posicoes" nao falha — visualmente, parece reordernar.
    /// </remarks>
    [Theory]
    [InlineData(/*flags*/ "100", /*raw*/ 1, /*lower*/ false, /*esperado*/ 0)]
    [InlineData(/*flags*/ "100", /*raw*/ 1, /*lower*/ true, /*esperado*/ 1)]
    [InlineData(/*flags*/ "1100", /*raw*/ 2, /*lower*/ false, /*esperado*/ 0)]
    [InlineData(/*flags*/ "1100", /*raw*/ 2, /*lower*/ true, /*esperado*/ 1)]
    [InlineData(/*flags*/ "1010", /*raw*/ 3, /*lower*/ false, /*esperado*/ 1)]
    [InlineData(/*flags*/ "1010", /*raw*/ 3, /*lower*/ true, /*esperado*/ 2)]
    [InlineData(/*flags*/ "00100", /*raw*/ 4, /*lower*/ true, /*esperado*/ 4)]
    public void Alvo_do_arrasto_conta_o_desconto_das_paginas_arrastadas(
        string flags, int raw, bool lower, int esperado)
    {
        var selected = flags.Select(c => c == '1').ToList();
        var total = selected.Count;

        var alvo = PageDropTarget.Compute(raw, lower, selected, total);

        Assert.Equal(esperado, alvo);
    }

    [Theory]
    [InlineData("1100", 1)] // item sob o cursor e parte do conjunto
    [InlineData("10", 0)]
    public void Soltar_o_conjunto_sobre_ele_mesmo_nao_gera_comando(string flags, int raw)
    {
        var selected = flags.Select(c => c == '1').ToList();
        Assert.Null(PageDropTarget.Compute(raw, false, selected, selected.Count));
    }

    [Theory]
    [InlineData(4, 3)]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    public void Cursor_fora_da_lista_e_no_op(int raw, int total)
    {
        var selected = new[] { true, false, true };
        Assert.Null(PageDropTarget.Compute(raw, false, selected, total));
    }

    [Theory]
    [InlineData("000", 2, false, 2)] // rawIndex == maximo: ja e a ultima posicao
    [InlineData("000", 2, true, 2)]  // tentar ir alem, mas a clamp tranca
    [InlineData("00000", 4, true, 4)] // tentar ir alem do fim com 5 paginas
    public void Alvo_e_clamped_aos_extremos_da_ordem_visivel(string flags, int raw, bool lower, int esperado)
    {
        var selected = flags.Select(c => c == '1').ToList();
        Assert.Equal(esperado, PageDropTarget.Compute(raw, lower, selected, selected.Count));
    }

    [Fact]
    public void Duplicar_pagina_com_anotacao_cria_duas_notas_independentes()
    {
        var source = WritePdf(BuildMultiPagePdf(2, withAnnots: true));
        var before = IncrementalPatchWriter.ReadPageTree(source);
        Assert.True(before.PageAt(0).HasAnnots);

        var sequence = new PageSequence(2);
        new DuplicatePageCommand(sequence, sequence.All[0].Id).Execute();

        var original = File.ReadAllBytes(source);
        var target = Path.Combine(Path.GetTempPath(), $"s15-notas-{Guid.NewGuid():N}.pdf");
        new DocumentSaveTransaction().Save(source, target, [], sequence, []);
        var pages = new PdfAnalyzer().Analyze(target).Pages;
        Assert.Equal(3, pages.Count);
        var first = Assert.Single(pages[0].ExistingComments);
        var copy = Assert.Single(pages[1].ExistingComments);
        Assert.NotEqual(first.SourceObject, copy.SourceObject);
        Assert.Equal("nota", copy.Text);
        Assert.Equal(first.Bounds, copy.Bounds);
        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.True(IncrementalPatchWriter.ReadPageTree(source).PageAt(0).HasAnnots);
    }

    [Fact]
    public void Duplicar_comentarios_preserva_resposta_popup_e_texto_na_copia()
    {
        var source = WritePdf(Assemble([
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 180] /Resources << >> /Annots 4 0 R >>",
            "[5 0 R 6 0 R 7 0 R]",
            "<< /Type /Annot /Subtype /Text /Rect [5 5 25 25] /P 3 0 R /Popup 6 0 R /NM (anotacao) /Contents (Item 5 0 R) >>",
            "<< /Type /Annot /Subtype /Popup /Rect [25 30 100 90] /P 3 0 R /Parent 5 0 R >>",
            "<< /Type /Annot /Subtype /Text /Rect [5 5 25 25] /P 3 0 R /IRT 5 0 R /Contents (Resposta) >>"
        ]));
        var pages = new PageSequence(1);
        pages.ApplyDuplicate(pages.Visible[0].Id);
        var output = Path.Combine(Path.GetTempPath(), $"s15-resposta-{Guid.NewGuid():N}.pdf");
        new DocumentSaveTransaction().Save(source, output, [], pages, []);
        var copied = new PdfAnalyzer().Analyze(output).Pages[1].ExistingComments;
        var parent = Assert.Single(copied, comment => comment.Text == "Item 5 0 R");
        var reply = Assert.Single(copied, comment => comment.Text == "Resposta");
        Assert.True(parent.PopupObject > 7);
        Assert.True(parent.SourceObject > 7);
        Assert.Equal(parent.SourceObject, reply.ReplyToObject);
        using var objects = PDFStudio.Core.Split.PdfTextObjectReader.FromFile(output);
        Assert.Contains($"/Parent {parent.SourceObject} 0 R", objects.DictionaryOf(parent.PopupObject));
        Assert.Contains("/Parent 5 0 R", objects.DictionaryOf(6));
    }

    [Fact]
    public void Copiar_pagina_com_tags_e_campo_atualiza_o_indice_e_as_referencias_de_leitura()
    {
        const string paint = "/P << /MCID 0 >> BDC 5 5 10 10 re f EMC";
        var source = WritePdf(Assemble([
            "<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 6 0 R /AcroForm << /Fields [5 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 180] /Resources << >> /StructParents 3 /Contents 4 0 R /Annots [5 0 R] >>",
            $"<< /Length {paint.Length} >>\nstream\n{paint}\nendstream",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Registro) /V (Local) /Rect [20 30 80 60] /P 3 0 R /StructParent 9 >>",
            "<< /Type /StructTreeRoot /ParentTree 7 0 R /ParentTreeNextKey 20 /K [8 0 R 9 0 R] >>",
            "<< /Kids [10 0 R] >>",
            "<< /Type /StructElem /S /P /P 6 0 R /Pg 3 0 R /K 0 >>",
            "<< /Type /StructElem /S /Form /P 6 0 R /Pg 3 0 R /K 11 0 R >>",
            "<< /Limits [3 9] /Nums [3 12 0 R 9 9 0 R] >>",
            "<< /Type /OBJR /Obj 5 0 R /Pg 3 0 R >>",
            "[8 0 R]"
        ]));
        var pages = new PageSequence(1);
        pages.ApplyDuplicate(1);
        var output = Path.Combine(Path.GetTempPath(), $"s15-tags-{Guid.NewGuid():N}.pdf");
        new DocumentSaveTransaction().Save(source, output, [], pages, []);
        var widgets = PDFStudio.Core.Forms.AcroFormEngine.ReadFields(output).OrderBy(w => w.PageIndex).ToArray();
        Assert.Equal(2, widgets.Length);
        Assert.All(widgets, w => Assert.Equal("Local", w.Value));
        using var reader = PDFStudio.Core.Split.PdfTextObjectReader.FromFile(output);
        var copy = IncrementalPatchWriter.ReadPageTree(output).PageAt(1).ObjectNumber;
        Assert.Contains("/StructParents 21", reader.DictionaryOf(copy));
        Assert.Contains("/StructParent 20", reader.DictionaryOf(widgets[1].WidgetObjectNumber));
        Assert.Contains($"/Obj {widgets[0].WidgetObjectNumber} 0 R", reader.DictionaryOf(11));
        Assert.Contains($"/Pg {copy} 0 R /Obj {widgets[1].WidgetObjectNumber} 0 R", reader.DictionaryOf(9));
        Assert.Contains($"/Pg {copy} 0 R /MCID 0", reader.DictionaryOf(8));
        Assert.Matches(@"20\s+9 0 R\s+21\s+\[\s*8 0 R", reader.DictionaryOf(7));
        Assert.Contains("/ParentTreeNextKey 22", reader.DictionaryOf(6));
    }

    [Fact]
    public void Duplicar_insere_logo_depois_e_ganha_id_proprio()
    {
        var sequence = new PageSequence(3);
        var source = sequence.All[0].Id;

        var command = new DuplicatePageCommand(sequence, source);
        command.Execute();

        Assert.Equal(4, sequence.VisibleCount);
        Assert.Equal(source, sequence.Visible[0].Id);

        var copy = sequence.Visible[1];
        Assert.NotEqual(source, copy.Id);
        Assert.Equal(source, copy.DuplicateOf);
        Assert.Equal(0, copy.SourceIndex);   // mesma origem no arquivo
    }

    [Fact]
    public void Selecao_por_id_sobrevive_a_reordenacao()
    {
        // Armadilha nº 10: indice como identidade de selecao e o bug classico.
        var sequence = new PageSequence(5);
        var selected = new[] { sequence.All[1].Id, sequence.All[3].Id };

        sequence.ApplyMove(sequence.All[4].Id, 0);
        sequence.ApplyMove(sequence.All[0].Id, 4);

        var stillSelected = selected.Select(sequence.ById).ToList();
        Assert.All(stillSelected, e => Assert.NotNull(e));

        // E os mesmos objetos, agora em outras posicoes.
        var positions = selected.Select(id => sequence.Visible.ToList().FindIndex(e => e.Id == id));
        Assert.Equal(new[] { 1, 3 }, positions.OrderBy(p => p));
    }

    [Fact]
    public void Mover_conjunto_mantem_a_ordem_relativa()
    {
        // Armadilha nº 11: arrastar com selecao multipla move o conjunto inteiro.
        var sequence = new PageSequence(6);
        var ids = new[] { sequence.All[1].Id, sequence.All[2].Id };

        new MovePageCommand(sequence, ids, 4).Execute();

        var visible = sequence.Visible.Select(e => e.Id).ToList();
        var first = visible.IndexOf(ids[0]);
        var second = visible.IndexOf(ids[1]);
        Assert.Equal(1, second - first);   // continuam juntos, nessa ordem
    }

    [Theory]
    [InlineData(0, "3,6,1,4,5,7")]
    [InlineData(2, "1,4,3,6,5,7")]
    [InlineData(6, "1,4,5,7,3,6")]
    public void Mover_selecao_descontinua_usa_a_posicao_final_e_preserva_as_excluidas(int target, string expected)
    {
        var sequence = new PageSequence(7);
        sequence.ApplyDelete([2]);
        var command = new MovePageCommand(sequence, [3, 6], target);
        command.Execute();
        Assert.Equal(expected, string.Join(',', sequence.Visible.Select(page => page.Id)));
        command.Undo();
        Assert.Equal("1,3,4,5,6,7", string.Join(',', sequence.Visible.Select(page => page.Id)));
        command.Execute();
        Assert.True(sequence.ById(2)!.IsDeleted);
        Assert.Equal(expected, string.Join(',', sequence.Visible.Select(page => page.Id)));
    }

    [Fact]
    public void Refazer_duplicacao_e_insercao_preserva_ids_recortes_e_comandos_posteriores()
    {
        var sequence = new PageSequence(3);
        var box = PDFStudio.DocumentModel.ModelBounds.FromEdges(8, 12, 180, 219);
        sequence.ApplyCrop([3], box);
        var duplicate = new DuplicatePageCommand(sequence, [1, 3]);
        duplicate.Execute();
        var copy = sequence.Visible[^1].Id;
        var insert = new InsertBlankPageCommand(sequence, copy);
        insert.Execute();
        var blank = insert.NewId;
        var rotate = new RotatePageCommand(sequence, [copy, blank], 1);
        rotate.Execute();
        rotate.Undo();
        insert.Undo();
        duplicate.Undo();
        duplicate.Execute();
        insert.Execute();
        rotate.Execute();
        Assert.Equal(new[] { 0, 1, 2, 0, 2, -1 }, sequence.Visible.Select(page => page.SourceIndex));
        Assert.Equal(box, sequence.ById(copy)!.CropBoxOverride);
        Assert.Equal(1, sequence.ById(copy)!.RotationDelta);
        Assert.Equal(1, sequence.ById(blank)!.RotationDelta);
        Assert.Equal(0, sequence.ById(3)!.RotationDelta);
    }

    // ==================================================================
    //  Leitura da arvore
    // ==================================================================

    [Fact]
    public void Arvore_plana_de_5_paginas_e_lida_na_ordem_do_arquivo()
    {
        var path = WritePdf(BuildMultiPagePdf(5));

        var tree = IncrementalPatchWriter.ReadPageTree(path);

        Assert.Equal(5, tree.PageCount);
        Assert.Single(tree.Interior);
        Assert.Equal(5, tree.Interior[tree.RootObjectNumber].Count);

        // Na fabrica, a pagina i e o objeto 3+i; a ordem tem de ser crescente.
        Assert.Equal([3, 4, 5, 6, 7], tree.PageOrder);
    }

    [Fact]
    public void Arvore_aninhada_e_lida_em_profundidade_na_ordem_certa()
    {
        var path = WritePdf(BuildNestedPdf());

        var tree = IncrementalPatchWriter.ReadPageTree(path);

        Assert.Equal(4, tree.PageCount);
        Assert.Equal(2, tree.Interior.Count);   // raiz + um no intermediario
        Assert.Equal([4, 5, 7, 8], tree.PageOrder);
    }

    // ==================================================================
    //  Gravacao — o que sai no arquivo
    // ==================================================================

    [Fact]
    public void Reordenar_5_paginas_e_salvar_mantem_a_ordem_no_arquivo()
    {
        var source = WritePdf(BuildMultiPagePdf(5));

        var sequence = new PageSequence(5);
        sequence.ApplyMove(sequence.All[4].Id, 0);   // ultima vai para o inicio
        var expected = sequence.Visible.Select(e => e.SourceIndex + 1).ToArray();

        var saved = SaveWithPages(source, sequence);

        Assert.Equal(expected, ReadPageNumbers(saved));
    }

    [Fact]
    public void Reordenar_mantem_o_prefixo_original_byte_a_byte()
    {
        var source = WritePdf(BuildMultiPagePdf(5));
        var original = File.ReadAllBytes(source);

        var sequence = new PageSequence(5);
        sequence.ApplyMove(sequence.All[0].Id, 3);

        var saved = SaveWithPages(source, sequence);
        var bytes = File.ReadAllBytes(saved);

        Assert.Equal(original.Length, Math.Min(original.Length, bytes.Length));
        Assert.True(
            bytes.AsSpan(0, original.Length).SequenceEqual(original),
            "O prefixo do arquivo original tem de sobreviver intacto (regra de ouro).");
    }

    [Fact]
    public void Girar_90_graus_grava_Rotate_na_pagina_e_nao_no_Pages()
    {
        var source = WritePdf(BuildMultiPagePdf(3, rotate: 0));

        var sequence = new PageSequence(3);
        sequence.ApplyRotate([sequence.All[1].Id], 1);

        var saved = SaveWithPages(source, sequence);
        var tree = IncrementalPatchWriter.ReadPageTree(saved);

        Assert.Equal(90, tree.PageAt(1).Rotate);
        Assert.Null(tree.PageAt(0).Rotate);
        Assert.Null(tree.PageAt(2).Rotate);

        // Armadilha nº 16: a gravacao e na pagina, nunca no ancestral — escrever
        // no /Pages giraria paginas que o usuario nao pediu para girar.
        Assert.Null(tree.Interior[tree.RootObjectNumber].Rotate);
    }

    [Fact]
    public void Girar_quatro_vezes_devolve_o_dicionario_da_pagina_ao_original()
    {
        var source = WritePdf(BuildMultiPagePdf(3, rotate: 0));
        var before = IncrementalPatchWriter.ReadPageTree(source).PageAt(0).Dictionary;

        var sequence = new PageSequence(3);
        var target = sequence.All[0].Id;
        for (var i = 0; i < 4; i++)
        {
            sequence.ApplyRotate([target], 1);
        }

        // Quatro voltas sao o mesmo que nenhuma: o proprio estado ja diz que nao
        // ha nada a gravar — o objeto da pagina nem e tocado.
        Assert.Equal(0, sequence.ById(target)!.RotationDelta);
        Assert.False(sequence.HasChanges);

        // E para provar no arquivo: junta-se uma operacao real (excluir outra
        // pagina) e confere-se que a girada sai exatamente como estava.
        new DeletePageCommand(sequence, [sequence.All[2].Id]).Execute();

        var saved = SaveWithPages(source, sequence);
        var after = IncrementalPatchWriter.ReadPageTree(saved).PageAt(0).Dictionary;

        // "/Rotate ausente continua ausente" — nao pode aparecer um /Rotate 0.
        Assert.Equal(before, after);
        Assert.DoesNotContain("/Rotate", after, StringComparison.Ordinal);
    }

    [Fact]
    public void Excluir_pagina_reduz_a_contagem_e_corrige_o_Count()
    {
        var source = WritePdf(BuildMultiPagePdf(5));

        var sequence = new PageSequence(5);
        new DeletePageCommand(sequence, [sequence.All[2].Id]).Execute();

        var saved = SaveWithPages(source, sequence);
        var tree = IncrementalPatchWriter.ReadPageTree(saved);

        Assert.Equal(4, tree.PageCount);
        Assert.Equal(4, tree.Interior[tree.RootObjectNumber].Count);
        Assert.Equal([1, 2, 4, 5], ReadPageNumbers(saved));
    }

    [Fact]
    public void Duplicar_cria_content_stream_proprio_e_nao_compartilha_nada()
    {
        // Armadilha nº 1: duplicar e barato porque compartilharia o stream — e
        // por isso editar uma copia editaria as duas.
        var source = WritePdf(BuildMultiPagePdf(3));

        var sequence = new PageSequence(3);
        new DuplicatePageCommand(sequence, sequence.All[0].Id).Execute();

        var saved = SaveWithPages(source, sequence);
        var tree = IncrementalPatchWriter.ReadPageTree(saved);

        Assert.Equal(4, tree.PageCount);
        var first = tree.PageAt(0).ContentObjectNumbers;
        var copy = tree.PageAt(1).ContentObjectNumbers;

        Assert.NotEmpty(first);
        Assert.NotEmpty(copy);
        Assert.Empty(first.Intersect(copy));   // nenhum objeto em comum
        Assert.NotEqual(tree.PageAt(0).ObjectNumber, tree.PageAt(1).ObjectNumber);
    }

    [Fact]
    public void Inserir_pagina_em_branco_aumenta_a_contagem()
    {
        var source = WritePdf(BuildMultiPagePdf(3));

        var sequence = new PageSequence(3);
        new InsertBlankPageCommand(sequence, sequence.All[2].Id).Execute();

        var saved = SaveWithPages(source, sequence);
        var tree = IncrementalPatchWriter.ReadPageTree(saved);

        Assert.Equal(4, tree.PageCount);

        // A pagina em branco nasce com /MediaBox e um content stream de zero
        // byte (leitores reclamam da ausencia de /Contents).
        var blank = tree.PageAt(3);
        Assert.NotEmpty(blank.ContentObjectNumbers);
        Assert.Contains("/MediaBox", blank.Dictionary, StringComparison.Ordinal);
    }

    [Fact]
    public void Operacao_inplace_nao_depende_do_qpdf()
    {
        // DoD: in-place nunca invoca qpdf. Como o writer nao recebe o qpdf, a
        // prova e que gravar funciona com o executavel ausente.
        Assert.False(new QpdfTool(null, TimeSpan.FromSeconds(1)).IsAvailable);

        var source = WritePdf(BuildMultiPagePdf(3));
        var sequence = new PageSequence(3);
        new DeletePageCommand(sequence, [sequence.All[1].Id]).Execute();

        var saved = SaveWithPages(source, sequence);
        Assert.Equal(2, IncrementalPatchWriter.ReadPageTree(saved).PageCount);
    }

    [Fact]
    public void Extrair_faixa_produz_documento_novo_com_as_paginas_pedidas()
    {
        var tool = new QpdfTool();
        if (!tool.IsAvailable)
        {
            output.WriteLine("qpdf ausente: teste ignorado (native/qpdf/qpdf.exe).");
            return;
        }

        var source = Support.LargePdfFactory.Create(80);
        var destination = Path.Combine(Path.GetTempPath(), $"s15-extrai-{Guid.NewGuid():N}.pdf");

        var result = tool.ExtractPages(source, destination, Enumerable.Range(32, 43).ToArray());

        Assert.True(result.Success, result.StandardError);
        Assert.Equal(43, tool.PageCount(destination));
        File.Delete(destination);
    }

    [Fact]
    public void Extrair_nao_toca_o_arquivo_de_origem()
    {
        var tool = new QpdfTool();
        if (!tool.IsAvailable)
        {
            output.WriteLine("qpdf ausente: teste ignorado (native/qpdf/qpdf.exe).");
            return;
        }

        // Produtor nao grava por incremental no original (conflito da S15).
        var source = Support.LargePdfFactory.Create(10);
        var before = File.ReadAllBytes(source);
        var destination = Path.Combine(Path.GetTempPath(), $"s15-origem-{Guid.NewGuid():N}.pdf");

        tool.ExtractPages(source, destination, [1, 2]);

        Assert.Equal(before, File.ReadAllBytes(source));
        File.Delete(destination);
    }

    [Fact]
    public void Documento_de_500_paginas_cada_operacao_responde_em_menos_de_1s()
    {
        var sequence = new PageSequence(500);
        var sw = Stopwatch.StartNew();

        new MovePageCommand(sequence, [sequence.All[499].Id], 0).Execute();
        var move = sw.Elapsed;
        sw.Restart();

        new RotatePageCommand(sequence, [sequence.All[10].Id], 1).Execute();
        var rotate = sw.Elapsed;
        sw.Restart();

        new DuplicatePageCommand(sequence, sequence.All[0].Id).Execute();
        var duplicate = sw.Elapsed;
        sw.Restart();

        new DeletePageCommand(sequence, [sequence.All[200].Id]).Execute();
        var delete = sw.Elapsed;

        output.WriteLine($"500 paginas: mover={move.TotalMilliseconds:F1}ms " +
            $"girar={rotate.TotalMilliseconds:F1}ms duplicar={duplicate.TotalMilliseconds:F1}ms " +
            $"excluir={delete.TotalMilliseconds:F1}ms");

        Assert.True(move < TimeSpan.FromSeconds(1), $"mover levou {move.TotalMilliseconds:F1}ms");
        Assert.True(rotate < TimeSpan.FromSeconds(1), $"girar levou {rotate.TotalMilliseconds:F1}ms");
        Assert.True(duplicate < TimeSpan.FromSeconds(1), $"duplicar levou {duplicate.TotalMilliseconds:F1}ms");
        Assert.True(delete < TimeSpan.FromSeconds(1), $"excluir levou {delete.TotalMilliseconds:F1}ms");
    }

    // ==================================================================
    //  Apoio
    // ==================================================================

    /// <summary>
    /// Le o numero que cada pagina do arquivo salvo exibe no proprio texto
    /// (<c>Pagina N</c> da fabrica) — e a conferencia por leitor externo.
    /// </summary>
    private static int[] ReadPageNumbers(string pdfPath)
    {
        var model = new PdfAnalyzer().Analyze(pdfPath);
        return model.Pages
            .Select(p => p.Text)
            .Select(text =>
            {
                var marker = text.IndexOf("Pagina ", StringComparison.Ordinal);
                var digits = marker < 0 ? "" : new string(
                    text.Skip(marker + 7).TakeWhile(char.IsAsciiDigit).ToArray());
                return digits.Length == 0
                    ? 0
                    : int.Parse(digits, CultureInfo.InvariantCulture);
            })
            .ToArray();
    }

    private static string SaveWithPages(string sourcePath, PageSequence sequence)
    {
        var saved = Path.Combine(Path.GetTempPath(), $"s15-{Guid.NewGuid():N}.pdf");
        new IncrementalPatchWriter().Apply(sourcePath, saved, [], sequence);
        return saved;
    }

    private static string WritePdf(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"s15-fonte-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>
    /// PDF de <paramref name="pageCount"/> paginas A4, mesmo layout da fabrica de
    /// grandes: objeto 1 catalog, 2 <c>/Pages</c>, 3..2+N paginas,
    /// 3+N..2+2N content streams, ultimo a fonte. Arvore <b>plana</b>.
    /// </summary>
    private static byte[] BuildMultiPagePdf(int pageCount, int rotate = 0, bool withAnnots = false)
    {
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>" };
        var kids = string.Join(' ', Enumerable.Range(0, pageCount).Select(i => $"{3 + i} 0 R"));
        objects.Add($"<< /Type /Pages /Kids [{kids}] /Count {pageCount} >>");

        var fontObject = 3 + (2 * pageCount);
        var rotateEntry = rotate != 0 ? $" /Rotate {rotate}" : string.Empty;

        // A anotacao e um objeto a parte, referenciado so pela primeira pagina.
        var annotObject = fontObject + 1;

        for (var i = 0; i < pageCount; i++)
        {
            var content = 3 + pageCount + i;
            var annots = withAnnots && i == 0 ? $" /Annots [{annotObject} 0 R]" : string.Empty;
            objects.Add(
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842]" + rotateEntry +
                $" /Resources << /Font << /F1 {fontObject} 0 R >> >> /Contents {content} 0 R" +
                annots + " >>");
        }

        for (var i = 0; i < pageCount; i++)
        {
            var body = $"BT /F1 24 Tf 90 700 Td (Pagina {i + 1}) Tj ET";
            objects.Add($"<< /Length {body.Length} >>\nstream\n{body}\nendstream");
        }

        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        if (withAnnots)
        {
            objects.Add("<< /Type /Annot /Subtype /Text /Rect [10 10 60 60] /Contents (nota) >>");
        }

        return Assemble(objects);
    }

    /// <summary>
    /// Arvore <b>aninhada</b>: raiz com uma pagina e um no <c>/Pages</c> filho com
    /// tres. Nenhum arquivo do corpus tem esse shape — e o caso da armadilha 4.
    /// </summary>
    private static byte[] BuildNestedPdf()
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [4 0 R 5 0 R 6 0 R] /Count 4 >>",   // raiz
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 9 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 10 0 R >>",
            "<< /Type /Pages /Parent 2 0 R /Kids [7 0 R 8 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 6 0 R /MediaBox [0 0 595 842] /Contents 11 0 R >>",
            "<< /Type /Page /Parent 6 0 R /MediaBox [0 0 595 842] /Contents 12 0 R >>",
        };

        for (var i = 1; i <= 4; i++)
        {
            var body = $"BT /F1 24 Tf 90 700 Td (Pagina {i}) Tj ET";
            objects.Add($"<< /Length {body.Length} >>\nstream\n{body}\nendstream");
        }

        return Assemble(objects);
    }

    private static byte[] Assemble(List<string> objects)
    {
        using var ms = new MemoryStream();
        ms.Write(Latin1.GetBytes("%PDF-1.7\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            ms.Write(Latin1.GetBytes($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"));
        }

        var xrefOffset = ms.Position;
        var xref = new StringBuilder();
        xref.Append("xref\n0 ").Append(objects.Count + 1).Append('\n');
        xref.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            xref.Append($"{offset:D10} 00000 n \n");
        }

        xref.Append("trailer\n<< /Size ").Append(objects.Count + 1)
            .Append(" /Root 1 0 R >>\nstartxref\n").Append(xrefOffset).Append("\n%%EOF\n");
        ms.Write(Latin1.GetBytes(xref.ToString()));
        return ms.ToArray();
    }
}
