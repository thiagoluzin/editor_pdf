using PDFStudio.DocumentModel;

namespace PDFStudio.Core.Editing;

/// <summary>
/// Helpers para criar copias modificadas de <see cref="TextObject"/>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="TextObject"/> tem propriedades <c>init</c> em quase todos os
/// campos (S07), entao a unica forma legal de criar uma variante e atraves de
/// um inicializador de objeto — e isso exige copiar todos os campos
/// relevantes explicitamente.
/// </para>
/// <para>
/// <b>Risco de manutencao.</b> Se a S07 acrescentar um campo novo em
/// <c>TextObject</c>, este helper passa a devolver um objeto com o campo
/// novo em default — silenciosamente. Mitigacao: os testes de S10 incluem
/// um guarda de vacuidade que cria um TextObject com campo nao-default e
/// verifica que o helper o preserva.
/// </para>
/// </remarks>
internal static class TextObjectCopy
{
    public static TextObject WithBoundingBox(this TextObject self, ModelBounds bounds) =>
        Copy(self, bounds, self.TransformMatrix, self.Font);

    /// <summary>
    /// Copia o objeto com <b>matriz e fonte</b> trocadas, mantendo a caixa.
    /// </summary>
    /// <remarks>
    /// <b>S11b — copia so para medir.</b> Quando o usuario troca a familia ou o
    /// tamanho, a largura do texto muda, e o reflow (S13) mede a partir do
    /// proprio <see cref="TextObject"/>: a matriz fornece a escala e a fonte
    /// fornece a typeface. Em vez de duplicar a logica de quebra, a S11b monta
    /// uma copia com a matriz escalada e a familia nova e passa essa copia para
    /// o <c>LayoutEngine</c> — que segue sem saber que existe troca de estilo.
    /// A copia <b>nunca</b> vai para o documento.
    /// </remarks>
    public static TextObject WithMatrixAndFont(
        this TextObject self, ModelMatrix matrix, FontInfo? font) =>
        Copy(self, self.BoundingBox, matrix, font);

    private static TextObject Copy(
        TextObject self, ModelBounds bounds, ModelMatrix matrix, FontInfo? font)
    {
        ArgumentNullException.ThrowIfNull(self);
        return new TextObject
        {
            Id = self.Id,
            PageIndex = self.PageIndex,
            MoveOffset = self.MoveOffset,
            BoundingBox = bounds,
            Quad = self.MoveOffset == default ? self.Quad : self.PreviewAtOffset(default).Quad,
            OriginalBaselineStart = self.OriginalBaselineStart,
            OriginalBaselineEnd = self.OriginalBaselineEnd,
            TransformMatrix = matrix,
            OriginalText = self.OriginalText,
            CurrentText = self.CurrentText,
            // S11b: o estilo corrente tambem precisa sobreviver ao Move — sem
            // estas quatro linhas, mover um bloco com fonte trocada devolveria a
            // fonte original em silencio.
            CurrentFontSize = self.CurrentFontSize,
            CurrentFillColor = self.CurrentFillColor,
            CurrentColorSpace = self.CurrentColorSpace,
            OriginalColorSpace = self.OriginalColorSpace,
            CurrentFontFamily = self.CurrentFontFamily,
            CurrentFontFilePath = self.CurrentFontFilePath,
            Font = font,
            FontSize = self.FontSize,
            RawFontSize = self.RawFontSize,
            FontWeight = self.FontWeight,
            FontStyle = self.FontStyle,
            FillColor = self.FillColor,
            FillColorUnresolved = self.FillColorUnresolved,
            FillColorOperator = self.FillColorOperator,
            StrokeColor = self.StrokeColor,
            LetterSpacing = self.LetterSpacing,
            WordSpacing = self.WordSpacing,
            LineSpacing = self.LineSpacing,
            TextLineUnitScale = self.TextLineUnitScale,
            NextShowUsesAdvance = self.NextShowUsesAdvance,
            FollowsTextAdvance = self.FollowsTextAdvance,
            HasExplicitClip = self.HasExplicitClip,
            TextAlignment = self.TextAlignment,
            FormPath = self.FormPath,
            SourceStreamId = self.SourceStreamId,
            OperatorRange = self.OperatorRange,
            ResourceName = self.ResourceName,
            Encoding = self.Encoding,
            TextRenderMode = self.TextRenderMode,
            HorizScale = self.HorizScale,
            Rise = self.Rise,
            WritingMode = self.WritingMode,
            Confidence = self.Confidence,
            ConfidenceReason = self.ConfidenceReason,
            EditCapabilityReason = self.EditCapabilityReason,
            EditCapability = self.EditCapability,
            SourceOperandBytes = self.SourceOperandBytes,
            SpacingAdjustments = self.SpacingAdjustments,
            ShowOperator = self.ShowOperator,
            LetterCount = self.LetterCount,
        };
    }
}
