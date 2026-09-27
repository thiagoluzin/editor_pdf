using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PDFStudio.Core.Merge;
using PDFStudio.Office;

namespace PDFStudio.Tests.App;

public sealed class CompositionTests
{
    [Fact]
    public async Task CreatePdfUsesTheConverterRegisteredByTheApplication()
    {
        var services = new ServiceCollection();
        PDFStudio.App.App.ConfigureServices(new HostBuilderContext(new Dictionary<object, object>()), services);
        using (var original = services.BuildServiceProvider())
            Assert.IsType<LibreOfficeConverter>(original.GetRequiredService<IExternalConverter>());
        var converter = new RecordingConverter();
        services.AddSingleton<IExternalConverter>(converter);
        using var provider = services.BuildServiceProvider();
        var source = Path.Combine(Path.GetTempPath(), $"composition-{Guid.NewGuid():N}.docx");
        var output = Path.ChangeExtension(source, ".pdf");
        try
        {
            File.WriteAllText(source, "fixture; converter intentionally refuses");
            var item = new MergeItem { Path = source, Kind = MergeItemKind.Office };
            await provider.GetRequiredService<IMergePipeline>().RunAsync([item], output, new MergeOptions());
            Assert.True(converter.Called);
            Assert.Contains("controlled refusal", item.FailureReason);
            Assert.False(File.Exists(output));
        }
        finally { File.Delete(source); File.Delete(output); }
    }

    private sealed class RecordingConverter : IExternalConverter
    {
        public bool Called { get; private set; }
        public bool IsAvailable => true;
        public string? ExecutablePath => null;
        public string? Version => null;
        public IReadOnlySet<string> SupportedExtensions { get; } = new HashSet<string> { ".docx" };
        public ExternalConversionResult ConvertToPdf(string sourcePath, string outputPath,
            CancellationToken cancellationToken = default)
        {
            Called = true;
            return ExternalConversionResult.Fail("controlled refusal");
        }
    }
}
