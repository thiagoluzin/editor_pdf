"""Aplica UMA mutacao da S14b no codigo de producao, em disco.

Uso:  python apply.py <id>

Cada mutacao e uma MUDANCA DE COMPORTAMENTO (nao uma condicao sempre-verdadeira,
que seria equivalente ao original) e tem de compilar sob -warnaserror.

As tres regras, e como cada uma falha:

1. TEM DE MUDAR O COMPORTAMENTO. Um mutante EQUIVALENTE (mesmo resultado, texto
   diferente) nao pode ser morto por teste nenhum, e o relatorio o chama de
   SOBREVIVEU — que se le como "falta teste", e nao como "a mutacao esta errada".
   Medido na S21, id F05: `914400.0 / 72.0` trocado por `12700.0` e o MESMO
   numero (914400/72 = 12700 exato), e o mutante sobreviveu a suite inteira sem
   que houvesse lacuna alguma. O `state.py` nao pega isso: ele confere a ANCORA,
   nao a aritmetica. Quem pega e quem escreve a mutacao.
2. TEM DE COMPILAR SOB `-warnaserror`. Um mutante que nao compila nao mede nada
   e o relatorio diz NAO-COMPILOU. Medido na S21: L09 usava `ch` onde a variavel
   do `foreach` e `c` (CS0103) e F06 deixava um campo sem uso (CS0414).
3. TEM DE TER ANCORA UNICA. `state.py <ids>` classifica cada uma em ORIGINAL /
   MUTADO / indeterminado antes de rodar. Ancora ambigua para a execucao.
4. O ID TEM DE SER UNICO NO DICIONARIO INTEIRO, nao apenas na sessao. Chave
   repetida NAO da erro: o Python fica com a ultima definicao e `apply.py <id>`
   passa a mutar o arquivo da OUTRA sessao. Medido em 2026-09-18: R01/R02/R03
   existiam na S20a (portao da rotacao, ScannedEditPlanner) e na S23a
   (proporcao do slide, PowerPointExporter). `_ids_repetidos()` le o fonte com
   `ast` e aborta o apply — conferir as chaves depois do dict nao adianta,
   porque o colapso acontece na construcao.
"""
import io
import sys

ENGINE = "src/PDFStudio.Core/Editing/ImageEngine.cs"
WRITER = "src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs"
BOUNDS = "src/PDFStudio.Core/Editing/Commands/ImageBoundsCommand.cs"
STYLE = "src/PDFStudio.Core/Editing/TextStylePlanner.cs"
# S11ba — o motor de texto (estilo + insercao) e o leiaute do bloco novo.
TEXTENGINE = "src/PDFStudio.Core/Editing/TextEngine.cs"
INSERTIONLAYOUT = "src/PDFStudio.Core/Editing/InsertionLayout.cs"
HITTEST = "src/PDFStudio.Analysis/ImageObjectHitTester.cs"
DRAG = "src/PDFStudio.Core/Editing/ImageDragPlanner.cs"
PICK = "src/PDFStudio.Analysis/PageObjectHitTester.cs"
OVERLAY = "src/PDFStudio.UI/Viewing/ObjectOverlay.cs"
# S14d
PLANS = "src/PDFStudio.Core/Editing/EditPlanBuilder.cs"
IMAGE = "src/PDFStudio.DocumentModel/ImageObject.cs"
PLANNER = "src/PDFStudio.Core/Editing/ImageInsertionPlanner.cs"
EXTRACTOR = "src/PDFStudio.Analysis/ImageExtractor.cs"
# S16 (merge multi-formato)
IMAGELAYOUT = "src/PDFStudio.Core/Merge/ImagePageLayout.cs"
PROBE = "src/PDFStudio.Core/Merge/PdfTrailerProbe.cs"
TEXTWRAP = "src/PDFStudio.Core/Merge/TextToPdfNormalizer.cs"
IMAGE_NORM = "src/PDFStudio.Core/Merge/ImageToPdfNormalizer.cs"
MERGE_PIPE = "src/PDFStudio.Core/Merge/MergePipeline.cs"
MERGE_ITEM = "src/PDFStudio.Core/Merge/MergeItem.cs"
# S17 (split + criar PDF)
SPLIT_PLANNER = "src/PDFStudio.Core/Split/SplitPlanner.cs"
SPLIT_PIPE = "src/PDFStudio.Core/Split/SplitPipeline.cs"

# S18 — pre-processamento de imagem (PDFStudio.ImageEngine, namespace PDFStudio.Imaging)
IMG_GRAY = "src/PDFStudio.ImageEngine/GrayscaleStep.cs"
IMG_SKEW = "src/PDFStudio.ImageEngine/SkewStep.cs"
IMG_DENOISE = "src/PDFStudio.ImageEngine/DenoiseStep.cs"
IMG_BIN = "src/PDFStudio.ImageEngine/BinarizeStep.cs"
IMG_CONTRAST = "src/PDFStudio.ImageEngine/ContrastStep.cs"
IMG_ORIENT = "src/PDFStudio.ImageEngine/OrientationStep.cs"
IMG_PIPE = "src/PDFStudio.ImageEngine/ImagePreprocessor.cs"

# S19 — OCR local + camada pesquisavel (PDFStudio.OCR e a camada em Core)
OCR_CTC = "src/PDFStudio.OCR/CtcDecoder.cs"
OCR_GEO = "src/PDFStudio.OCR/OcrGeometry.cs"
OCR_SKIA = "src/PDFStudio.OCR/SkiaInterop.cs"
OCR_BATCH = "src/PDFStudio.OCR/OcrBatch.cs"
OCR_ENGINE = "src/PDFStudio.OCR/RapidOcrEngine.cs"
OCR_LAYER = "src/PDFStudio.Core/Editing/SearchableTextLayer.cs"
OCR_WRITER = "src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs"

# S20 — edicao de pagina escaneada (mascara/reconstrucao em ImageEngine, o
# desenho e a ponte em PDFStudio.ScannedEdit, a gravacao em Core)
IMG_MASK = "src/PDFStudio.ImageEngine/TextMaskBuilder.cs"
IMG_BG = "src/PDFStudio.ImageEngine/BackgroundReconstructor.cs"
SE_PLAN = "src/PDFStudio.ScannedEdit/ScannedEditPlanner.cs"
# S20b
# S10a (correcoes da revisao S10)
SE_JOURNAL = "src/PDFStudio.Core/Editing/CommandJournal.cs"
SE_SESSION = "src/PDFStudio.Core/Editing/EditSession.cs"
CMD_EDITTEXT = "src/PDFStudio.Core/Editing/Commands/EditTextCommand.cs"
WS = "src/PDFStudio.Core/Editing/Workspace.cs"
RECOVERY = "src/PDFStudio.Core/Editing/RecoveryPrompt.cs"
SE_RASTER = "src/PDFStudio.ScannedEdit/OcrRasterPlan.cs"
OCR_LOC = "src/PDFStudio.OCR/OcrModelLocator.cs"
SRC_OCR_SERVICO = "src/PDFStudio.ScannedEdit/PageOcrService.cs"
SE_DRAW = "src/PDFStudio.ScannedEdit/ScannedTextRenderer.cs"
SE_BRIDGE = "src/PDFStudio.ScannedEdit/SkiaBitmapBridge.cs"
SE_WRITE = "src/PDFStudio.ScannedEdit/ScannedEditWriter.cs"

# S21 — leitura de layout (PDFStudio.LayoutEngine, namespace PDFStudio.Layout) e
# escrita de DOCX (PDFStudio.Office)
LAY_LINE = "src/PDFStudio.LayoutEngine/LineBuilder.cs"
LAY_PAR = "src/PDFStudio.LayoutEngine/ParagraphBuilder.cs"
LAY_ENGINE = "src/PDFStudio.LayoutEngine/LayoutEngine.cs"
LAY_HEAD = "src/PDFStudio.LayoutEngine/HeadingDetector.cs"
LAY_HF = "src/PDFStudio.LayoutEngine/HeaderFooterDetector.cs"
LAY_TABLE = "src/PDFStudio.LayoutEngine/TableDetector.cs"
OFF_WORD = "src/PDFStudio.Office/WordExporter.cs"

# S22 — tabelas (PDFStudio.Tables) e escrita de XLSX (PDFStudio.Office).
# A S22a entra aqui porque a revisao da S22 mediu que a sessao nao tinha leg de
# mutacao nenhum (run.sh sem `s22`, zero run-s22.log), e localizou o custo: o
# `ExcelExporter` declara QUATRO formatos numericos (NumberFormatId 164, 165, 10,
# 14) com `ApplyNumberFormat`, e as unicas assercoes de `StyleIndex` nos testes
# eram `Assert.Equal(1u, a1.Style)` — o negrito do cabecalho. Nenhum teste
# afirmava o formato de moeda, percentual ou data. Q01..Q04 sao exatamente isso.
TBL_CONV = "src/PDFStudio.Tables/TableConverter.cs"
OFF_XLSX = "src/PDFStudio.Office/ExcelExporter.cs"

# S23 — escrita de PPTX (PDFStudio.Office).
# A S23a entra aqui pelo mesmo motivo que a S22a: a revisao da S23 mediu que a
# sessao nao tinha leg de mutacao nenhum (run.sh sem `s23`, zero run-s23.log) e
# localizou o custo — os dois testes de proporcao afirmavam SO `Cx` (2 ocorrencias)
# e NUNCA `Cy` (0 no arquivo inteiro), o fundo de fidelidade era afirmado como
# EXISTENCIA de um `<a:blip>` e nao como conteudo, e nada provava o negativo do
# modo editavel. R01..R03 sao a proporcao; R04..R06, o fundo de fidelidade;
# R07..R11, o resto do slide.
OFF_PPTX = "src/PDFStudio.Office/PowerPointExporter.cs"

# S11da — o planejador de insercao de texto da S11d (o writer ja tem WRITER).
INSERT_PLANNER = "src/PDFStudio.Core/Editing/TextInsertionPlanner.cs"

