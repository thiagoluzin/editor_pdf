using System.Reflection;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace PDFStudio.Tests.Support;

public sealed class IsolatedTestFramework(IMessageSink diagnostics) : XunitTestFramework(diagnostics)
{
    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assemblyName) =>
        new Executor(assemblyName, SourceInformationProvider, DiagnosticMessageSink);

    private sealed class Executor(AssemblyName name, ISourceInformationProvider sources, IMessageSink diagnostics)
        : XunitTestFrameworkExecutor(name, sources, diagnostics)
    {
        protected override async void RunTestCases(IEnumerable<IXunitTestCase> tests, IMessageSink results, ITestFrameworkExecutionOptions options)
        {
            using var runner = new Runner(TestAssembly, tests, DiagnosticMessageSink, results, options);
            await runner.RunAsync();
        }
    }

    private sealed class Runner(ITestAssembly assembly, IEnumerable<IXunitTestCase> cases, IMessageSink diagnostics,
        IMessageSink results, ITestFrameworkExecutionOptions options) : XunitTestAssemblyRunner(assembly, cases, diagnostics, results, options)
    {
        private readonly Dictionary<string, string?> _previous = [];
        private DirectoryInfo? _run;

        protected override async Task AfterTestAssemblyStartingAsync()
        {
            await base.AfterTestAssemblyStartingAsync();
            Aggregator.Run(() =>
            {
                _run = Directory.CreateTempSubdirectory("pdfstudio-tests-");
                Set("PDFSTUDIO_DATA_ROOT", Path.Combine(_run.FullName, "perfil"));
                Set("PDFSTUDIO_PUBLICATION_JOURNAL_ROOT", Path.Combine(_run.FullName, "publicacoes"));
                Set("TEMP", _run.FullName);
                Set("TMP", _run.FullName);
            });
        }

        private void Set(string name, string value)
        {
            _previous[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        protected override async Task BeforeTestAssemblyFinishedAsync()
        {
            await base.BeforeTestAssemblyFinishedAsync();
            Aggregator.Run(() =>
            {
                foreach (var pair in _previous) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                _run?.Delete(recursive: true);
            });
        }
    }
}
