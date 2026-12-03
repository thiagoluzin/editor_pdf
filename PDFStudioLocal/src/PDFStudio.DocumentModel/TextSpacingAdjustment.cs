namespace PDFStudio.DocumentModel;

/// <summary>A TJ positioning number at a byte boundary in the text operand.</summary>
public readonly record struct TextSpacingAdjustment(int Offset, double Amount);