# id -> (arquivo, trecho_original, trecho_mutado, o_que_a_mutacao_desliga)
MUTATIONS = {
    # --- S11c: TextStylePlanner -------------------------------------------
    # Cada uma desliga UMA decisao que a S11c entrega ao painel.
    "T01": (
        STYLE,
        "        var pedidoFamilia = FamilyChanged(target, family) ? family : null;",
        "        var pedidoFamilia = family;",
        "o corte da diferenca: trocar a COR passa a pedir troca de FONTE (570 KB)",
    ),
    "T02": (
        STYLE,
        "        if (inicio < baseFont.Length && baseFont[inicio] == '+')",
        "        if (inicio < baseFont.Length && baseFont[inicio] == '-')",
        "o salto do separador de subset (o nome efetivo volta como `+ArialMT`)",
    ),
    "T03": (
        STYLE,
        "        return target.CurrentFontSize ?? target.FontSize;",
        "        return target.FontSize;",
        "o corpo corrente (o painel abre no valor do arquivo, nao no que o usuario aplicou)",
    ),
    "T04": (
        STYLE,
        "        return target.CurrentFillColor ?? target.FillColor;",
        "        return target.FillColor;",
        "a cor corrente (o painel abre na cor do arquivo, nao na que o usuario aplicou)",
    ),
    "T05": (
        STYLE,
        "        if (target.FillColorUnresolved)\n        {\n            return true;\n        }",
        "        if (target.FillColorUnresolved)\n        {\n            return pedido != EffectiveFillColor(target);\n        }",
        "a cor nao resolvida contando sempre como mudanca (pattern trava o painel)",
    ),
    "T06": (
        STYLE,
        "        return Math.Abs(pedido - EffectiveFontSize(target)) > SizeTolerancePt;",
        "        return Math.Abs(pedido - EffectiveFontSize(target)) > 0;",
        "a tolerancia de corpo (abrir o painel em 19,995 pt ja marca 'mudou')",
    ),
    "T07": (
        STYLE,
        "        if (request.IsEmpty)",
        "        if (request.IsEmpty && corNaoResolvida)",
        "o corte do pedido vazio: a previa consulta o motor para nao mudar nada",
    ),
    "T08": (
        STYLE,
        "        return plan.CanApply\n            ? new TextStylePreview(\n                IsNoOp: false,\n                CanApply: true,",
        "        return (plan.CanApply || plan.Warning is { Length: > 0 })\n            ? new TextStylePreview(\n                IsNoOp: false,\n                CanApply: true,",
        "a recusa: um motivo de recusa passa a ser lido como aprovacao com aviso",
    ),
    "T09": (
        STYLE,
        "                System.Globalization.CultureInfo.InvariantCulture,\n                $\"corpo {size:0.##} pt\"));",
        "                System.Globalization.CultureInfo.CurrentCulture,\n                $\"corpo {size:0.##} pt\"));",
        "a cultura invariante na descricao (o undo e o journal divergem por virgula)",
    ),
    # --- S14b: ImageEngine, writer e comandos de imagem --------------------
    # --- ImageEngine.PlanTransform: o terceiro fator da matriz ---
    "M01": (
        ENGINE,
        "var cm = target.Multiply(inverseCtm).Multiply(image.DrawMatrix);",
        "var cm = target.Multiply(inverseCtm);",
        "o fator `DrawMatrix` (a conta volta a dividir a CTM pela metade)",
    ),
    "M02": (
        ENGINE,
        "var cm = target.Multiply(inverseCtm).Multiply(image.DrawMatrix);",
        "var cm = inverseCtm.Multiply(target).Multiply(image.DrawMatrix);",
        "a ORDEM da multiplicacao (a CTM passa a ser aplicada depois do destino)",
    ),
    # --- ImageEngine.PlanReplacement ---
    "M03": (
        ENGINE,
        "        if (replacement.PreserveAspectRatio)",
        "        if (replacement.AllowShared)",
        "o filtro de proporcao quando o usuario pede para preservar",
    ),
    "M04": (
        ENGINE,
        "        if (sharedReferenceCount > 1 && !replacement.AllowShared)",
        "        if (sharedReferenceCount > int.MaxValue && !replacement.AllowShared)",
        "a recusa de XObject compartilhado",
    ),
    "M05": (
        ENGINE,
        "        if (!image.CanReplaceInPlace)",
        "        if (image.IsDeleted)",
        "a recusa de trocar imagem inline / dentro de Form XObject",
    ),
    # --- ImageEngine.LowResolutionWarning ---
    "M06": (
        ENGINE,
        "        if (dpi >= MinRecommendedDpi)\n        {\n            return null;\n        }",
        "        if (dpi >= 0)\n        {\n            return null;\n        }",
        "o aviso de resolucao baixa (nunca mais avisa)",
    ),
    # --- IncrementalPatchWriter.RestoreSwallowedDelimiter ---
    "M07": (
        WRITER,
        "        if (r.NewOperator.Length == 0 || r.End <= r.Start)\n        {\n            // Substituicao por NADA (apagar imagem): o branco que precede o range\n            // continua no lugar e separa os tokens que sobraram.\n            return r.NewOperator;\n        }",
        "        if (r.NewOperator.Length == 0 || r.End <= r.Start || r.NewOperator.Length >= 0)\n        {\n            // Substituicao por NADA (apagar imagem): o branco que precede o range\n            // continua no lugar e separa os tokens que sobraram.\n            return r.NewOperator;\n        }",
        "a devolucao do delimitador engolido pelo range do operador",
    ),
    # --- IncrementalPatchWriter.ReplaceImageDictionary ---
    "M08": (
        WRITER,
        "        foreach (var key in PixelDependentImageKeys)\n        {\n            dict = PdfDictionaryText.RemoveEntry(dict, key);\n        }",
        "        foreach (var key in System.Array.Empty<string>())\n        {\n            dict = PdfDictionaryText.RemoveEntry(dict, key);\n        }",
        "a remocao das chaves ligadas aos pixels da imagem antiga",
    ),
    "M09": (
        WRITER,
        "    private static string EnsureLengthPlaceholder(string dictionary) =>\n        InsertImageEntry(\n            PdfDictionaryText.RemoveEntry(dictionary, \"Length\"), \"Length\", LengthPlaceholder);",
        "    private static string EnsureLengthPlaceholder(string dictionary) => dictionary;",
        "o /Length do XObject trocado (stream sem fim conhecido: o leitor nao ve a imagem)",
    ),
    # --- ImageBoundsCommand ---
    "M10": (
        BOUNDS,
        "        if (newBounds == image.CurrentBounds)",
        "        if (newBounds == ModelBounds.Empty)",
        "a recusa de ajuste que nao muda nada",
    ),
    "M11": (
        BOUNDS,
        "    public void Undo() => _image.CurrentBounds = _originalBounds;",
        "    public void Undo() => _image.CurrentBounds = _targetBounds;",
        "o memento do ajuste (Undo passa a refazer o que devia desfazer)",
    ),
    "M12": (
        BOUNDS,
        "        if (previous is null || previous.GetType() != GetType())",
        "        if (previous is null || previous.GetType() != typeof(ImageBoundsCommand))",
        "o coalescing de arrasto (nunca mais junta dois passos do mesmo arrasto)",
    ),
    "M13": (
        BOUNDS,
        "        if (previous is null || previous.GetType() != GetType())",
        "        if (previous is null)",
        "a separacao entre mover e redimensionar no coalescing",
    ),
    "M14": (
        BOUNDS,
        "        if (!ReferenceEquals(prior._image, _image))",
        "        if (ReferenceEquals(prior._image, null))",
        "a separacao entre imagens diferentes no coalescing",
    ),
    # --- S14c: hit-test de imagem, gesto, ordem de desenho e overlay --------
    # Cada uma desliga UMA decisao que a S14c entrega ao overlay.
    "C01": (
        HITTEST,
        "        if (image.IsInserted || image.IsMovedOrResized)\n"
        "        {\n"
        "            return ModelQuad.FromBoundsTopLeft(image.CurrentBounds);\n"
        "        }\n"
        "\n"
        "        var m = image.Ctm;",
        "        var m = image.Ctm;",
        "a caixa CORRENTE no quadrilatero exibido (a moldura volta a ficar parada "
        "onde a imagem estava)",
    ),
    "C02": (
        HITTEST,
        "            return ModelQuad.FromBoundsTopLeft(image.CurrentBounds);",
        "            return ModelQuad.FromBounds(image.CurrentBounds);",
        "a ORDEM dos cantos (base-esquerda no lugar de topo-esquerda: os quatro "
        "nomes de alca deslizam uma posicao)",
    ),
    "C03": (
        HITTEST,
        "            if (DisplayQuad(image).Contains(point.X, point.Y))",
        "            if (DisplayQuad(image).Bounds.Contains(point.X, point.Y))",
        "o hit-test por POLIGONO (volta a ser por caixa alinhada: com cm girado o "
        "clique acerta area onde a imagem nao esta desenhada)",
    ),
    "C04": (
        HITTEST,
        "            if (image.IsDeleted)\n"
        "            {\n"
        "                continue;\n"
        "            }",
        "            if (image.IsDeleted && page.ImageObjects.Count > int.MaxValue)\n"
        "            {\n"
        "                continue;\n"
        "            }",
        "a saida da imagem apagada do hit-test (da para selecionar um retangulo "
        "sobre um vazio)",
    ),
    "C05": (
        DRAG,
        "        return HandleAt(ModelQuad.FromBoundsTopLeft(bounds), xPt, yPt, tolerancePt);",
        "        return HandleAt(ModelQuad.FromBounds(bounds), xPt, yPt, tolerancePt);",
        "a ordem dos cantos na ZONA DE PEGA (a alca de cima redimensiona pela de "
        "baixo)",
    ),
    "C06": (
        DRAG,
        "    private static bool Perto(double x, double y, ModelPoint canto, double tolerancePt) =>\n"
        "        Math.Abs(x - canto.X) <= tolerancePt && Math.Abs(y - canto.Y) <= tolerancePt;",
        "    private static bool Perto(double x, double y, ModelPoint canto, double tolerancePt) =>\n"
        "        Math.Abs(x - canto.X) <= tolerancePt + double.MaxValue\n"
        "        && Math.Abs(y - canto.Y) <= tolerancePt + double.MaxValue;",
        "a TOLERANCIA da alca (qualquer ponto da imagem passa a pegar a primeira "
        "alca testada)",
    ),
    "C07": (
        DRAG,
        "        if (handle is null)\n"
        "        {\n"
        "            return original.Offset(dxPt, dyPt);\n"
        "        }",
        "        if (handle is null || original.Width >= 0)\n"
        "        {\n"
        "            return original.Offset(dxPt, dyPt);\n"
        "        }",
        "o REDIMENSIONAMENTO (todo gesto vira translacao: puxar a alca move a "
        "imagem inteira)",
    ),
    "C08": (
        DRAG,
        "        if (nova.Width < MinimumSizePt || nova.Height < MinimumSizePt)",
        "        if (nova.Width < 0 && nova.Height < 0)",
        "o PISO de tamanho (da para deixar a imagem com 0,3 pt, sem como pegar de "
        "volta)",
    ),
    "C09": (
        PICK,
        "        return texto.OperatorRange.Start > imagem.Range.Start;",
        "        return false;",
        "a ORDEM DE DESENHO (a imagem passa a ganhar do texto que foi desenhado "
        "por cima dela — o `hard-15` seleciona a imagem nos cinco blocos)",
    ),
    "C10": (
        OVERLAY,
        "        var pontos = new PointCollection(4)\n"
        "        {\n"
        "            new Point(p0.X, p0.Y),\n"
        "            new Point(p1.X, p1.Y),\n"
        "            new Point(p2.X, p2.Y),\n"
        "            new Point(p3.X, p3.Y),\n"
        "        };\n"
        "\n"
        "        pontos.Freeze();\n"
        "        Points = pontos;",
        "        _points.Clear();\n"
        "        _points.Add(new Point(p0.X, p0.Y));\n"
        "        _points.Add(new Point(p1.X, p1.Y));\n"
        "        _points.Add(new Point(p2.X, p2.Y));\n"
        "        _points.Add(new Point(p3.X, p3.Y));",
        "a NOTIFICACAO do poligono (o overlay reaproveitado nunca mais redesenha: "
        "SOBREVIVE a suite — o projeto de teste nao referencia a UI)",
    ),
    # --- S14d: o bloco de imagem novo como objeto de primeira classe --------
    #
    # Cada uma desliga UMA decisao que a S14d entrega. O alvo e a classe que a
    # mede; as que sobraram fora do projeto de teste estao declaradas como
    # SOBREVIVENTE esperada em `run.sh`.
    "D01": (
        HITTEST,
        "        if (image.IsInserted || image.IsMovedOrResized)",
        "        if (image.IsMovedOrResized)",
        "o quadrilatero do bloco novo sair da caixa (volta o quadrado unitario "
        "da CTM identidade: o bloco fica invisivel e a zona de pega no canto)",
    ),
    "D02": (
        HITTEST,
        "        for (var i = page.InsertedImageObjects.Count - 1; i >= 0; i--)\n"
        "        {\n"
        "            var inserida = page.InsertedImageObjects[i];\n"
        "            if (inserida.IsDeleted)\n"
        "            {\n"
        "                continue;\n"
        "            }\n"
        "\n"
        "            if (DisplayQuad(inserida).Contains(point.X, point.Y))\n"
        "            {\n"
        "                return inserida;\n"
        "            }\n"
        "        }\n"
        "\n",
        "",
        "a varredura dos blocos novos no hit-test (o bloco existe, e desenhado, "
        "e nao pode ser clicado)",
    ),
    "D03": (
        PICK,
        "        if (imagem.IsInserted)\n"
        "        {\n"
        "            return new PageObjectHit(null, imagem);\n"
        "        }\n"
        "\n",
        "",
        "a excecao do picker para o bloco novo (ele perde para o texto que "
        "estiver embaixo, apesar de ser pintado por ultimo)",
    ),
    "D04": (
        PLANS,
        "                if (inserted.IsDeleted)\n"
        "                {\n"
        "                    continue;\n"
        "                }\n"
        "\n"
        "                var plan = ImageEngine.PlanInsertion(inserted);\n"
        "                if (plan.CanApply)",
        "                if (inserted.IsDeleted && !inserted.IsInserted)\n"
        "                {\n"
        "                    continue;\n"
        "                }\n"
        "\n"
        "                var plan = ImageEngine.PlanInsertion(inserted);\n"
        "                if (plan.CanApply)",
        "a guarda de IsDeleted na coleta (o bloco apagado volta para o PDF "
        "salvo, e o overlay continuava escondendo ele)",
    ),
    "D05": (
        ENGINE,
        "        if (image.IsInserted)\n"
        "        {\n"
        "            return new ImageEditPlan(image, ImageEditKind.Delete, true, null)\n"
        "            {\n"
        "                ReplaceRange = OperatorRange.Empty,\n"
        "                ReplacementOperator = [],\n"
        "            };\n"
        "        }\n"
        "\n",
        "",
        "o ramo de apagar bloco novo (a recusa passa a ser 'a imagem nao foi "
        "localizada no content stream', que descreve um defeito que nao existe)",
    ),
    "D06": (
        ENGINE,
        "        if (image.IsInserted)\n"
        "        {\n"
        "            return newBounds.IsEmpty\n"
        "                ? ImageEditPlan.Refuse(image, ImageEditKind.Transform, \"a caixa nova nao tem area.\")\n"
        "                : new ImageEditPlan(image, ImageEditKind.Transform, true, null)\n"
        "                {\n"
        "                    ReplaceRange = OperatorRange.Empty,\n"
        "                    ReplacementOperator = [],\n"
        "                };\n"
        "        }\n"
        "\n",
        "",
        "o ramo de mover/redimensionar bloco novo (volta o motivo FALSO 'a "
        "posicao vem da CTM' para um bloco que nao esta no arquivo)",
    ),
    "D07": (
        IMAGE,
        "    public bool CanTransform =>\n"
        "        IsInserted || (!IsInline && MatrixRange.IsValid && GraphicsStateDepth > 0);",
        "    public bool CanTransform =>\n"
        "        !IsInline && MatrixRange.IsValid && GraphicsStateDepth > 0;",
        "o bloco novo aceitar o gesto (a caixa dele vive no modelo, nao ha cm "
        "para reescrever — mas o overlay passa a hachurar como nao-editavel)",
    ),
    "D08": (
        PLANNER,
        "        return maior + 1;",
        "        return page.InsertedImageObjects.Count + 1;",
        "a regra 'maior + 1' da sequencia de id (vira 'quantos existem + 1', e "
        "apagar o primeiro faz o proximo reusar o id do segundo)",
    ),
    "D09": (
        EXTRACTOR,
        "        if (image.IsInserted)\n"
        "        {\n"
        "            return Refuse(\n"
        "                image,",
        "        if (image.IsInserted && image.WidthInSamples > int.MaxValue)\n"
        "        {\n"
        "            return Refuse(\n"
        "                image,",
        "a recusa de extrair bloco novo (cai na correlacao por ImageIndex = 0 e "
        "devolve os bytes da PRIMEIRA imagem da pagina dizendo que sao do bloco)",
    ),
    "D10": (
        PLANNER,
        "        var prefixo = $\"p{pageIndex}/img\";\n"
        "        if (!id.StartsWith(prefixo, StringComparison.Ordinal))\n"
        "        {\n"
        "            return 0;\n"
        "        }",
        "        var prefixo = \"img\";\n"
        "        var marca = id.IndexOf(prefixo, StringComparison.Ordinal);\n"
        "        if (marca < 0)\n"
        "        {\n"
        "            return 0;\n"
        "        }\n"
        "\n"
        "        prefixo = id[..(marca + prefixo.Length)];",
        "o prefixo estrito `p{page}/img` do id (a sequencia passa a contar "
        "bloco de OUTRA pagina, e o proximo id pula numeros)",
    ),
    # --- S15: gerenciador de paginas ---------------------------------
    "P01": (
        "src/PDFStudio.Core/Editing/PageSequence.cs",
        '        RotationDelta = RotationDelta,',
        '        RotationDelta = 0,',
        "o memento perde a rotacao: Undo de girar deixa a pagina girada",
    ),
    "P02": (
        "src/PDFStudio.Core/Editing/PageTreePlanner.cs",
        '        var visible = sequence.Visible;',
        '        var visible = sequence.All;',
        "paginas excluidas voltam na ordem final (o delete nao sai do arquivo)",
    ),
    "P03": (
        "src/PDFStudio.Core/Editing/PageTreePlanner.cs",
        '            "/Count",\n            finalOrder.Count.ToString(CultureInfo.InvariantCulture));',
        '            "/Count",\n            "0");',
        "o /Count da raiz nao acompanha a ordem nova",
    ),
    # REPONTADA em 2026-09-16: a ancora antiga (`declared is null && target ==
    # baseRotation`) era CODIGO MORTO — com RotationDelta != 0 o alvo nunca e
    # igual a rotacao de partida, entao a mutacao sobrevivia sem dizer nada.
    # O guard que realmente sustenta a armadilha 3 e o `continue` do delta zero.
    "P04": (
        "src/PDFStudio.Core/Editing/PageTreePlanner.cs",
        '            if (entry.RotationDelta == 0)\n            {\n                continue;\n            }',
        '            if (entry.RotationDelta == 0 && entry.SourceIndex > int.MaxValue)\n            {\n                continue;\n            }',
        "escreve /Rotate mesmo quando nada mudou (4 voltas deixam rastro)",
    ),
    "P05": (
        "src/PDFStudio.Core/Editing/PageTreePlanner.cs",
        '            return sourceNumber;',
        '            return context.Tree.PageOrder[0];',
        "toda pagina aponta para o primeiro objeto: reordenar nao muda nada",
    ),
    "P06": (
        "src/PDFStudio.Core/Editing/PageTreePlanner.cs",
        '            dictionary = RemoveEntry(dictionary, "/Annots");',
        '            dictionary = SetEntry(dictionary, "/Annots", "[]");',
        "a duplicata passa a compartilhar a anotacao da original",
    ),
    "P07": (
        "src/PDFStudio.Core/Editing/PageTree.cs",
        '            TryReadReference(dict, ref i, result);',
        '            i = PdfDictionaryText.SkipValue(dict, i);',
        "/Contents de referencia unica (sem array) deixa de ser lido",
    ),
    "P08": (
        "src/PDFStudio.Core/Editing/PageTreePlanner.cs",
        '            var copy = context.Allocate();\n            context.NewObjects.Add(new PageTreeNewObject(copy, raw.Value.Dictionary, raw.Value.Data));\n            contents.Add(copy);',
        '            var copy = contentNumber;\n            contents.Add(copy);',
        "a duplicata compartilha o content stream: editar uma edita as duas",
    ),
    "P09": (
        "src/PDFStudio.Core/Editing/QpdfTool.cs",
        '            BuildPageSpec(numbers),',
        '            BuildPageSpec([1]),',
        "a extracao ignora a faixa pedida e leva so a primeira pagina",
    ),
    "P10": (
        "src/PDFStudio.Core/Editing/PageSequence.cs",
        '            entry.RotationDelta = Normalize(entry.RotationDelta + quarters);',
        '            entry.RotationDelta = entry.RotationDelta + quarters;',
        "sem normalizar, 4 voltas acumulam delta 4 em vez de voltar a zero",
    ),
    "P11": (
        "src/PDFStudio.Core/Editing/Commands/PageCommands.cs",
        '        for (var i = _orderedIds.Count - 1; i >= 0; i--)',
        '        for (var i = 0; i < _orderedIds.Count; i++)',
        "o conjunto arrastado chega na ordem inversa (perde a ordem relativa)",
    ),
    # --- S16: merge multi-formato (qpdf + normalizacao Skia) ----------------
    # Cada uma desliga UMA decisao que os testes da S16 verificam. O alvo e o
    # arquivo de producao; os testes estao em tests/unit/Merge/S16*.
    "X01": (
        IMAGELAYOUT,
        "        var effectiveDpi = (pixelWidth * 72.0) / width;",
        "        var effectiveDpi = (pixelWidth * 72.0) / (width * 2.0);",
        "o DPI efetivo (cai pela metade: imagem grande passa a avisar 'abaixo do minimo')",
    ),
    "X02": (
        IMAGELAYOUT,
        "            effectiveDpi < MinimumDpi,",
        "            false,",
        "o aviso de DPI baixo (imagem pequena deixa de aparecer como ilegivel)",
    ),
    "X03": (
        IMAGELAYOUT,
        "        return orientation is >= 5 and <= 8",
        "        return orientation is >= 5 and <= 7",
        "a troca de largura/altura na orientacao 8 (foto de celular vira cortada)",
    ),
    "X04": (
        PROBE,
        '        var isEncrypted = trailer is not null && ContainsKey(trailer, "Encrypt");',
        '        var isEncrypted = false;',
        "a deteccao de /Encrypt (PDF protegido entra no merge e falha no qpdf)",
    ),
    "X05": (
        PROBE,
        '        if (after >= dictionary.Length || !IsNameCharacter(dictionary[after]))',
        '        if (after >= dictionary.Length)',
        "o corte do nome em /Encrypt (agora casa /EncryptMetadata e acha cripto aonde nao ha)",
    ),
    "X06": (
        PROBE,
        '        var catalog = FindObjectDictionary(text, ReadRootNumber(trailer));',
        '        var catalog = (string?)null;',
        "a leitura do catalogo (acroForm/outlines viram sempre false, sem aviso)",
    ),
    "X07": (
        TEXTWRAP,
        "        if (font.MeasureText(candidate) <= usableWidth)",
        '        if (font.MeasureText(candidate) <= usableWidth || current.Length > 0)',
        "a quebra por palavra (uma palavra sozinha transborda a linha e some do PDF)",
    ),
    "X08": (
        TEXTWRAP,
        "                if (font.MeasureText(word) > usableWidth)",
        "                if (font.MeasureText(word) > usableWidth && word.Length > int.MaxValue)",
        "a quebra por caractere de palavra gigante: a palavra que nao cabe vira uma linha so e e truncada no viewer",
    ),
    "X09": (
        IMAGE_NORM,
        '        return "TIFF não é suportado pelo decodificador desta versão";',
        '        return "formato não suportado pelo decodificador desta versão";',
        "o motivo de TIFF nao suportado (o usuario recebe 'formato nao suportado' generico e nao descobre a limitacao)",
    ),
    "X10": (
        IMAGE_NORM,
        "            case 6: canvas.RotateDegrees(90); break;",
        "            case 6: break;",
        "a rotacao EXIF 90 graus (orientation 6): a foto de celular fica deitada e cortada na pagina",
    ),
    "X11": (
        MERGE_PIPE,
        "            File.Move(temporaryOutput, outputPath, overwrite: true);",
        "            // File.Move(temporaryOutput, outputPath, overwrite: true);  // desligado pela mutacao",
        "a gravacao atomica: o PDF final nao e escrito e o usuario abre um arquivo inexistente",
    ),
    "X12": (
        MERGE_ITEM,
        '            ".rtf" => MergeItemKind.Unsupported,',
        '            ".rtf" => MergeItemKind.Text,',
        "a classificacao de RTF (RTF nao tem parser: vira Unsupported, nao pagina em branco)",
    ),
    # --- S17: split + criar PDF ----------------------------------------
    # Cada uma desliga UMA decisao que os testes da S17 verificam. O alvo e o
    # arquivo de producao; os testes estao em tests/unit/Split/S17*.
    "Z01": (
        SPLIT_PLANNER,
        "        var width = Math.Max(2, parts.Count.ToString(CultureInfo.InvariantCulture).Length);",
        "        var width = Math.Max(1, parts.Count.ToString(CultureInfo.InvariantCulture).Length);",
        "o zero-padding (nome '1' em vez de '01': a ordem alfabetica deixa de ser a das paginas)",
    ),
    "Z02": (
        SPLIT_PLANNER,
        "            var end = Math.Min(start + size - 1, pageCount);",
        "            var end = Math.Min(start + size, pageCount);",
        "o fim do bloco fixo (inclui uma pagina a mais: off-by-one no tamanho do bloco)",
    ),
    "Z03": (
        SPLIT_PIPE,
        "                    if (!plan.Options.Overwrite && File.Exists(report.FullPath))",
        "                    if (plan.Options.Overwrite && File.Exists(report.FullPath))",
        "a guarda de Overwrite=false (desmarcar 'sobrescrever' deixa de bloquear o arquivo existente e o move estoura)",
    ),
    "Z04": (
        SPLIT_PLANNER,
        "            var staged = Path.Combine(options.OutputDirectory, stagingPrefix, part.FileName);\n"
        "            if (staged.Length > MaxPathLength)\n"
        "            {\n"
        "                tooLong.Add(FormattableString.Invariant(\n"
        "                    $\"'{part.FileName}' passa do limite do Windows no diretório de estágio ({staged.Length} de {MaxPathLength} caracteres). Escolha um diretório mais curto.\"));\n"
        "                continue;\n"
        "            }",
        "            var staged = Path.Combine(options.OutputDirectory, stagingPrefix, part.FileName);\n"
        "            if (staged.Length > MaxPathLength + 100000)\n"
        "            {\n"
        "                tooLong.Add(FormattableString.Invariant(\n"
        "                    $\"'{part.FileName}' passa do limite do Windows no diretório de estágio ({staged.Length} de {MaxPathLength} caracteres). Escolha um diretório mais curto.\"));\n"
        "                continue;\n"
        "            }",
        "a validacao do caminho de estagio (o plano passa, mas a gravacao falha no meio do lote)",
    ),
    "Z05": (
        SPLIT_PLANNER,
        "        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);\n"
        "        foreach (var part in named)\n"
        "        {\n"
        "            if (!usedNames.Add(part.FileName))\n"
        "            {\n"
        "                errors.Add(FormattableString.Invariant(\n"
        "                    $\"o padrão de nome gera nomes repetidos ('{part.FileName}'); inclua {{n}} ou {{titulo}}.\"));\n"
        "                break;\n"
        "            }\n"
        "        }",
        "        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);\n"
        "        foreach (var part in named)\n"
        "        {\n"
        "            _ = usedNames.Add(part.FileName);\n"
        "        }",
        "a recusa de padrao de nome sem unicidade (colisao DENTRO da operacao vira arquivo perdido)",
    ),

    # ---------------------------------------------------------------- S18 ----
    "A01": (
        IMG_GRAY,
        "        return ImageStats.EnsureGray(src);",
        "        return src.Clone();",
        "a conversao para cinza (imagem colorida segue com 3 canais e as etapas seguintes medem errado)",
    ),
    "A02": (
        IMG_SKEW,
        "        return bestFine;",
        "        return 0.0;",
        "a estimativa de inclinacao (devolve 0: pagina torta entra torta no OCR)",
    ),
    "A03": (
        IMG_SKEW,
        "        return ImageStats.RotateImage(src, angle, Scalar.All(255));",
        "        return ImageStats.RotateImage(src, 0.0, Scalar.All(255));",
        "o deskew (o angulo medido e ignorado: a pagina continua torta)",
    ),
    "A04": (
        IMG_DENOISE,
        "        Cv2.FastNlMeansDenoising(gray, dst, (float)strength, 7, 21);",
        "        gray.CopyTo(dst);",
        "o denoise (devolve o ruido integral: borrao de scan vira falha de OCR)",
    ),
    "A05": (
        IMG_BIN,
        "            Cv2.Threshold(gray, dst, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);",
        "            gray.CopyTo(dst);",
        "o limiar de Otsu (meios-tons seguem meio-tons: nada fica 0/255)",
    ),
    "A06": (
        IMG_CONTRAST,
        "        clahe.Apply(gray, dst);",
        "        gray.CopyTo(dst);",
        "o CLAHE (a sombra da foto nao e corrigida: metade da pagina fica ilegivel)",
    ),
    "A07": (
        IMG_ORIENT,
        "        int correction = polarity >= 0 ? baseRotation : (baseRotation + 180) % 360;",
        "        int correction = baseRotation;",
        "a polaridade da orientacao (0 e 180 ficam indistinguiveis: pagina de cabeca para baixo passa por em pe)",
    ),

    # --- Endurecimento (revisao pos-entrega) ---------------------------------
    "B01": (
        IMG_SKEW,
        "        if (src is null)\n"
        "            throw new ArgumentNullException(nameof(src));\n"
        "        ImageStats.RequireNotEmpty(src, nameof(src));\n"
        "\n"
        "        using var gray = ImageStats.EnsureGray(src);",
        "        if (src is null)\n"
        "            throw new ArgumentNullException(nameof(src));\n"
        "\n"
        "        using var gray = ImageStats.EnsureGray(src);",
        "a recusa de imagem vazia no EstimateSkew (Mat 0x0 estoura dentro do OpenCV com assertion -215)",
    ),
    "B02": (
        IMG_DENOISE,
        "        ImageStats.RequireNotEmpty(src, nameof(src));\n"
        "\n"
        "        ct.ThrowIfCancellationRequested();",
        "        ImageStats.RequireNotEmpty(src, nameof(src));\n",
        "o cancelamento no denoise (processa ate o fim mesmo com token cancelado)",
    ),
    "B03": (
        IMG_PIPE,
        "        Mat current = src.Clone();",
        "        Mat current = src;",
        "a posse do Mat (o pipeline passa a dispor a imagem do chamador: origem morre no meio do processo)",
    ),
    # --- S19: OCR local, camada pesquisavel e lote -------------------------
    # Cada uma desliga UMA decisao que a S19 entrega: uma etapa do
    # pos-processamento do DBNet, uma regra do decodificador CTC, um passo da
    # camada invisivel ou uma garantia do lote.
    "O01": (
        OCR_CTC,
        "            if (melhor == anterior)\n"
        "            {\n"
        "                continue;\n"
        "            }",
        "            if (melhor == anterior && classes < 0)\n"
        "            {\n"
        "                continue;\n"
        "            }",
        "o colapso de letras repetidas do CTC ('AA' sai com duas letras)",
    ),
    "O02": (
        OCR_CTC,
        "            if (melhor == BlankIndex)\n"
        "            {\n"
        "                anterior = melhor;\n"
        "                continue;\n"
        "            }",
        "            if (melhor == BlankIndex && timeSteps < 0)\n"
        "            {\n"
        "                anterior = melhor;\n"
        "                continue;\n"
        "            }",
        "o descarte do branco do CTC (o branco passa a virar caractere)",
    ),
    "O03": (
        OCR_CTC,
        "        var confianca = contados == 0 ? 0.0 : soma / contados;",
        "        var confianca = contados == 0 ? 1.0 : soma / contados;",
        "a confianca ZERO de 'nao reconheci nada' (vira 1.0 e mascara o vazio na media)",
    ),
    "O04": (
        OCR_CTC,
        "        linhas.Add(\" \");\n"
        "        linhas.Insert(BlankIndex, \"blank\");",
        "        linhas.Add(\" \");",
        "o branco na posicao 0 do dicionario (todas as classes deslocam uma casa)",
    ),
    "O05": (
        OCR_GEO,
        "        var distancia = (area * ratio) / perimetro;",
        "        var distancia = (area * ratio) / (perimetro * 2.0);",
        "a distancia do unclip (metade: a caixa volta apertada sobre as letras)",
    ),
    "O06": (
        OCR_GEO,
        "        return Cv2.Mean(recorte, mascara).Val0;",
        "        return Cv2.Mean(recorte).Val0;",
        "a media DENTRO do poligono (vira media do AABB: caixa inclinada perde nota)",
    ),
    "O07": (
        OCR_GEO,
        "        return [esquerda[0], direita[0], direita[1], esquerda[1]];",
        "        return [esquerda[0], esquerda[1], direita[0], direita[1]];",
        "a ordem dos cantos (diagonais trocadas: o recorte da linha sai virado)",
    ),
    "O08": (
        OCR_GEO,
        "        for (var i = 0; i < poly.Count; i++)\n"
        "        {\n"
        "            var a = poly[i];\n"
        "            var b = poly[(i + 1) % poly.Count];\n"
        "            soma += Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));\n"
        "        }",
        "        for (var i = 0; i < poly.Count - 1; i++)\n"
        "        {\n"
        "            var a = poly[i];\n"
        "            var b = poly[(i + 1) % poly.Count];\n"
        "            soma += Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));\n"
        "        }",
        "o fechamento do perimetro (falta a ultima aresta => o unclip expande errado)",
    ),
    "O09": (
        OCR_LAYER,
        "                BaselineY: pageHeightPt - (objeto.Baseline * escala),",
        "                BaselineY: objeto.Baseline * escala,",
        "a inversao do Y (pixels descem, pontos sobem): a camada nasce de cabeca para baixo",
    ),
    "O10": (
        OCR_LAYER,
        "            sb.Append(\"3 Tr\\n\");",
        "            sb.Append(\"0 Tr\\n\");",
        "o modo de renderizacao invisivel (o texto da camada passa a ser PINTADO)",
    ),
    "O11": (
        OCR_LAYER,
        "                    sb.Append(\"\\\\)\");",
        "                    sb.Append(\")\");",
        "o escape do fecha-parentese (a string do PDF termina antes da hora)",
    ),
    "O12": (
        OCR_WRITER,
        "            AddContentReference(sourceBytes, objectMap, fonts, pageObjectNumber, contentObjectNumber);\n",
        "",
        "a ligacao do content stream novo na pagina (o texto e gravado e ninguem aponta)",
    ),
    "O13": (
        OCR_WRITER,
        "        if (comTexto.Length == 0)",
        "        if (comTexto.Length < 0)",
        "a recusa de camada vazia (grava um PDF identico sem texto nenhum)",
    ),
    "O14": (
        OCR_BATCH,
        "            ct.ThrowIfCancellationRequested();\n"
        "\n"
        "            OcrPage pagina;",
        "            if (pages.Count < 0)\n"
        "            {\n"
        "                ct.ThrowIfCancellationRequested();\n"
        "            }\n"
        "\n"
        "            OcrPage pagina;",
        "o cancelamento ENTRE paginas (o lote ignora o token e vai ate o fim)",
    ),
    "O15": (
        OCR_BATCH,
        "            progress?.Report(new OcrProgress(",
        "            if (restantes == 0) progress?.Report(new OcrProgress(",
        "o progresso por pagina (so reporta no fim: a barra fica parada)",
    ),
    "O16": (
        OCR_BATCH,
        "            catch (Exception ex) when (ex is not OperationCanceledException)",
        # O tipo excluido TEM de ser o que o teste lanca: com
        # `InvalidTimeZoneException` (primeira tentativa) o filtro mutado
        # continuava capturando a `InvalidDataException` do motor falso e o
        # mutante sobrevivia sem provar nada. Aqui o catch passa a deixar
        # escapar exatamente a excecao de pagina corrompida.
        "            catch (Exception ex) when (ex is not InvalidDataException)",
        "a tolerancia a pagina com defeito (uma pagina ruim derruba o lote inteiro)",
    ),
    "O17": (
        OCR_ENGINE,
        "                if (vao > mediana * ParagraphGapFraction)",
        "                if (vao > mediana * ParagraphGapFraction * 100.0)",
        "a quebra de paragrafo (o documento inteiro vira um paragrafo so)",
    ),
    "O18": (
        OCR_SKIA,
        "            Cv2.CvtColor(rgba, bgr, ColorConversionCodes.BGRA2BGR);",
        "            Cv2.CvtColor(rgba, bgr, ColorConversionCodes.RGBA2BGR);",
        # RGBA2BGR (e nao RGBA2RGB): no OpenCV, RGBA2RGB e BGRA2BGR sao os dois
        # "larga o alfa" e NAO trocam nada — o mutante seria equivalente ao
        # original e sobrevivia sem provar nada sobre o teste. RGBA2BGR e que
        # troca vermelho por azul de verdade.
        "a ordem dos canais (B,G,R,A lido como R,G,B,A: vermelho vira azul)",
    ),
    # --- S20: edicao de pagina escaneada -----------------------------------
    # Cada uma desliga UMA decisao que a S20 entrega: um passo da mascara, a
    # escolha do fundo, uma regra do planejador, um limite do desenho ou uma
    # garantia da gravacao incremental.
    "V01": (
        IMG_MASK,
        "        Cv2.Threshold(diff, ink, threshold, 255, ThresholdTypes.Binary);",
        "        Cv2.Threshold(diff, ink, threshold, 255, ThresholdTypes.BinaryInv);",
        "o mapa de tinta (a mascara marca o FUNDO em vez da tinta: vira a caixa toda)",
    ),
    "V02": (
        IMG_MASK,
        "    double InkThreshold = 40.0,\n"
        "    int Padding = 2,\n"
        "    double RuleRunFraction = 0.8)",
        "    double InkThreshold = 40.0,\n"
        "    int Padding = 0,\n"
        "    double RuleRunFraction = 0.8)",
        "a dilatacao da mascara (sobra o halo de antialiasing em volta de cada letra)",
    ),
    "V03": (
        IMG_MASK,
        "        var minimo = (int)Math.Ceiling(rect.Width * opt.RuleRunFraction);",
        "        var minimo = (int)Math.Ceiling(rect.Width * opt.RuleRunFraction * 1000);",
        "a poupanca da pauta (a reconstrucao abre um buraco na regua)",
    ),
    "V04": (
        IMG_MASK,
        "        if (opt.Padding > 0)\n"
        "        {\n"
        "            using var kernel = Cv2.GetStructuringElement(\n"
        "                MorphShapes.Rect, new Size((2 * opt.Padding) + 1, (2 * opt.Padding) + 1));\n"
        "            Cv2.Dilate(mask, mask, kernel);\n"
        "        }\n"
        "\n"
        "        // A pauta sai DEPOIS da dilata\u00e7\u00e3o, e a ordem n\u00e3o \u00e9 detalhe: dilatar uma\n"
        "        // linha de pauta j\u00e1 limpa a traria de volta, porque o texto encosta nela\n"
        "        // (descendentes) e o kernel de 5x5 alcan\u00e7a duas linhas. Limpar depois\n"
        "        // devolve a pauta intacta \u2014 e a pauta com um buraco \u00e9 t\u00e3o vis\u00edvel quanto\n"
        "        // o fantasma que a sess\u00e3o existe para evitar.\n"
        "        var preservedRows = 0;\n"
        "        foreach (var rect in retangulos)\n"
        "        {\n"
        "            ct.ThrowIfCancellationRequested();\n"
        "            preservedRows += ClearRuleRows(mask, rect, opt);\n"
        "        }",
        "        var preservedRows = 0;\n"
        "        foreach (var rect in retangulos)\n"
        "        {\n"
        "            ct.ThrowIfCancellationRequested();\n"
        "            preservedRows += ClearRuleRows(mask, rect, opt);\n"
        "        }\n"
        "\n"
        "        if (opt.Padding > 0)\n"
        "        {\n"
        "            using var kernel = Cv2.GetStructuringElement(\n"
        "                MorphShapes.Rect, new Size((2 * opt.Padding) + 1, (2 * opt.Padding) + 1));\n"
        "            Cv2.Dilate(mask, mask, kernel);\n"
        "        }",
        "a ORDEM limpar-pauta-depois-de-dilatar (dilatar depois devolve a pauta a mascara)",
    ),
    "V05": (
        IMG_BG,
        "    double FlatnessThreshold = 6.0,",
        "    double FlatnessThreshold = 1000.0,",
        "a decisao liso x estruturado (tudo vira cor dominante: a sombra perde o gradiente)",
    ),
    "V06": (
        IMG_BG,
        "        area.SetTo(new Scalar(medida.Median.B, medida.Median.G, medida.Median.R), areaMask);",
        "        area.SetTo(new Scalar(255, 255, 255), areaMask);",
        "a cor do fundo vinda do PAPEL (vira branco fixo: papel cinza sai com remendo branco)",
    ),
    "V07": (
        IMG_BG,
        "    int RingWidth = 8,",
        "    int RingWidth = 0,",
        "a moldura de onde sai a medida do fundo (sem amostra nenhuma a cor do papel vira branco)",
    ),
    "V08": (
        IMG_BG,
        "        if (mask.Rows != page.Rows || mask.Cols != page.Cols)",
        "        if (mask.Rows > page.Rows * 100 || mask.Cols > page.Cols * 100)",
        "a recusa de mascara de outro tamanho (mascara menor passa e reconstroi o lugar errado)",
    ),
    "V09": (
        SE_PLAN,
        "        kind is PageKind.Scanned or PageKind.Mixed;",
        "        kind is not PageKind.Vector;",
        "a regra so-SCANNED/MIXED (pagina digital entra: o texto vetorial vira desenho)",
    ),
    "V10": (
        SE_PLAN,
        "    public const int TolerancePx = 1;",
        "    public const int TolerancePx = 100;",
        "a tolerancia de 1 px entre o bitmap do OCR e a imagem (200 dpi passa por 300 dpi)",
    ),
    "V11": (
        SE_PLAN,
        "    public const double LowConfidenceThreshold = 0.85;",
        "    public const double LowConfidenceThreshold = 0.0;",
        "o aviso de confianca baixa (a regiao duvidosa fica indistinguivel da confiavel)",
    ),
    "V12": (
        SE_PLAN,
        "            if (Math.Abs(imagem.WidthInSamples - page.BitmapWidth) <= TolerancePx",
        "            if (Math.Abs(imagem.WidthInSamples - page.BitmapHeight) <= TolerancePx",
        "a correlacao imagem<->OCR por DIMENSAO (largura comparada com altura: nunca casa)",
    ),
    "V13": (
        SE_DRAW,
        "        var escala = Math.Clamp(bruta, opt.MinHorizontalScale, opt.MaxHorizontalScale);",
        "        var escala = bruta;",
        "o limite da escala horizontal (o texto novo estoura o espaco do antigo)",
    ),
    "V14": (
        SE_DRAW,
        "    public const double PreviewZoom = 4.0;",
        "    public const double PreviewZoom = 1.0;",
        "o zoom 400% do preview (o fantasma de 1 px deixa de ser visivel antes de aplicar)",
    ),
    "V15": (
        SE_BRIDGE,
        "                    rgb[destinoPx] = linha[origemPx + 2];\n"
        "                    rgb[destinoPx + 1] = linha[origemPx + 1];\n"
        "                    rgb[destinoPx + 2] = linha[origemPx];",
        "                    rgb[destinoPx] = linha[origemPx];\n"
        "                    rgb[destinoPx + 1] = linha[origemPx + 1];\n"
        "                    rgb[destinoPx + 2] = linha[origemPx + 2];",
        "a ordem RGB na saida (B,G,R copiado como se fosse R,G,B: vermelho vira azul)",
    ),
    "V16": (
        "src/PDFStudio.ScannedEdit/ScannedEditWriter.cs",
        "            comTexto = WithReplacedText(comTexto, resultado.Edit.UpdatedText);\n        }\n\n        var linhas = updateLayer\n            ? SearchableTextLayerBuilder.FromOcr(comTexto, pageWidthPt, pageHeightPt).Lines\n            : null;",
        "            comTexto = WithReplacedText(comTexto, resultado.Edit.UpdatedText);\n        }\n\n        var linhas = SearchableTextLayerBuilder.FromOcr(comTexto, pageWidthPt, pageHeightPt).Lines;",
        "o updateLayer=false (a camada e gravada mesmo quando o usuario pediu so a imagem)",
    ),
    "V17": (
        SE_WRITE,
        "            if (!trocado && objeto.Id == updated.Id)",
        "            if (!trocado)",
        "a troca da linha por Id (troca a PRIMEIRA linha em vez da editada)",
    ),
    "V18": (
        OCR_WRITER,
        "        if (patches.Count == 0)\n"
        "        {\n"
        "            throw new ArgumentException(\n"
        "                \"Nenhuma regiao editada; nao ha o que gravar.\", nameof(patches));\n"
        "        }",
        "        if (patches.Count < 0)\n"
        "        {\n"
        "            throw new ArgumentException(\n"
        "                \"Nenhuma regiao editada; nao ha o que gravar.\", nameof(patches));\n"
        "        }",
        "a recusa de gravacao sem regiao (grava um arquivo identico e diz que salvou)",
    ),
    "V19": (
        OCR_WRITER,
        "                .Where(numero => !IsOcrLayerObject(sourceBytes, objectMap, numero))",
        "                .Where(numero => true)",
        "a remocao da camada velha do /Contents (duas camadas: a busca acha o valor antigo)",
    ),
    "V20": (
        OCR_WRITER,
        "        if (!image.CanReplaceInPlace)\n"
        "        {\n"
        "            var porque = image.IsInline",
        "        if (image.CanReplaceInPlace && image.Id.Length < 0)\n"
        "        {\n"
        "            var porque = image.IsInline",
        "a recusa de imagem inline/Form XObject no gravador (ultimo portao antes de gravar)",
    ),
    "V21": (
        OCR_WRITER,
        "            && patches.Any(p => p.SharedReferenceCount > 1 && !p.AllowShared);",
        "            && patches.Any(p => p.SharedReferenceCount > 1 && p.AllowShared);",
        "a confirmacao do XObject compartilhado (recusa quando confirmado, grava quando nao)",
    ),
    # --- S20a: pagina com /Rotate (correcao da revisao S20) ----------------
    # A sessao entrega UM portao. As tres mutacoes medem as tres coisas que ele
    # tem de fazer: recusar, dizer POR QUE, e nao recusar o que nao deve.
    "Y01": (
        SE_PLAN,
        "        if (pageRotation != 0)",
        # Condicao impossivel nao-literal: `if (false)` nao compila sob
        # -warnaserror (CS0162, codigo inalcancavel). Mesmo idioma do resto do
        # harness.
        "        if (pageRotation > int.MaxValue)",
        "o portao da rotacao (a pagina com /Rotate volta a ser aceita e a imagem sai girada)",
    ),
    "Y02": (
        SE_PLAN,
        '        $"A pagina tem /Rotate {rotation}: o OCR reconhece sobre a pagina EXIBIDA (ja girada) e a " +',
        '        $"A pagina tem /Rotate: o OCR reconhece sobre a pagina EXIBIDA (ja girada) e a " +',
        "o numero da rotacao na mensagem (recusa sem dizer QUAL pagina esta girada)",
    ),
    "Y03": (
        SE_PLAN,
        "        if (pageRotation != 0)",
        # A inversao: recusa o que NAO tem rotacao. E o mutante que prova que o
        # controle tem dente — sem ele, "recusar sempre" passaria nos testes do
        # achado e derrubaria a sessao inteira.
        "        if (pageRotation == 0)",
        "o sentido do portao (recusa pagina sem /Rotate e aceita a girada)",
    ),

    # --- S21: leitura de layout -------------------------------------------
    # Cada uma desliga UMA decisao que a S21 precisa ter acertado para o DOCX
    # sair legivel. As ancoras sao de UMA linha sempre que possivel; onde o
    # trecho aparece duas vezes (o espaco do `w:t`, que o paragrafo e a celula
    # escrevem), a ancora inclui o comentario acima para ficar unica.
    "L01": (
        LAY_LINE,
        "        return gap > options.SpaceGapFactor * style.FontSizePt;",
        "        return gap > (options.SpaceGapFactor * 10) * style.FontSizePt;",
        "o espaco entre dois objetos da mesma linha (as palavras saem coladas)",
    ),
    "L02": (
        LAY_LINE,
        "            if (current.Count > 0 && Math.Abs(current[0].Baseline - item.Baseline) <= tolerance)",
        "            if (current.Count > 0 && Math.Abs(current[0].Baseline - item.Baseline) <= tolerance / 10)",
        "a tolerancia de linha de base (uma linha visual vira varias)",
    ),
    "L03": (
        LAY_LINE,
        "            if (span.Text.Length > bestLength)",
        "            if (span.Text.Length > bestLength + 1000)",
        "o estilo dominante por numero de CARACTERES (volta a ser o do primeiro trecho)",
    ),
    "L04": (
        LAY_ENGINE,
        "            var column = ColumnDetector.IndexOf(columns, left);",
        "            var column = 0;",
        "a divisao da linha por coluna (a coluna da direita fica vazia e o texto embola)",
    ),
    "L05": (
        LAY_PAR,
        "        return line.Box.Right - bodyLeft >= options.WrappedLineFillRatio * width;",
        # A regra ANTERIOR, em pontos: e o defeito medido no real-04, onde 3 dos
        # 16 paragrafos do Word saiam partidos em dois. Esta e a mutacao que
        # prova que o limiar em FRACAO tem dente.
        "        return bodyRight - line.Box.Right <= Math.Max(line.FontSizePt, options.IndentTolerancePt);",
        "o limiar em fracao da medida (volta a folga fixa em pontos: paragrafo de texto a esquerda parte)",
    ),
    "L06": (
        LAY_PAR,
        "        if (shifted && Math.Abs(previous.Box.CenterX - next.Box.CenterX) > tolerance)",
        "        if (shifted && Math.Abs(previous.Box.CenterX - next.Box.CenterX) > (100 * tolerance))",
        "a excecao da centralizacao (bloco centralizado vira um paragrafo por linha; recuo deixa de separar)",
    ),
    "L07": (
        LAY_HEAD,
        "        !line.IsBlank && line.FontSizePt >= options.HeadingSizeFactor * body;",
        "        !line.IsBlank && line.FontSizePt >= (10 * options.HeadingSizeFactor) * body;",
        "o limiar de titulo (nenhum titulo e reconhecido)",
    ),
    "L08": (
        LAY_HF,
        "            return headers.TryGetValue(key, out var h) && h >= options.HeaderMinPages;",
        "            return headers.TryGetValue(key, out var h) && h >= (options.HeaderMinPages + 100);",
        "a repeticao que promove a faixa a cabecalho (a faixa superior volta a ser corpo)",
    ),
    "L09": (
        # O digito tem de entrar ELE MESMO na chave, e nao '#'. A variavel do
        # `foreach` chama-se `c`: escrever `ch` deixa o mutante sem compilar
        # (CS0103) e a mutacao nao chega a medir nada.
        LAY_HF,
        "                    sb.Append('#');",
        "                    sb.Append(c);",
        "a normalizacao do digito na chave de comparacao (rodape numerado deixa de repetir)",
    ),
    "L10": (
        LAY_TABLE,
        "                span.Box.Left - previousRight.Value > options.CellGapFactor * line.FontSizePt)",
        "                span.Box.Left - previousRight.Value > (options.CellGapFactor * 100) * line.FontSizePt)",
        "o corte de celula por lacuna (nenhuma tabela e reconhecida)",
    ),

    # --- S21: escrita do DOCX ---------------------------------------------
    "F01": (
        OFF_WORD,
        """        properties.AppendChild(new Color
        {
            Val = $"{style.Color.R:X2}{style.Color.G:X2}{style.Color.B:X2}",
        });""",
        """        properties.AppendChild(new FontSize
        {
            Val = Math.Round(style.FontSizePt * 2).ToString(CultureInfo.InvariantCulture),
        });""",
        "a ORDEM dos filhos de w:rPr (color sai, sz entra duas vezes: o validador acusa e o Word oferece reparo)",
    ),
    "F02": (
        OFF_WORD,
        "            Val = Math.Round(style.FontSizePt * 2).ToString(CultureInfo.InvariantCulture),",
        "            Val = Math.Round(style.FontSizePt).ToString(CultureInfo.InvariantCulture),",
        "o meio-ponto do corpo da fonte (o texto sai com metade do tamanho)",
    ),
    "F03": (
        OFF_WORD,
        """                // Sem `xml:space="preserve"` o Word come o espaco das pontas, e
                // "palavra palavra" viraria "palavrapalavra" quando o trecho
                // seguinte comeca com espaco.
                Space = SpaceProcessingModeValues.Preserve,""",
        """                // Sem `xml:space="preserve"` o Word come o espaco das pontas, e
                // "palavra palavra" viraria "palavrapalavra" quando o trecho
                // seguinte comeca com espaco.
                Space = SpaceProcessingModeValues.Default,""",
        "o `xml:space=\"preserve\"` (o Word come o espaco das pontas e cola as palavras)",
    ),
    "F04": (
        OFF_WORD,
        """        new TopBorder { Val = BorderValues.Single, Size = 4 },
        new LeftBorder { Val = BorderValues.Single, Size = 4 },
        new BottomBorder { Val = BorderValues.Single, Size = 4 },""",
        """        new TopBorder { Val = BorderValues.Single, Size = 4 },
        new BottomBorder { Val = BorderValues.Single, Size = 4 },
        new LeftBorder { Val = BorderValues.Single, Size = 4 },""",
        "a ORDEM dos filhos de w:tblBorders (left depois de bottom: arquivo invalido)",
    ),
    "F05": (
        OFF_WORD,
        # A mutacao original trocava `914400.0 / 72.0` por `12700.0` — e o mesmo
        # NUMERO (914400/72 = 12700 exato), entao era um mutante EQUIVALENTE:
        # nenhum teste poderia mata-lo, e ele nao media nada. A unidade errada
        # que interessa e a outra do par: twip no lugar de EMU (20x menor).
        "        var cx = (long)Math.Round(Math.Max(widthPt, 1) * EmuPerPoint);",
        "        var cx = (long)Math.Round(Math.Max(widthPt, 1) * TwipsPerPoint);",
        "a unidade da largura da imagem (EMU trocado por twip: a figura sai 20x menor)",
    ),
    "F06": (
        OFF_WORD,
        # `var id = 1u;` deixava o campo `_nextDrawingId` sem uso e o mutante
        # nao compilava sob `-warnaserror` (CS0414). Ler o campo sem incrementar
        # compila e e o defeito que interessa: duas figuras com o mesmo id.
        "        var id = _nextDrawingId++;",
        "        var id = _nextDrawingId;",
        "a unicidade do id do desenho (duas figuras com o mesmo wp:docPr/@id)",
    ),
    "F07": (
        OFF_WORD,
        "        return new SectionGeometry(page.WidthPt, page.HeightPt, margin);",
        "        return new SectionGeometry(DefaultMarginPt * 2, page.HeightPt, margin);",
        "o tamanho de pagina vindo do PDF (toda secao sai com a largura padrao)",
    ),
    "F08": (
        OFF_WORD,
        "    private const double TwipsPerPoint = 20.0;",
        "    private const double TwipsPerPoint = 1.0;",
        "o fator twip (a pagina sai 20x menor que o original)",
    ),
    "F09": (
        LAY_ENGINE,
        "        draft.Kind is PageKind.Scanned or PageKind.Unknown ||",
        "        draft.Kind is PageKind.Unknown ||",
        "o portao do modo Fidelidade para pagina digitalizada (o scan sai como texto de OCR)",
    ),

    # ------------------------------------------------------------------ S24 --
    #
    # Compressao (PDFStudio.Compression). O filtro e `FullyQualifiedName~S24` e
    # cobre as cinco classes da sessao: decisao (analyzer/perfis), leitura de
    # pixels, pipeline, gravacao+compactacao e deduplicacao.
    #
    # K01 PRECISOU de um teste novo (`Folga_de_5_por_cento_evita_reamostragem_
    # inutil`): sem a fronteira medida, baixar a tolerancia para 1.0 nao muda
    # nada em nenhum caso existente — os testes so tinham 288 dpi (muito acima)
    # e 72 dpi (muito abaixo). Mutacao que nao muda nada em nenhum teste e o
    # "SOBREVIVEU" que parece lacuna de teste mas e mutacao mal escolhida.
    "K01": (
        "src/PDFStudio.Compression/CompressionAnalyzer.cs",
        "    private const double ResampleTolerance = 1.05;",
        "    private const double ResampleTolerance = 1.0;",
        "a folga de 5% antes de reamostrar (205,7 dpi passa a ser reamostrado a toa)",
    ),
    "K02": (
        "src/PDFStudio.Compression/CompressionAnalyzer.cs",
        "        if (image.EffectiveDpi <= targetDpi * ResampleTolerance)",
        "        if (image.EffectiveDpi <= 0)",
        "o portao de nunca ampliar (72 dpi passa a ser reamostrado para 200)",
    ),
    "K03": (
        "src/PDFStudio.Compression/CompressionProfile.cs",
        "        CompressionProfile.Lossless => null,",
        "        CompressionProfile.Lossless => 150.0,",
        "o perfil sem perda nao ter alvo de dpi (passa a degradar imagem)",
    ),
    "K04": (
        "src/PDFStudio.Compression/ImageDeduplicator.cs",
        "        if (!nome.StartsWith('/'))",
        "        if (nome.StartsWith('/'))",
        "a barra do nome do recurso no operador Do (grava 'Im1 Do', que e invalido)",
    ),
    "K05": (
        "src/PDFStudio.Compression/CompressionWriter.cs",
        "if (porId.TryGetValue(staged.Id, out var image) && image.Replacement is not null)",
        "if (porId.TryGetValue(staged.Id, out var image) && image.Replacement is null)",
        "a limpeza do pedido de troca (o modelo fica apontando para temporario apagado)",
    ),
    "K06": (
        "src/PDFStudio.Compression/CompressionWriter.cs",
        "                Copiar(sourcePath, intermediario);",
        "                _ = File.Exists(sourcePath);",
        "a copia quando nao ha nada a comprimir (a saida deixa de existir)",
    ),
    "K07": (
        "src/PDFStudio.Compression/ImageDeduplicator.cs",
        "        sha.AppendData(rgb);",
        "        _ = rgb.Length;",
        "a assinatura dos pixels (duas imagens diferentes viram duplicata)",
    ),
    "K08": (
        "src/PDFStudio.Compression/CompressionWriter.cs",
        "                if (r.Applied)",
        "                if (!r.Applied)",
        "o flag de compactacao (compactar deixa de ser reportado)",
    ),
    "K09": (
        "src/PDFStudio.Compression/CompressionAnalyzer.cs",
        "        if (image.IsImageMask || image.BitsPerComponent == 1)\n"
        "            return ImageCodecKind.Ccitt;",
        "        if (image.IsImageMask || image.BitsPerComponent == 1)\n"
        "            return ImageCodecKind.Flate;",
        "o codec de 1bpc/mascara (preto e branco deixa de ir para CCITT)",
    ),

    # --- S24, segunda parte: o PREVIEW do dialogo de perfil ---------------
    #
    # K10..K19 medem o que o usuario LE antes de decidir (CompressionPreview,
    # CompressionSizes e o medidor de streams). Sao decisoes diferentes das
    # K01..K09: la se mede o que estraga o ARQUIVO, aqui o que estraga a
    # DECISAO — e um preview errado nao deixa rastro em arquivo nenhum.
    #
    # MUTACAO DESCARTADA ANTES DE ENTRAR, medida e nao suposta: trocar
    # `SavedFraction ?? 0.0` por `SavedFraction ?? 1.0` nao muda nada
    # observavel. Quando `SavedFraction` e nulo, `OriginalBytes` e zero, e nesse
    # caso `Estimar` ja devolveu nulo — o texto sai pelo ramo do "nao foi
    # possivel estimar" e nunca chega na linha do `??`. Mutante equivalente e
    # imortal: apareceria como SOBREVIVEU fingindo ser lacuna de teste.
    #
    # MUTACAO DESCARTADA, a segunda: inverter o portao
    # `if (EstimatedBytes is not { } depois)` para `is { } depois` NAO COMPILA
    # (CS0165 — `depois` deixa de estar atribuido no caminho de baixo). O
    # relatorio diria NAO-COMPILOU, que nao mede nada.
    "K10": (
        "src/PDFStudio.Compression/CompressionPreview.cs",
        '        < 1024L => $"{bytes} B",',
        '        < 512L => $"{bytes} B",',
        "a fronteira do byte (900 bytes passa a ser exibido como '0,9 KB')",
    ),
    "K11": (
        "src/PDFStudio.Compression/CompressionPreview.cs",
        '        < 1024L * 1024 => $"{bytes / 1024.0:0.0} KB",',
        '        < 1024L * 1024 => $"{bytes / 1000.0:0.0} KB",',
        "a base 1024 do quilobyte (4096 bytes vira '4,1 KB', diferente do Explorer)",
    ),
    "K12": (
        "src/PDFStudio.Compression/CompressionPreview.cs",
        r'        return pontos <= 0 ? "0 %" : $"\u2212{pontos:0} %";',
        r'        return pontos < 0 ? "0 %" : $"\u2212{pontos:0} %";',
        "o zero sem sinal na porcentagem (reducao nula sai como '-0 %')",
    ),
    "K13": (
        "src/PDFStudio.Compression/CompressionPreview.cs",
        r'        return pontos <= 0 ? "0 %" : $"\u2212{pontos:0} %";',
        r'        return pontos <= 0 ? "0 %" : $"-{pontos:0} %";',
        "o sinal de menos tipografico (U+2212 vira hifen)",
    ),
    "K14": (
        "src/PDFStudio.Compression/CompressionPreview.cs",
        "        if (!TemGanhoEmImagem)",
        "        if (TemGanhoEmImagem)",
        "o ramo do perfil que nao reamostra (a explicacao sai no perfil errado)",
    ),
    "K15": (
        "src/PDFStudio.Compression/CompressionPreview.cs",
        "    public bool TemGanhoEmImagem => ImagesToResample > 0;",
        "    public bool TemGanhoEmImagem => ImagesToResample >= 0;",
        "a definicao de 'mexe em imagem' (todo perfil passa a dizer que reamostra)",
    ),
    "K16": (
        "src/PDFStudio.Compression/CompressionPreview.cs",
        "        if (originalBytes <= 0)",
        "        if (originalBytes < 0)",
        "o tamanho de origem desconhecido (arquivo de 0 byte ganha estimativa)",
    ),
    "K17": (
        "src/PDFStudio.Compression/CompressionPreview.cs",
        "        return Math.Max(0L, originalBytes - plano.KnownBytesBefore + depois);",
        "        return Math.Max(0L, originalBytes - plano.KnownBytesBefore - depois);",
        "a devolucao do que a imagem passa a pesar (sinal trocado na estimativa)",
    ),
    "K18": (
        "src/PDFStudio.Compression/CompressionPreview.cs",
        "                decisao.StreamBytes is null && tamanhos.TryGetValue(decisao.Id, out var bytes)",
        "                tamanhos.TryGetValue(decisao.Id, out var bytes)",
        "o respeito a medida que o analisador ja tinha (o mapa sobrescreve o certo)",
    ),
    "K19": (
        "src/PDFStudio.Compression/ImageStreamSizer.cs",
        "        if (imagens.Count == 0)",
        "        if (imagens.Count > 0)",
        "o documento sem imagem nao abrir o arquivo (abre, e tropeca em PDF protegido)",
    ),

    # --- S24, terceira parte: o NOME da saida e o RELATORIO medido ----------
    #
    # K20/K21 medem o nome do arquivo comprimido; K22..K24 e K26, o texto do
    # resultado medido; K25, a regra que decide qual perfil exige confirmacao.
    #
    # K20 e a mutacao que mais importa desta leva: zerar o sufixo faz o nome
    # SUGERIDO ser igual ao do original, e aceitar o "Salvar como" sem editar
    # nada passaria a gravar por cima do documento de origem — exatamente o que
    # a compressao promete nao fazer. Por isso o teste que a mata e o
    # `O_nome_sugerido_nunca_e_o_do_original`, e nao um de formatacao.
    #
    # MUTACAO DESCARTADA antes de entrar: trocar `IsNullOrWhiteSpace` por
    # `IsNullOrEmpty` no CompactionNote nao muda nada observavel — o writer so
    # grava ali o motivo devolvido pelo compactador, que nunca e espaco em
    # branco. Mutante equivalente e imortal.
    "K20": (
        "src/PDFStudio.Compression/CompressionOutput.cs",
        '    public const string Sufixo = "-comprimido";',
        '    public const string Sufixo = "";',
        "o sufixo da saida (o nome sugerido passa a ser o do proprio original)",
    ),
    "K21": (
        "src/PDFStudio.Compression/CompressionOutput.cs",
        "        var nome = Path.GetFileNameWithoutExtension(origem) + Sufixo + Path.GetExtension(origem);",
        "        var nome = Path.GetFileName(origem) + Sufixo + Path.GetExtension(origem);",
        "a extensao no nome sugerido (vira 'relatorio.pdf-comprimido.pdf')",
    ),
    "K22": (
        "src/PDFStudio.Compression/CompressionReport.cs",
        "        resultado.FileBytesSaved < 0",
        "        resultado.FileBytesSaved <= 0",
        "a fronteira do arquivo que cresceu (economia de zero passa a dizer 'cresceu')",
    ),
    "K23": (
        "src/PDFStudio.Compression/CompressionReport.cs",
        "            resultado.ImagesResampled > 0",
        "            resultado.ImagesResampled >= 0",
        "a contagem de imagens reamostradas (o relatorio sempre diz que reamostrou)",
    ),
    "K24": (
        "src/PDFStudio.Compression/CompressionReport.cs",
        "        if (resultado.Skipped.Count > 0)",
        "        if (resultado.Skipped.Count >= 0)",
        "o bloco das imagens que ficaram de fora (aparece mesmo vazio)",
    ),
    "K25": (
        "src/PDFStudio.Compression/CompressionProfile.cs",
        "        profile is CompressionProfile.Extreme;",
        "        profile is CompressionProfile.Compact;",
        "qual perfil exige confirmacao (o Compacto passa a avisar, o Extremo nao)",
    ),
    "K26": (
        "src/PDFStudio.Compression/CompressionReport.cs",
        "        if (!string.IsNullOrWhiteSpace(resultado.CompactionNote))",
        "        if (string.IsNullOrWhiteSpace(resultado.CompactionNote))",
        "o motivo de nao ter compactado (some justamente quando existe)",
    ),

    # ------------------------------------------------------------------ S26 --
    #
    # Lote (PDFStudio.Batch). O filtro e `FullyQualifiedName~S26` e cobre a
    # classe unica da sessao, que mede planejamento, catalogo, validacao e
    # execucao.
    #
    # ATENCAO — W01 MUDOU DE ARQUIVO nesta janela. O sufixo da saida saiu do
    # `BatchPlanner` (dicionario privado) e virou `BatchCatalog.SufixoDe`: a
    # tela mostra o sufixo e o planejador grava o arquivo, e duas listas
    # separadas podiam discordar sem nada acusar. A ancora antiga
    # (`[BatchOperation.Comprimir] = "-comprimido",`) deixou de existir; a
    # mutacao continua medindo a MESMA coisa, agora no novo dono.
    "W01": (
        "src/PDFStudio.Batch/BatchCatalog.cs",
        '            "-comprimido",',
        '            "",',
        "o sufixo da saida (vazio, o planejador recusa TODOS os arquivos)",
    ),
    "W02": (
        "src/PDFStudio.Batch/BatchPlanner.cs",
        "            if (!vistos.Add(cheio))",
        "            if (vistos.Add(cheio))",
        "a guarda de repetido (invertida: recusa o primeiro e aceita o repetido)",
    ),
    "W03": (
        "src/PDFStudio.Batch/BatchPlanner.cs",
        '            if (!".pdf".Equals(Path.GetExtension(source), StringComparison.OrdinalIgnoreCase))',
        '            if (!".pdfx".Equals(Path.GetExtension(source), StringComparison.OrdinalIgnoreCase))',
        "o filtro de PDF (nenhum arquivo passa)",
    ),
    "W04": (
        "src/PDFStudio.Batch/BatchRunner.cs",
        "                        File.Move(temporario, item.OutputPath, overwrite: true);",
        "                        _ = temporario.Length;",
        "a gravacao atomica (o resultado nunca chega a saida)",
    ),
    # W05 mede a LIMPEZA do temporario, nao o rethrow do cancelamento.
    #
    # MUTACAO EQUIVALENTE, medida e descartada (mesmo caso da V07 da S20):
    # tirar o `throw;` do `catch (OperationCanceledException)` nao muda nada
    # observavel — o proprio `Parallel.ForEachAsync` lanca o OCE quando o token
    # e cancelado, entao o `cancelado` do relatorio fica true de qualquer jeito.
    # O `throw;` e garantia ESTRUTURAL (nao depende do comportamento do
    # Parallel), nao uma decisao observavel: nenhum teste pode distingui-lo.
    # O id passou a medir a outra decisao da mesma funcao — o lixo que sobra.
    "W05": (
        "src/PDFStudio.Batch/BatchRunner.cs",
        "                            Apagar(temporario);",
        "                            _ = temporario.Length;",
        "a limpeza do temporario (cancelar espalha *.tmp na pasta de saida)",
    ),
    # Duas regras do harness bateram aqui antes de achar uma mutacao valida:
    #   `throw;`     -> CS0168 (o `ex` fica sem uso) sob -warnaserror;
    #   `throw ex;`  -> CA2200 (rethrow troca a pilha) — analisador, tambem erro.
    # Excecao NOVA usa o `ex`, compila e propaga: e o que o teste precisa ver.
    "W06": (
        "src/PDFStudio.Batch/BatchRunner.cs",
        "                            falhas.Add((item.SourcePath, ex.Message));",
        '                            throw new Exception("propagado", ex);',
        "o isolamento da falha (um item com defeito derruba o lote inteiro)",
    ),
    "W07": (
        "src/PDFStudio.Batch/BatchRunner.cs",
        "                    MaxDegreeOfParallelism = opcoes.Efetivo,",
        "                    MaxDegreeOfParallelism = 1,",
        "o paralelismo configuravel (tudo vira sequencial)",
    ),

    # ---- S26, segundo corte: catalogo, validacao e a ponte de protecao ----
    #
    # O QUE ESTAS MUTACOES MEDEM: nao "a funcao foi chamada", e sim o que o
    # usuario recebe. Um lote que diz "100 de 100 concluidos" com zero arquivos
    # protegidos, ou que oferece uma operacao que falha em todos os arquivos,
    # sao os dois piores resultados possiveis desta sessao — e os dois passam
    # por qualquer teste que so confira "nao estourou".
    "W08": (
        "src/PDFStudio.Batch/BatchCatalog.cs",
        "            Disponivel: false,\n            SemMotorDeOcr),",
        "            Disponivel: true,\n            SemMotorDeOcr),",
        "a disponibilidade do OCR (a tela passa a oferecer o que falha em tudo)",
    ),
    # W09: o fallback do sufixo para um enum fora da lista. Sufixo VAZIO faria
    # a saida cair exatamente sobre o original — e o planejador, ao ver que a
    # saida e a origem, RECUSA o arquivo. Ou seja: sem o fallback o lote nao
    # destroi nada, ele simplesmente nao faz nada, em silencio.
    "W09": (
        "src/PDFStudio.Batch/BatchCatalog.cs",
        '        Obter(operacao)?.Sufixo ?? "-processado";',
        '        Obter(operacao)?.Sufixo ?? "";',
        "o sufixo de reserva (operacao desconhecida perde o sufixo)",
    ),
    # `=> false` seria a mutacao mais direta, mas deixa o parametro `operacao`
    # sem uso — e este projeto ja perdeu tempo com mutante que nao compila.
    # Comparar com a OUTRA operacao usa o parametro e muda a mesma coisa.
    "W10": (
        "src/PDFStudio.Batch/BatchCatalog.cs",
        "        operacao == BatchOperation.Proteger;",
        "        operacao == BatchOperation.Comprimir;",
        "quem exige senha (proteger deixa de exigir; comprimir passa a exigir)",
    ),
    "W11": (
        "src/PDFStudio.Batch/BatchRequest.cs",
        "        if (pedido.Arquivos is null || pedido.Arquivos.Count == 0)",
        "        if (pedido.Arquivos is null)",
        "a guarda de lista vazia (lote sem arquivo comeca e nao faz nada)",
    ),
    "W12": (
        "src/PDFStudio.Batch/BatchRequest.cs",
        "            && string.IsNullOrWhiteSpace(pedido.Senha))",
        "            && string.IsNullOrEmpty(pedido.Senha))",
        "senha de espacos (arquivo sai 'protegido' com senha impossivel de digitar)",
    ),
    "W13": (
        "src/PDFStudio.Batch/BatchRequest.cs",
        "            && !pedido.AvisoDeDegradacaoAceito)",
        "            && pedido.AvisoDeDegradacaoAceito)",
        "a confirmacao do perfil que degrada (invertida: so roda se NAO aceitou)",
    ),
    "W14": (
        "src/PDFStudio.Batch/BatchOperations.cs",
        "            if (!resultado.Sucesso)",
        "            if (resultado.Sucesso)",
        "a recusa virando falha (engolida, o relatorio diria 100 de 100)",
    ),
    "W15": (
        "src/PDFStudio.Batch/BatchOperations.cs",
        "            var resultado = proteger(item.SourcePath, temporario, ct);",
        "            var resultado = proteger(item.OutputPath, temporario, ct);",
        "a origem entregue a operacao (protegeria a saida, que ainda nao existe)",
    ),
    "W16": (
        "src/PDFStudio.Batch/BatchOperations.cs",
        "    public static BatchOutcome Ok { get; } = new(true, null);",
        "    public static BatchOutcome Ok { get; } = new(false, null);",
        "o significado do sucesso (toda protecao bem-sucedida vira falha)",
    ),
    # W17/W18: arrastar pasta. A inversao do `Directory.Exists` faz TODO arquivo
    # solto cair no ramo de pasta, onde o `GetFiles` estoura IOException e o
    # catch o transforma em "nao foi possivel ler a pasta" — ou seja, nenhum
    # arquivo entra no lote e o usuario ve uma lista de recusas que nao
    # descrevem nada. E o pior tipo de defeito: silencioso e com a cara de
    # "o programa nao gosta dos meus arquivos".
    "W17": (
        "src/PDFStudio.Batch/BatchPlanner.cs",
        "            if (!Directory.Exists(source))",
        "            if (Directory.Exists(source))",
        "a separacao pasta x arquivo (todo arquivo solto vira 'pasta ilegivel')",
    ),
    # W18 mede "um nivel so". NAO existe mutacao para o `Array.Sort` da mesma
    # funcao: no NTFS o `GetFiles` ja volta em ordem alfabetica (arvore B do
    # indice de diretorio), entao desligar a ordenacao nao muda NADA observavel
    # aqui — seria mutante equivalente e imortal, aparecendo no relatorio como
    # lacuna de teste. E o mesmo defeito do `914400.0/72.0` da S21.
    "W18": (
        "src/PDFStudio.Batch/BatchPlanner.cs",
        '                    source, "*.pdf", SearchOption.TopDirectoryOnly);',
        '                    source, "*.pdf", SearchOption.AllDirectories);',
        "a profundidade do arrasto (uma pasta traz o disco inteiro)",
    ),
    # W19 e W20 mutam a MESMA linha, no MESMO arquivo: as duas funcoes escrevem
    # `linhas.Add($"  {Path.GetFileName(caminho)}: {motivo}")`. A ancora inclui o
    # `foreach` acima para ficar unica — sem isso o `apply.py` acusaria
    # ANCORA-AMBIGUA (2 ocorrencias) e NENHUMA das duas seria medida. Mesma
    # correcao do D04 na S14d.
    #
    # CUIDADO COM A INDENTACAO: o `foreach` do BatchPlan esta em 8 espacos e o do
    # BatchReport em 12 — sao aninhamentos diferentes. A primeira versao do W20
    # copiou a indentacao do W19 e o preflight do run.sh acusou
    # `INDETERMINADO (old=0, new=0)` antes de gastar 20 minutos de mutacao.
    #
    # W19: o relatorio e o UNICO produto do lote que sobrevive ao fechamento da
    # janela — e o texto que o usuario copia. Sem o nome do arquivo, cem falhas
    # viram cem linhas de motivo identico e nenhuma pista de onde olhar.
    "W19": (
        "src/PDFStudio.Batch/BatchModel.cs",
        "            foreach (var (caminho, motivo) in Falhas)\n"
        "            {\n"
        '                linhas.Add($"  {Path.GetFileName(caminho)}: {motivo}");',
        "            foreach (var (caminho, motivo) in Falhas)\n"
        "            {\n"
        '                linhas.Add($"  {motivo}");',
        "o nome do arquivo no relatorio de falhas (falha sem endereco)",
    ),
    # W20 mede a mesma coisa do outro lado: o que ficou DE FORA do lote. Sem o
    # nome, "3 arquivos ficaram de fora" nao diz quais tres — e o usuario que
    # arrastou um .docx no meio da pasta nunca descobre que ele nao entrou.
    "W20": (
        "src/PDFStudio.Batch/BatchModel.cs",
        "        foreach (var (caminho, motivo) in Skipped)\n"
        "        {\n"
        '            linhas.Add($"  {Path.GetFileName(caminho)}: {motivo}");',
        "        foreach (var (caminho, motivo) in Skipped)\n"
        "        {\n"
        '            linhas.Add($"  {motivo}");',
        "o nome do arquivo na lista dos que ficaram de fora",
    ),
    # W21: a inversao de `IsCompleted` deixa o caminho NAO-pausado identico (o
    # `Task.CompletedTask` e concluido nos dois casos) e quebra so o pausado: a
    # espera volta na hora e a pausa deixa de existir. E uma mutacao de
    # comportamento unico, sem risco de travar o host de teste — o que uma
    # mutacao que trocasse o `Retomar` por nada faria, e ai o run diria
    # SOBREVIVEU por timeout, que e falso negativo do pior tipo.
    "W21": (
        "src/PDFStudio.Batch/BatchPauseGate.cs",
        "        if (!espera.IsCompleted)",
        "        if (espera.IsCompleted)",
        "a espera do portao (pausar deixa de segurar qualquer item)",
    ),
    # W22: `EstaPausado` sempre falso. Nao e cosmetico: a tela usa isso para
    # trocar "Pausar" por "Continuar" — com ele mentindo, o botao nunca muda e o
    # usuario nao tem como retomar.
    "W22": (
        "src/PDFStudio.Batch/BatchPauseGate.cs",
        "                return _portao is not null;",
        "                return false;",
        "o estado de pausa (a tela nunca oferece 'continuar')",
    ),

    # ------------------------------------------------------------------ S25 --
    #
    # Seguranca (PDFStudio.Security). O que esta em jogo aqui nao e "a funcao
    # foi chamada": e se o arquivo entregue esta protegido de verdade. Cada
    # mutacao abaixo corresponde a uma afirmacao que o usuario acredita quando
    # usa a tela — e que so se sustenta se houver teste que a meça.
    "G01": (
        "src/PDFStudio.Security/PdfPermissions.cs",
        "            permissao = abertura;",
        "            permissao = null;",
        "a senha de permissao quando so ha senha de abertura (cai no "
        "--allow-insecure, que produz PDF que abre sem senha)",
    ),
    "G02": (
        "src/PDFStudio.Security/PdfPermissions.cs",
        "        if (abertura is null && permissao is null)",
        "        if (abertura is not null && permissao is not null)",
        "a recusa de proteger sem senha (gera um PDF 'protegido' sem senha)",
    ),
    "G03": (
        "src/PDFStudio.Security/PdfPermissions.cs",
        "    public static IReadOnlyList<int> BitsAceitos { get; } = [128, 256];",
        "    public static IReadOnlyList<int> BitsAceitos { get; } = [40, 128, 256];",
        "a recusa de 40 bits (volta a produzir criptografia quebravel)",
    ),
    "G04": (
        "src/PDFStudio.Security/PdfProtector.cs",
        "            if (plano.ExigeSenhaParaAbrir && !estado.ExigeSenhaParaAbrir)",
        "            if (plano.ExigeSenhaParaAbrir && estado.ExigeSenhaParaAbrir)",
        "a conferencia depois de escrever (protecao de fachada passa a ser "
        "entregue; e a verificacao recusa justamente o arquivo correto)",
    ),
    "G05": (
        "src/PDFStudio.Security/PdfUnprotector.cs",
        "        if (string.IsNullOrWhiteSpace(senha))",
        "        if (string.IsNullOrEmpty(senha))",
        "a exigencia de senha para remover (senha so de espacos passa adiante)",
    ),
    "G06": (
        "src/PDFStudio.Security/PdfUnprotector.cs",
        "        if (!antes.SenhaConferiu)",
        "        if (antes.SenhaConferiu)",
        "a recusa com senha errada (o qpdf e chamado mesmo assim)",
    ),
    "G07": (
        "src/PDFStudio.Security/PdfUnprotector.cs",
        "        if (!antes.IsEncrypted)",
        "        if (antes.IsEncrypted)",
        "o atalho de arquivo sem protecao (diz 'nao ha senha' so quando ha)",
    ),
    # A armadilha do --show-encryption, medida na sessao: ele sai com CODIGO 0
    # tanto para "sem criptografia" quanto para "senha errada". Se a leitura de
    # "exige senha" parar de reconhecer a frase, o inspector passa a dizer que
    # um PDF protegido abre livre — o erro na pior direcao possivel.
    "G08": (
        "src/PDFStudio.Security/ProtectionStatus.cs",
        '        var exigeSenha = texto.Contains("Incorrect password supplied", '
        "StringComparison.Ordinal);",
        '        var exigeSenha = texto.Contains("senha incorreta fornecida", '
        "StringComparison.Ordinal);",
        "a leitura de 'exige senha' (o codigo de saida 0 engana quem confia nele)",
    ),
    "G09": (
        "src/PDFStudio.Security/SecretRedactor.cs",
        "    private static readonly string[] Prefixos =\n"
        "    [\n"
        '        "--password=",\n'
        '        "--user-password=",\n'
        '        "--owner-password=",\n'
        "    ];",
        "    private static readonly string[] Prefixos =\n"
        "    [\n"
        '        "--nao-e-senha=",\n'
        "    ];",
        "a redacao do log (a senha passa a ir inteira para o arquivo de log)",
    ),
    "G10": (
        "src/PDFStudio.Security/SignatureGate.cs",
        "        if (!usuarioConfirmou)",
        "        if (usuarioConfirmou)",
        "a ordem aviso-edicao (edita sem confirmar; confirma e nao edita)",
    ),
    # G11 nao derruba o "esta assinado?": a varredura de bytes acha /Type /Sig
    # na fixture. O que ela derruba e a ORIGEM — e e isso que importa, porque a
    # varredura nao enxerga dentro de ObjStm, que e o caso dos PDFs reais.
    "G11": (
        "src/PDFStudio.Security/SignatureDetector.cs",
        '                    && string.Equals(tipo.GetString(), "/Sig", '
        "StringComparison.Ordinal))",
        '                    && string.Equals(tipo.GetString(), "/SigX", '
        "StringComparison.Ordinal))",
        "a leitura semantica do --json (cai para varredura, que nao ve ObjStm)",
    ),
    "G12": (
        "src/PDFStudio.Security/PdfPermissions.cs",
        '            "--modify=" + (Editar ? "all" : "none"),',
        '            "--modify=" + "all",',
        "a permissao de editar (somente-leitura passa a permitir edicao)",
    ),
    "G13": (
        "src/PDFStudio.Security/PdfPermissions.cs",
        "        if (bits == 128)",
        "        if (bits == 999)",
        "o AES em 128 bits (sem ele a chave cai em RC4)",
    ),
    "G14": (
        "src/PDFStudio.Security/PdfProtector.cs",
        "            File.Move(temporario, destino, overwrite: true);\n"
        "\n"
        "            return new SecurityOperationResult(\n"
        "                Sucesso: true,\n"
        "                Arquivo: destino,\n"
        "                Mensagem: plano.ExigeSenhaParaAbrir",
        "            _ = temporario.Length;\n"
        "\n"
        "            return new SecurityOperationResult(\n"
        "                Sucesso: true,\n"
        "                Arquivo: destino,\n"
        "                Mensagem: plano.ExigeSenhaParaAbrir",
        "a gravacao atomica (o protegido nunca chega ao destino)",
    ),
    "G15": (
        "src/PDFStudio.Security/PdfProtector.cs",
        "        if (string.Equals(\n"
        "                Path.GetFullPath(origem), Path.GetFullPath(destino),\n"
        "                StringComparison.OrdinalIgnoreCase))\n"
        "        {\n"
        "            var falha = SecurityOperationResult.Falha(\n"
        '                destino, "Proteger sobrescreveria o original: escolha '
        'outro destino.");',
        "        if (string.Equals(\n"
        "                Path.GetFullPath(origem), Path.GetFullPath(destino) + \".x\",\n"
        "                StringComparison.OrdinalIgnoreCase))\n"
        "        {\n"
        "            var falha = SecurityOperationResult.Falha(\n"
        '                destino, "Proteger sobrescreveria o original: escolha '
        'outro destino.");',
        "a guarda de nao sobrescrever o original (proteger passa a destruir)",
    ),
    # G16 vem de um DEFEITO ACHADO DEPOIS do primeiro run: num arquivo que nao e
    # PDF, o qpdf sai com 2 e nao escreve NADA em stdout. Sem a guarda de texto
    # vazio, a saida vazia cai no ramo "criptografado" e o lixo passa a ser
    # descrito como "protegido, abre sem senha" — a tela pediria uma senha que
    # nao existe. E o erro na mesma direcao da G08: afirmar protecao onde ha
    # apenas ausencia de leitura.
    "G16": (
        "src/PDFStudio.Security/ProtectionStatus.cs",
        "        if (string.IsNullOrWhiteSpace(texto))",
        "        if (texto.Length < 0)",
        "a guarda de saida vazia (arquivo ilegivel vira 'protegido')",
    ),
    # --- S22a: o formato numerico do XLSX e as decisoes da S22 --------------
    #
    # Q01..Q04 sao o que a revisao da S22 pediu: cada uma desliga UM formato que
    # o exportador declara e que nenhum teste afirmava. As quatro so foram
    # mortas depois que `S22FormatoTests` entrou (o teste le o pacote GRAVADO e
    # confere o `StyleIndex` da celula, o `NumberFormatId` do `CellFormat` e o
    # `FormatCode` do `NumberingFormat`).
    "Q01": (
        OFF_XLSX,
        "                style = 3;",
        "                style = 2;",
        "o formato de MOEDA: a celula de `R$ 4,50` vira numero puro (164)",
    ),
    "Q02": (
        OFF_XLSX,
        "                new CellFormat { NumberFormatId = 165, ApplyNumberFormat = true },",
        "                new CellFormat { NumberFormatId = 165 },",
        "o ApplyNumberFormat da moeda: o formato fica DECLARADO e nao aplicado",
    ),
    "Q03": (
        OFF_XLSX,
        "                style = 5;",
        "                style = 2;",
        "o formato de DATA: a data vira numero de duas casas (o serial OADate cru)",
    ),
    "Q04": (
        OFF_XLSX,
        '                new NumberingFormat { NumberFormatId = 165, FormatCode = "\\"R$\\" #,##0.00" }),',
        '                new NumberingFormat { NumberFormatId = 165, FormatCode = "#,##0.00" }),',
        "o SIMBOLO R$ no codigo do formato de moeda (o valor continua certo)",
    ),
    "Q05": (
        OFF_XLSX,
        "                style = isHeaderRow && options.BoldHeader ? 1u : 0u;",
        "                style = 0u;",
        "o negrito do cabecalho (a linha 0 sai igual ao corpo)",
    ),
    "Q06": (
        OFF_XLSX,
        "        if (table.MergedRegions.Count > 0)",
        "        if (table.MergedRegions.Count > 1)",
        "a mesclagem quando ha UMA regiao so (o caso comum)",
    ),
    "Q07": (
        OFF_XLSX,
        "        if (tables.Count == 0)",
        "        if (tables.Count < 0)",
        "o portao 'sem tabela, sem arquivo': gera XLSX vazio em vez de avisar",
    ),
    "Q08": (
        OFF_XLSX,
        "                if (last.ColumnCount == table.ColumnCount)",
        "                if (last.ColumnCount == table.ColumnCount + 1)",
        "a continuacao de quebra de pagina numa so folha (MergeContinuations)",
    ),
    "Q09": (
        TBL_CONV,
        "        if (data.All(c => IsCurrency(c.Text)))",
        "        if (data.All(c => IsPercentage(c.Text)))",
        "a PRECEDENCIA da moeda sobre o percentual (coluna de R$ vira texto)",
    ),
    "Q10": (
        TBL_CONV,
        "            if (first[c].IsEmpty)",
        "            if (!first[c].IsEmpty)",
        "a guarda de celula vazia no cabecalho (nenhuma tabela tem cabecalho)",
    ),
    # --- S23a: a proporcao, o fundo de fidelidade e o slide ------------------
    #
    # R01..R03 sao a proporcao. O teste antigo afirmava so `Cx`; agora os dois
    # eixos e a RAZAO sao afirmados, e e a razao que pega a troca de eixo — o
    # `Cx` sozinho nao pega, porque trocar os eixos muda o `Cx` para o valor do
    # `Cy` e vice-versa, e um teste que so olha a largura ve "outro numero" sem
    # saber se esta certo.
    "R01": (
        OFF_PPTX,
        "            presentationPart.Presentation.Append(new P.SlideSize { Cx = (int)slideW, Cy = (int)slideH });",
        "            presentationPart.Presentation.Append(new P.SlideSize { Cx = (int)slideH, Cy = (int)slideW });",
        "os DOIS eixos do slide: a largura e a altura trocam de lugar (a razao inverte)",
    ),
    "R02": (
        OFF_PPTX,
        "        var landscape = pages.Count == 0 || pages.All(p => p.WidthPt >= p.HeightPt);",
        "        var landscape = pages.Count == 0;",
        "a deteccao de pagina DEITADA (toda pagina vira slide 4:3)",
    ),
    "R03": (
        OFF_PPTX,
        "        var landscape = pages.Count == 0 || pages.All(p => p.WidthPt >= p.HeightPt);",
        "        var landscape = pages.Count > 0;",
        "a deteccao de pagina EM PE (toda pagina vira slide 16:9)",
    ),
    # R04..R06 sao o modo Fidelidade. O teste antigo so conferia que existia um
    # `<a:blip>`; agora o relacionamento e resolvido, a imagem e DECODIFICADA, o
    # tamanho e conferido contra o render de 150 dpi, a tinta e medida e os
    # fundos de paginas diferentes tem de ser diferentes.
    "R04": (
        OFF_PPTX,
        "        var useFidelityBackdrop = settings.Mode == ExportMode.Fidelity &&",
        "        var useFidelityBackdrop = settings.Mode == ExportMode.Editable &&",
        "o modo do fundo: o EDITAVEL passa a virar imagem de pagina (o negativo do 'Nao fazer')",
    ),
    "R05": (
        OFF_PPTX,
        "                                  _pages.TryGetPageImage(page.PageIndex, out backdrop) &&",
        "                                  _pages.TryGetPageImage(int.MaxValue, out backdrop) &&",
        "a pagina pedida a fonte: uma pagina que nao existe, entao o fundo nunca entra",
    ),
    "R06": (
        OFF_PPTX,
        "                                  _pages.TryGetPageImage(page.PageIndex, out backdrop) &&",
        "                                  _pages.TryGetPageImage(0, out backdrop) &&",
        "a pagina rasterizada: todo slide recebe o fundo da pagina 1",
    ),
    "R07": (
        OFF_PPTX,
        "            for (var i = 0; i < document.Pages.Count; i++)",
        "            for (var i = 0; i < Math.Min(1, document.Pages.Count); i++)",
        "a contagem de slides: so a primeira pagina vira slide",
    ),
    "R08": (
        OFF_PPTX,
        "                if (block.Spans.Count > 0 && !string.IsNullOrEmpty(block.Text))",
        "                if (block.Spans.Count > 0 && string.IsNullOrEmpty(block.Text))",
        "o texto do slide: nenhum bloco de texto e emitido",
    ),
    "R09": (
        OFF_PPTX,
        '                    Uri = "http://schemas.openxmlformats.org/drawingml/2006/table",',
        '                    Uri = "http://schemas.openxmlformats.org/drawingml/2006/chart",',
        "o tipo do GraphicData: a tabela vira um grafico que nao existe",
    ),
    "R10": (
        OFF_PPTX,
        "        var columns = Math.Max(1, table.ColumnCount);",
        "        var columns = Math.Max(1, table.ColumnCount - 1);",
        "a ultima coluna da tabela: a grade sai com uma coluna a menos",
    ),
    "R11": (
        OFF_PPTX,
        "    private const double HighConfidence = 0.5;",
        "    private const double HighConfidence = 1.1;",
        "o portao de confianca da fidelidade: nada fica editavel sobre o fundo",
    ),
    # --- S20b: onde ficam os modelos e em que escala rasterizar ---------------
    #
    # N01..N08 sao o plano de raster (OcrRasterPlan, ScannedEdit) e N09..N11
    # sao o localizador (OcrModelLocator, OCR). Os dois sao o elo que a S20
    # nunca precisou: os testes da S20 DESENHAM o scan e nunca renderizam um
    # PDF de verdade, entao "em que escala renderizar para cair na grade da
    # imagem" nao tinha quem o medisse.
    "N01": (
        SE_RASTER,
        "        return amostras / larguraPt;",
        "        return larguraPt / amostras;",
        "a escala do render (a razao inverte: 144 dpi viram 36 dpi)",
    ),
    "N02": (
        SE_RASTER,
        "        var imagem = aproveitaveis.MaxBy(i => (long)i.WidthInSamples * i.HeightInSamples)!;",
        "        var imagem = aproveitaveis.MinBy(i => (long)i.WidthInSamples * i.HeightInSamples)!;",
        "a escolha da imagem (o logo da pagina vira o scan, a 14 dpi)",
    ),
    "N03": (
        SE_RASTER,
        "            .Where(i => i.WidthInSamples > 0 && i.HeightInSamples > 0 && i.CanReplaceInPlace)",
        "            .Where(i => i.WidthInSamples > 0 && i.HeightInSamples > 0)",
        "o filtro de imagem redefinivel (inline e Form XObject voltam a ser aceitos)",
    ),
    "N04": (
        SE_RASTER,
        "        && Math.Abs(AlturaEsperada - Imagem.HeightInSamples) <= ScannedEditPlanner.TolerancePx;",
        "        && Math.Abs(AlturaEsperada - Imagem.HeightInSamples) < ScannedEditPlanner.TolerancePx;",
        "a tolerancia da grade (1 px de arredondamento passa a recusar a pagina)",
    ),
    "N05": (
        SE_RASTER,
        "        var altura = (int)Math.Round(pagina.HeightPt * escala);",
        "        var altura = (int)Math.Round(pagina.WidthPt * escala);",
        "a altura esperada do bitmap (toda pagina passa a ser recusada)",
    ),
    "N06": (
        SE_RASTER,
        "        if (pagina.WidthPt <= 0 || pagina.HeightPt <= 0)",
        "        if (pagina.WidthPt <= 0 && pagina.HeightPt <= 0)",
        "a guarda de pagina sem dimensao (so recusa quando os DOIS eixos faltam)",
    ),
    "N07": (
        SE_RASTER,
        '                $"proporcao: renderizar na largura da imagem daria {largura}x{altura} px, " +',
        '                $"proporcao: o render nao cai na grade da imagem, " +',
        "os numeros das duas grades no motivo (sobra a recusa, sem dizer quais)",
    ),
    "N08": (
        SE_RASTER,
        "        if (amostras <= 0)",
        "        if (amostras < 0)",
        "a guarda da divisao (imagem sem amostras vira escala zero em vez de erro)",
    ),
    "N09": (
        OCR_LOC,
        "            atual = atual.Parent;",
        "            atual = null;",
        "a subida pela arvore (so o diretorio do executavel e procurado)",
    ),
    "N10": (
        OCR_LOC,
        "        if (extras is not null)",
        # A primeira tentativa foi `if (extras is null)`, que NAO COMPILA: o
        # `foreach` de dentro passa a iterar sobre um `IEnumerable` que a
        # analise de nulidade sabe ser nulo, e o CS8602 vira erro sob
        # -warnaserror. Mutante que nao compila nao mede nada (regra 2). A
        # negacao tem de vir de uma condicao impossivel nao-literal, como em
        # R01/Y01 — aqui, um `Count` negativo.
        "        if (extras is not null && lista.Count < 0)",
        "a lista de extras (o caminho legado de %LOCALAPPDATA% deixa de ser procurado)",
    ),
    "N11": (
        OCR_LOC,
        "            if (!OcrModelSet.TryFromDirectory(candidato, out var modelos, out _))",
        "            if (OcrModelSet.TryFromDirectory(candidato, out var modelos, out _))",
        "o sentido da busca (o primeiro caminho SEM modelos e o devolvido como achado)",
    ),

    # --- S20b parte 2: o servico de OCR da pagina (PageOcrService, H01..H08) --
    #
    # B01..B08. A classe de teste e a mesma do raster (S20bPageOcrServiceTests);
    # quem pega cada um esta no mapa ALVO do run.sh.
    "H01": (
        SRC_OCR_SERVICO,
        "        if (!planoRaster.BateComAGrade)",
        "        if (planoRaster.BateComAGrade)",
        "o portao da grade (o OCR roda num bitmap que o planejador recusara)",
    ),
    "H02": (
        SRC_OCR_SERVICO,
        "        using var bitmap = render(planoRaster.Escala, ct);",
        "        using var bitmap = render(planoRaster.Escala * 0.5, ct);",
        "a escala do render (o OCR roda a metade do dpi da imagem)",
    ),
    "H03": (
        SRC_OCR_SERVICO,
        "        if (!ocr.HasText)",
        "        if (ocr.HasText)",
        "o portao de OCR vazio (pagina em branco entra no fluxo de edicao)",
    ),
    "H04": (
        SRC_OCR_SERVICO,
        "        var plano = ScannedEditPlanner.Plan(classificacao, ocr, pagina.ImageObjects, pagina.Rotation);",
        "        var plano = ScannedEditPlanner.Plan(classificacao, ocr, pagina.ImageObjects, 0);",
        "a rotacao entregue ao planejador (o portao de /Rotate para de ver o numero)",
    ),
    "H05": (
        SRC_OCR_SERVICO,
        "        var ocr = _engine.Recognize(bitmap, pagina.PageIndex, _preprocessamento, ct);",
        "        var ocr = _engine.Recognize(bitmap, pagina.PageIndex, null, ct);",
        "a amarracao do pre-processamento (a escolha da tela nao chega ao motor)",
    ),
    "H06": (
        SRC_OCR_SERVICO,
        "        var camada = SearchableTextLayerBuilder.FromOcr(\n            ocr, pagina.WidthPt, pagina.HeightPt);",
        "        SearchablePageText? camada = null;\n        if (pagina.WidthPt > double.MaxValue)\n        {\n            camada = SearchableTextLayerBuilder.FromOcr(\n                ocr, pagina.WidthPt, pagina.HeightPt);\n        }",
        "a camada pesquisavel (o OCR roda, mas nada volta para gravar)",
    ),
    "H07": (
        SRC_OCR_SERVICO,
        '                "a classificacao da pagina ainda nao chegou (S08); nao ha como decidir " +\n                "se a pagina e escaneada antes do OCR terminar.");',
        '                "a pagina nao pode ser processada.");',
        "o motivo da recusa sem classificacao (a tela diz 'nao pode' sem dizer por que)",
    ),
    "H08": (
        SRC_OCR_SERVICO,
        "            ocr,\n            plano,\n            camada);",
        "            ocr,\n            plano,\n            null);",
        "a devolucao da camada no outcome (Ok=true volta sem texto pesquisavel)",
    ),
    # --- S10a: journal versionado, janela de coalescing e atomicidade --------
    #
    # J01..J03 sao o journal (versao e linha truncada), J04 e a ordem
    # Push/Append da armadilha 5, J05 e a escrita atomica do workspace, e
    # J06..J08 sao a janela de coalescing e o acoplamento das duas constantes
    # de versao.
    "J01": (
        SE_JOURNAL,
        "            if (record.Version != FormatVersion)",
        "            if (record.Version != FormatVersion && records.Count < 0)",
        "a validacao da versao no ReadAll (registro de outra versao volta a carregar)",
    ),
    "J02": (
        SE_JOURNAL,
        "            catch (System.Text.Json.JsonException) when (i == linhas.Length - 1)",
        "            catch (System.Text.Json.JsonException) when (i == linhas.Length)",
        "a tolerancia a ultima linha truncada (nenhuma linha e tolerada)",
    ),
    "J03": (
        SE_JOURNAL,
        "                throw new JournalVersionException(record.Version, FormatVersion, i + 1);",
        "                throw new JournalVersionException(record.Version, FormatVersion, 0);",
        "o numero da linha na recusa (a mensagem deixa de dizer onde)",
    ),
    "J04": (
        SE_SESSION,
        "        Stack.Push(command);\n        Journal.Append(command.Serialize());",
        "        Journal.Append(command.Serialize());\n        Stack.Push(command);",
        "a ordem da armadilha 5 (o journal passa a gravar ANTES do Execute)",
    ),
    "J05": (
        WS,
        '            File.Move(tempPath, System.IO.Path.Combine(workspacePath, "source.pdf"));',
        '            File.Copy(tempPath, System.IO.Path.Combine(workspacePath, "source.pdf"));',
        "a atomicidade da copia (o temp do workspace nao e mais removido)",
    ),
    "J06": (
        CMD_EDITTEXT,
        "        if (delta < TimeSpan.Zero || delta > CoalesceWindow)",
        "        if (delta > CoalesceWindow)",
        "o guarda de monotonicidade (timestamp fora de ordem volta a coalescer)",
    ),
    "J07": (
        CMD_EDITTEXT,
        "    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(200);",
        "    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromDays(365);",
        "a janela de coalescing (nunca expira: digitacao de horas vira uma entrada so)",
    ),
    "J08": (
        CMD_EDITTEXT,
        "    public static int CurrentVersion => CommandJournal.FormatVersion;",
        "    public static int CurrentVersion => CommandJournal.FormatVersion + 1;",
        "o acoplamento das duas constantes de versao (todo registro novo e recusado na leitura)",
    ),
    # J09/J10 sao a armadilha 13: o default do dialogo de recovery. O default
    # "descartar" e exatamente o defeito que a armadilha descreve — perder
    # edicao por um Enter apressado.
    "J09": (
        RECOVERY,
        "            true,\n            false,\n            $\"Ha {comandos}",
        "            true,\n            true,\n            $\"Ha {comandos}",
        "o default do dialogo (com trabalho pendente, o padrao passa a ser DESCARTAR)",
    ),
    "J10": (
        WS,
        "        if (!File.Exists(JournalPath))",
        "        if (!File.Exists(JournalPath) && JournalPath.Length < 0)",
        "a guarda de journal ausente (workspace sem journal passa a dizer que tem trabalho)",
    ),
    # --- S11ba: estilo e insercao de texto (fechamento da revisao) ----------
    #
    # Cada uma desliga UMA decisao que a S11b entrega ao arquivo.
    #
    # E01 precisa do teste corrigido: `RestauracaoDaCor_*` escolhia RGB
    # 51/102/153, que dao EXATAMENTE 0.2/0.4/0.6 — o mesmo texto do operador do
    # arquivo. Os dois caminhos produziam a mesma string e o mutante
    # SOBREVIVEU: o teste nao media a decisao que o nome dele anuncia. O RGB do
    # teste passou a ser 50/100/150 (nao representavel em 4 casas) e ha uma
    # assercao de controle contra o texto reconstruido.
    "E01": (
        TEXTENGINE,
        "        restoreColor = obj.FillColorOperator ?? ColorOperator(obj.FillColor);",
        "        restoreColor = ColorOperator(obj.FillColor);",
        "a volta da cor (reconstruida do RGB em vez do operador que estava no arquivo)",
    ),
    "E02": (
        WRITER,
        '                case "q":\n                    qDepth++;\n                    break;\n',
        '                case "q":\n                    break;\n',
        "a contagem de `q` no balanco do estado grafico (pagina com q/Q balanceado passa a ser recusada)",
    ),
    "E03": (
        WRITER,
        "        return qDepth == 0 && btDepth == 0;\n",
        "        return btDepth == 0;\n",
        "o veredito de neutralidade (o `q` aberto no fim do stream deixa de ser visto)",
    ),
    "E04": (
        INSERTIONLAYOUT,
        "        var perCharacter = LayoutEngine.ContainsCjk(paragraph);\n",
        "        var perCharacter = false;\n",
        "a quebra por caractere em CJK (chines passa a quebrar por espaco, que nao tem)",
    ),
    "E05": (
        INSERTIONLAYOUT,
        "            TextAlignment.Center => Math.Max(0, (request.BoxWidthPt - width) / 2),\n"
        "            TextAlignment.Right => Math.Max(0, request.BoxWidthPt - width),\n",
        "            TextAlignment.Center => Math.Max(0, request.BoxWidthPt - width),\n"
        "            TextAlignment.Right => Math.Max(0, (request.BoxWidthPt - width) / 2),\n",
        "o alinhamento (centro e direita trocados entre si)",
    ),
    "E06": (
        TEXTENGINE,
        "        if (layout.FontScale < 1.0)\n"
        "        {\n"
        "            return Reject(\n"
        "                TextEditLevel.Reflow, obj, newText, state, encoding, dropKerning,\n"
        '                $"Com o estilo pedido o texto so cabe reduzindo a fonte a " +\n',
        "        if (layout.FontScale < 0.0)\n"
        "        {\n"
        "            return Reject(\n"
        "                TextEditLevel.Reflow, obj, newText, state, encoding, dropKerning,\n"
        '                $"Com o estilo pedido o texto so cabe reduzindo a fonte a " +\n',
        "a recusa em vez de reduzir sozinho (o estilo passa a reduzir a fonte sem perguntar)",
    ),
    "E07": (
        WRITER,
        '        sb.Append("q\\n");\n        sb.Append("BT\\n");\n',
        '        sb.Append("BT\\n");\n',
        "o `q` que isola o trecho novo (sem ele, Tr/Tz/Ts/Tc/Tf/cor/Tm vazam para o resto do stream)",
    ),
    # --- S11da: as decisoes da S11d que a revisao cobrou (R1/R2) ------------
    #
    # I01..I04 sao o planejador de insercao de texto; I05 e o writer. Os ids
    # NAO sao T01..T05 como o rascunho da sessao pedia: T01..T09 ja sao as
    # ancoras da S11c, e a regra 4 (id unico no dicionario INTEIRO) aborta o
    # apply quando a chave se repete — foi exatamente o que cegou a S20a.
    #
    # I02 NAO pode trocar os cantos entre si: `FromEdges` ordena, e o mutante
    # ficaria EQUIVALENTE (regra 1) e sobreviveria a teste nenhum. A mutacao
    # tira a ordenacao — constroi a caixa com x1-x0/y1-y0, sem Min/Abs — e o
    # arrasto invertido sai com largura negativa.
    #
    # I05 e a referencia ORIGINAL dentro do array de /Contents: sem ela o
    # stream original fica orfao e o leitor ve so o bloco novo. Quem pega e a
    # byte-identidade do stream 0 afirmada pelo S11dEvidenceTests (o
    # TextInsertionTests tambem a afirma, e fica fora do filtro de proposito).
    "I01": (
        INSERT_PLANNER,
        "        if (BoxProblem(box) is { } problema)\n        {\n            return Recusa(problema, draft, box);\n        }",
        "        if (BoxProblem(box) is { } problema && box.Width < 0)\n        {\n            return Recusa(problema, draft, box);\n        }",
        "a recusa da caixa pequena (o gesto invalido passa a ir para o motor)",
    ),
    "I02": (
        INSERT_PLANNER,
        "    public static ModelBounds NormalizeBox(double x0, double y0, double x1, double y1) =>\n        ModelBounds.FromEdges(x0, y0, x1, y1);",
        "    public static ModelBounds NormalizeBox(double x0, double y0, double x1, double y1) =>\n        new(x0, y0, x1 - x0, y1 - y0);",
        "a normalizacao dos cantos (arrastar de baixo para cima da caixa com largura negativa)",
    ),
    "I03": (
        INSERT_PLANNER,
        "        return maior + 1;",
        "        return 1;",
        "a sequencia maior+1 (a segunda insercao na pagina reusa p0/new1 e os ids colidem)",
    ),
    "I04": (
        INSERT_PLANNER,
        "        if (box.Width < MinimumBoxWidthPt)",
        "        if (box.Width < 0)",
        "o piso de largura da caixa (a caixa de 5 pt passa e o motor recebe o gesto invalido)",
    ),
    "I05": (
        WRITER,
        "            var newValue = existing.StartsWith('[')\n                ? existing[..existing.LastIndexOf(']')].TrimEnd() + \" \" + reference + \" ]\"\n                : \"[\" + existing + \" \" + reference + \"]\";",
        "            var newValue = existing.StartsWith('[')\n                ? existing[..existing.LastIndexOf(']')].TrimEnd() + \" \" + reference + \" ]\"\n                : \"[\" + reference + \"]\";",
        "a referencia original no array de /Contents (o stream original fica orfao e o leitor ve so o bloco novo)",
    ),
    # --- S27a: triagem de pagina e o transporte real do slot Jev -----------
    #
    # O leg da S27 nao existia (R3 da revisao): nem caso no run.sh nem
    # mutacoes aqui. Este corte mede o slot inteiro: teoria de resposta, faixa
    # de ambiguidade, recusas e o transporte DE SUBPROCESSO que a S27a
    # entregou (stdin/stdout, exit != 0, kill de arvore, teto). Prefixo U:
    # primeira letra livre do dicionario (S confundiria com o filtro de
    # sessao; T ja era do TextStylePlanner).
    #
    # DESCARTADAS com nota (regra 1 — equivalentes ou imortais):
    #   StandardOutputEncoding = UTF8 -> tirar: so e distinguivel se a code
    #     page do host NAO for UTF-8; mutante condicional ao ambiente, o
    #     mesmo criterio da nota NTFS do lote (S26).
    #   ThrowIfCancellationRequested POS-WhenAll -> cobre so a micro-corrida
    #     entre o WhenAll e o acesso ao ExitCode; nenhum teste deterministico
    #     distingue — imortal por desenho.
    #   WriteAsync sem o token -> o OCE vira IOException e cai no catch
    #     generico; so um transporte-real cancelado DURANTE a escrita
    #     distinguiria — nao existe, ficaria SOBREVIVENTE de mentira.
    #   Kill(false) -> sem NETO no teste de teto seria equivalente ao kill de
    #     arvore; o teste da S27a lanca neto do mesmo executavel (a contagem
    #     nao volta ao basal sem tree-kill) e U12 mede a decisao.
    "U01": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "            RequiresOcr: noul >= 0.5,",
        "            RequiresOcr: true,",
        "o corte do noul (toda resposta do Jev recomenda OCR, mesmo com noul 0.01)",
    ),
    "U02": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "            RequiresOcr: noul >= 0.5,",
        "            RequiresOcr: noul >= 0.99,",
        "o corte do noul (a resposta do Jev nunca decide; vira decoracao)",
    ),
    "U03": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "            Confidence: noul,",
        "            Confidence: c.Confidence,",
        "a confianca calibrada (a barra mostra a da heuristica fingindo ser do Jev)",
    ),
    "U04": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "            Source: \"jev\",",
        "            Source: \"heuristica\",",
        "a origem da decisao (a barra nao diz quando a voz veio do modelo)",
    ),
    "U05": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "            Source: \"jev\",",
        "            Source: \"jev \",",
        "o contrato de origem (texto corrompido escapa para quem consome a decisao)",
    ),
    "U06": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "        PageKind.Scanned => c.Confidence is > AmbiguidadeScannedInferior and < AmbiguidadeScannedSuperior,",
        "        PageKind.Scanned => true,",
        "a faixa de ambiguidade do scan (todo scan consulta o Jev: custo sem valor)",
    ),
    "U07": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "        PageKind.Scanned => c.Confidence is > AmbiguidadeScannedInferior and < AmbiguidadeScannedSuperior,",
        "        PageKind.Scanned => false,",
        "a faixa de ambiguidade do scan (a pagina na borda nunca e consultada)",
    ),
    "U08": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "        PageKind.Digital => c.Confidence < AmbiguidadeDigital,",
        "        PageKind.Digital => false,",
        "a ambiguidade do digital (blocos mal decodificados deixam de ser duvida)",
    ),
    "U09": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "        if (!Ambigua(heuristica) || !_opcoes.Ativa)",
        "        if (!_opcoes.Ativa)",
        "o portao da ambiguidade (o Jev e consultado para TODA pagina)",
    ),
    "U10": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "        if (!Ambigua(heuristica) || !_opcoes.Ativa)",
        "        if (!Ambigua(heuristica))",
        "o portao do adaptador desativado (o slot offline tenta executar o comando vazio)",
    ),
    "U11": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "        catch (OperationCanceledException)\n        {",
        "        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)\n        {",
        "a distincao teto/chamador (o teto do slot engole o cancelamento do chamador)",
    ),
    "U12": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "                processo.Kill(entireProcessTree: true);",
        "                processo.Kill();",
        "o kill de ARVORE (a licao da S16a: so o filho morre e o neto fica orfao)",
    ),
    "U13": (
        "src/PDFStudio.Analysis/PageTriageService.cs",
        "        if (processo.ExitCode != 0)",
        "        if (processo.ExitCode is < 0)",
        "o exit != 0 (resposta parcial de processo que saiu com erro ganha voto)",
    ),
    "C21": (
        "src/PDFStudio.ScannedEdit/ScannedEditSession.cs",
        "public double Escala => Ocr.BitmapWidth / PageWidthPt;",
        "public double Escala => Ocr.BitmapWidth / PageHeightPt;",
        "a escala do raster (pixels/pt) trocada: o render sai da grade do OCR e a sessao recusa (armadilha 2)",
    ),
    "C22": (
        "src/PDFStudio.ScannedEdit/ScannedEditSession.cs",
        "_linhaCandidata = resultado.UpdatedText;",
        "_linhaCandidata = regiao.Text;",
        "a linha do Edit nao viaja com a decisao: a camada levaria o texto ANTIGO",
    ),
    "C23": (
        "src/PDFStudio.ScannedEdit/ScannedEditSession.cs",
        "Ocr,\n            imagem,\n            _bitmapCorrente,",
        "Ocr,\n            imagem,\n            _paginaOriginal,",
        "o patch sai do bitmap original em vez do tip: a imagem gravada fica SEM a edicao",
    ),
    "C24": (
        "src/PDFStudio.ScannedEdit/ScannedEditSession.cs",
        "updateLayer: true,",
        "updateLayer: false,",
        "o patch unico sai sem camada: o texto editado nunca chega pesquisavel",
    ),
    "C25": (
        "src/PDFStudio.ScannedEdit/ScannedEditStore.cs",
        "_porPagina[ocr.PageIndex] = new ScannedPageEditState(",
        "_porPagina[0] = new ScannedPageEditState(",
        "a chave do dicionario ignora a pagina: pendencia de A vaza em B (armadilha 6)",
    ),
    "C26": (
        "src/PDFStudio.ScannedEdit/ScannedEditStore.cs",
        "ocr, plano, camada, pageWidthPt, pageHeightPt, sharedReferenceCount, []);",
        "ocr, plano, camada, pageWidthPt, pageHeightPt, sharedReferenceCount, [.. (Estado(ocr.PageIndex)?.Decisoes ?? [])]);",
        "o re-OCR PRESERVA as decisoes antigas em vez de descarta-las (elas apontam para o par anterior)",
    ),
    "C27": (
        "src/PDFStudio.ScannedEdit/ScannedEditStore.cs",
        "_porPagina[pageIndex] = estado with { Decisoes = [.. estado.Decisoes, decisao] };",
        "_porPagina[pageIndex] = estado with { Decisoes = [decisao] };",
        "a acumulacao morre: cada aplicar substitui as anteriores",
    ),
    "C28": (
        "src/PDFStudio.ScannedEdit/ScannedEditStore.cs",
        "renderPage(pageIndex, estado.Escala),",
        "renderPage(pageIndex, 1.0),",
        "o render do save ignora a escala guardada: fora da grade do OCR (armadilha 2)",
    ),
    "C29": (
        "src/PDFStudio.ScannedEdit/ScannedEditStore.cs",
        "sessao.Prever(decisao.Region, decisao.NewText, decisao.Options);\n                sessao.Aplicar();",
        "sessao.Prever(decisao.Region, decisao.NewText, decisao.Options);",
        "o save re-executa o Edit mas nunca promove: a sessao nao acumula e o patch sai nulo",
    ),
    "C30": (
        "src/PDFStudio.ScannedEdit/ScannedEditStore.cs",
        "[.. _porPagina.Values.Select(e => e.Camada)];",
        "[.. _porPagina.Values.Where(e => e.Decisoes.Count > 0).Select(e => e.Camada)];",
        "o save so-de-camada perde as paginas sem decisao (a S20b so sobrevive nas editadas)",
    ),
    "C31": (
        "src/PDFStudio.ScannedEdit/ScannedEditStore.cs",
        "Decisoes = estado.Decisoes.Take(estado.Decisoes.Count - 1).ToArray(),",
        "Decisoes = estado.Decisoes.Take(estado.Decisoes.Count).ToArray(),",
        "o desfazer devolve true sem remover (a decisao desfeita seria gravada)",
    ),
    "C32": (
        "src/PDFStudio.ScannedEdit/ScannedEditStore.cs",
        "public bool TemDecisoes => _porPagina.Values.Any(e => e.Decisoes.Count > 0);",
        "public bool TemDecisoes => true;",
        "o armazem mente que ha trabalho pendente (a cristalizacao do salvar deixa de fechar)",
    ),
    "C33": (
        "src/PDFStudio.ScannedEdit/ScannedEditWriter.cs",
        "foreach (var linha in linhasAtualizadas)\n        {\n            comTexto = WithReplacedText(comTexto, linha);\n        }\n\n        var linhas = updateLayer\n            ? SearchableTextLayerBuilder.FromOcr(comTexto, pageWidthPt, pageHeightPt).Lines",
        "foreach (var linha in linhasAtualizadas)\n        {\n            comTexto = WithReplacedText(comTexto, linha);\n        }\n\n        var linhas = updateLayer\n            ? SearchableTextLayerBuilder.FromOcr(page, pageWidthPt, pageHeightPt).Lines",
        "a camada do patch pelo tip sai do OCR original: nenhuma troca chega pesquisavel",
    ),
    # S20d - ajustes manuais: parser com cultura invariante (armadilha 10)
    # e o encaminhamento das opcoes (painel -> sessao -> Edit). A promocao
    # das opcoes na VM do painel nao tem mutante: o painel e ligar-e-notificar
    # sem teste unitario (mesmo recorte do R3 da S20b; quem prova a entrega e
    # o C36 na fronteira da sessao).
    "C34": (
        "src/PDFStudio.ScannedEdit/ScannedEditOptionsParser.cs",
        "if (!double.TryParse(\n                texto.Trim(),\n                NumberStyles.Float,\n                CultureInfo.InvariantCulture,\n                out var valor))",
        "if (!double.TryParse(\n                texto.Trim(),\n                NumberStyles.Float,\n                CultureInfo.CurrentCulture,\n                out var valor))",
        "tamanho/offset parseiam com a cultura do host: sob pt-BR, '1.5' vira 15 (armadilha 10)",
    ),
    "C35": (
        "src/PDFStudio.ScannedEdit/ScannedEditOptionsParser.cs",
        "if (hex.Length != 6 || !EHexadecimal(hex))",
        "if (hex.Length != 6 && !EHexadecimal(hex))",
        "hex de 6 digitos invalido (ex.: 'vermelho') entra sem erro: a cor errada vira pixels",
    ),
    "C36": (
        "src/PDFStudio.ScannedEdit/ScannedEditSession.cs",
        "_candidato = new ScannedEditDecision(regiao, novoTexto, opcoes ?? ScannedEditOptions.Default);",
        "_candidato = new ScannedEditDecision(regiao, novoTexto, ScannedEditOptions.Default);",
        "as opcoes do ajuste manual morrem na fronteira painel -> sessao: offset nao sai do lugar",
    ),

    # S26b - copia editavel oferecida na abertura. Os mutantes atacam a MEDIDA
    # unica do suporte (SuporteDeGravacao), o preparo (EditableCopyPreparer), a
    # linha de comando do qpdf e a delegacao do writer.
    #
    # DESCARTADAS, com nota, para nao virarem "SOBREVIVEU" fingindo lacuna:
    #  - trocar a ORDEM dos marcadores em Avaliar (Sig antes de ObjStm): nenhum
    #    teste monta um arquivo com /Type /Sig E /Type /ObjStm. A ordem entre
    #    eles e indistinguivel com o corpus sintetico - mutante equivalente.
    #  - o fallback para o temporario dentro de Preparar (pasta sem permissao):
    #    exige uma pasta somente-leitura, que o teste de unidade nao monta; o
    #    caminho e medido pela EVIDENCIA (harness), nao pela suite.
    #  - a fiacao na tela (MainViewModel.OferecerCopiaEditavelAsync): o projeto
    #    de teste nao referencia PDFStudio.App (mesmo recorte da S20b). Quem
    #    prova e a evidencia de janela.
    "S01": (
        "src/PDFStudio.Core/Editing/SuporteDeGravacao.cs",
        "public bool TemCopiaEditavel => Recusa is RecusaDeGravacao.ObjetosComprimidos\n"
        "        or RecusaDeGravacao.XRefStream\n"
        "        or RecusaDeGravacao.Linearizado;",
        "public bool TemCopiaEditavel => false;",
        "a medida diz que nao ha copia a preparar: a abertura para de oferecer (a recusa volta ao Ctrl+S)",
    ),
    "S02": (
        "src/PDFStudio.Core/Editing/SuporteDeGravacao.cs",
        'if (Contem(bytes, "/Type/ObjStm") || Contem(bytes, "/Type /ObjStm"))',
        'if (Contem(bytes, "/Type/NaoExiste"))',
        "objetos comprimidos deixam de ser recusados: o writer grava dentro de /ObjStm",
    ),
    "S03": (
        "src/PDFStudio.Core/Editing/SuporteDeGravacao.cs",
        'if (Contem(bytes, "/Type/ObjStm") || Contem(bytes, "/Type /ObjStm"))',
        'if (Contem(bytes, "/Type/ObjStm"))',
        "so a forma SEM espaco e reconhecida: quem escreve '/Type /ObjStm' passa como gravavel",
    ),
    "S04": (
        "src/PDFStudio.Core/Editing/IncrementalPatchWriter.cs",
        "        if (!suporte.PodeGravar)\n        {\n            throw new NotSupportedException(suporte.Mensagem);\n        }",
        "        if (false)\n        {\n            throw new NotSupportedException(suporte.Mensagem);\n        }",
        "o writer deixa de delegar a medida unica: a recusa some e o arquivo e gravado por cima",
    ),
    "S05": (
        "src/PDFStudio.Core/Editing/EditableCopyPreparer.cs",
        "        ocupado ??= File.Exists;",
        "        ocupado ??= _ => false;",
        "o padrao de ocupacao deixa de olhar o disco: o preparo sobrescreve a copia da sessao anterior",
    ),
    "S06": (
        "src/PDFStudio.Core/Editing/EditableCopyPreparer.cs",
        "        var pasta = Path.GetDirectoryName(Path.GetFullPath(pdfPath));",
        "        var pasta = string.Empty;",
        "a copia vai sempre para o temporario: o usuario salva num arquivo que nao escolheu",
    ),
    "S07": (
        "src/PDFStudio.Core/Editing/EditableCopyPreparer.cs",
        "        var suporte = SuporteDeGravacao.AvaliarArquivo(destino);",
        "        var suporte = SuporteDeGravacao.Gravavel;",
        "o preparo CONFIA no qpdf em vez de reconferir: copia que ainda nao grava vai para a tela",
    ),
    "S08": (
        "src/PDFStudio.Core/Editing/EditableCopyPreparer.cs",
        "        if (!_qpdf.IsAvailable)",
        "        if (_qpdf.IsAvailable && !_qpdf.IsAvailable)",
        "sem qpdf o preparo segue em frente: o usuario recebe erro de arquivo inexistente em vez do motivo",
    ),
    "S09": (
        "src/PDFStudio.Core/Editing/EditableCopyPreparer.cs",
        "                return limpa;",
        '                return "sem mensagem do qpdf";',
        "o motivo do qpdf nao chega a tela: quem le so sabe que falhou",
    ),
    "S10": (
        "src/PDFStudio.Core/Editing/QpdfTool.cs",
        '            ["--object-streams=disable", Normalize(sourcePdf), Normalize(outputPdf)],',
        '            ["--object-streams=generate", Normalize(sourcePdf), Normalize(outputPdf)],',
        "o comando do preparo e o INVERSO (gera object streams): a copia nasce com o marcador",
    ),
}


