using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace PDFStudio.App;

internal partial class ExternalImageWindow : Window
{
    private readonly string _source;
    private readonly string _paint = Path.Combine(Environment.SystemDirectory, "mspaint.exe");
    internal string ResultPath { get; private set; }

    internal ExternalImageWindow(string source)
    {
        InitializeComponent();
        _source = ResultPath = source;
        FileLabel.Text = source;
        Paint.IsEnabled = File.Exists(_paint);
    }

    private void OpenPaint(object sender, RoutedEventArgs e) => Launch(_paint);
    private void ChooseEditor(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Escolher editor de imagem", Filter = "Aplicativos Windows|*.exe" };
        if (picker.ShowDialog(this) == true) Launch(picker.FileName);
    }
    private void Launch(string executable)
    {
        try
        {
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(_source)! };
            info.ArgumentList.Add(_source);
            using var editor = Process.Start(info);
            Status.Text = $"Imagem aberta com {Path.GetFileNameWithoutExtension(executable)}.";
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }
    private void ChooseResult(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Imagem editada", InitialDirectory = Path.GetDirectoryName(_source),
            Filter = "Imagens|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif|Todos os arquivos|*.*" };
        if (picker.ShowDialog(this) == true) FileLabel.Text = ResultPath = picker.FileName;
    }
    private void Apply(object sender, RoutedEventArgs e)
    {
        if (File.Exists(ResultPath)) DialogResult = true;
        else Status.Text = "Escolha o arquivo salvo pelo editor.";
    }
}
