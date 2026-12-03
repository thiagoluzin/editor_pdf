using System.Windows;
using PDFStudio.Core.Pdf;

namespace PDFStudio.App;

internal partial class XmpWindow : Window
{
    public XmpWindow(string? current)
    {
        InitializeComponent();
        Packet.Text = current ?? PdfXmpPacket.Empty;
        if (current is null) Message.Text = "Este PDF ainda não tem metadados XMP.";
        Loaded += (_, _) => Packet.Focus();
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        try
        {
            PdfXmpPacket.Parse(Packet.Text);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or System.IO.InvalidDataException)
        {
            Message.Text = ex.Message;
            Packet.Focus();
            if (ex is System.Xml.XmlException { LineNumber: > 0 } problem && problem.LineNumber <= Packet.LineCount)
            {
                int start = Packet.GetCharacterIndexFromLineIndex(problem.LineNumber - 1);
                Packet.CaretIndex = Math.Clamp(start + problem.LinePosition - 1, 0, Packet.Text.Length);
                Packet.ScrollToLine(problem.LineNumber - 1);
            }
        }
    }
}