def _ids_repetidos():
    """Ids declarados mais de uma vez em MUTATIONS.

    Ver a regra 4 no cabecalho: chave repetida e silenciosa, e o `apply.py`
    passa a mutar o arquivo da OUTRA sessao. A leitura tem de ser do proprio
    fonte (com `ast`), porque depois de construido o dict ja perdeu a primeira
    definicao — conferir `MUTATIONS.keys()` nao ve a colisao.
    """
    import ast

    try:
        with io.open(__file__, encoding="utf-8") as fonte:
            arvore = ast.parse(fonte.read())
    except (OSError, SyntaxError):
        return []

    for no in arvore.body:
        if not isinstance(no, ast.Assign) or not no.targets:
            continue
        if getattr(no.targets[0], "id", None) != "MUTATIONS":
            continue

        vistos = set()
        repetidos = []
        for chave in no.value.keys:
            nome = getattr(chave, "value", None)
            if not isinstance(nome, str):
                continue
            if nome in vistos:
                repetidos.append(nome)
            else:
                vistos.add(nome)
        return sorted(set(repetidos))

    return []


def main() -> int:
    repetidos = _ids_repetidos()
    if repetidos:
        print("IDS-REPETIDOS em MUTATIONS: " + ", ".join(repetidos))
        print("O Python fica com a ultima definicao: apply.py <id> mutaria o arquivo errado.")
        return 5

    if len(sys.argv) != 2 or sys.argv[1] not in MUTATIONS:
        print("uso: apply.py <" + "|".join(MUTATIONS) + ">")
        return 2

    ident = sys.argv[1]
    path, old, new, what = MUTATIONS[ident]

    text = io.open(path, encoding="utf-8").read()
    if old not in text:
        print(f"ANCORA-NAO-ENCONTRADA {ident} em {path}")
        return 3

    # <b>A ancora tem de ser unica.</b> `replace(..., 1)` muta a PRIMEIRA
    # ocorrencia em silencio — e o `EditPlanBuilder` tem duas guardas de
    # `inserted.IsDeleted` com o mesmo texto, uma na coleta e outra nos avisos.
    # Um anchor ambiguo mutaria a guarda errada e o run diria "SOBREVIVEU",
    # culpando o teste por um defeito do harness. Medido na S14d: D04 tinha duas
    # ocorrencias e passou a incluir a linha seguinte (`if (plan.CanApply)`) para
    # ficar unico.
    ocorrencias = text.count(old)
    if ocorrencias != 1:
        print(f"ANCORA-AMBIGUA {ident} em {path}: {ocorrencias} ocorrencias")
        return 4

    io.open(path, "w", encoding="utf-8", newline="\n").write(text.replace(old, new, 1))
    print(f"aplicada {ident} em {path}: desliga {what}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
