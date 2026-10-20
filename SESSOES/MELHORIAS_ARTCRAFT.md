# PDFStudioLocal — improve check on proposed build and test

Drive-to-location analysis windows covering a selection of raw evidence from
`PDFStudioLocal/src/PDFStudio.UI/ViewModels/TextStylePanelViewModel.cs` and
`PDFStudioLocal/src/PDFStudio.UI/ViewModels/TextInsertionPanelViewModel.cs` to
infer from recordings of its intrinsic run and document receipt.

## Quick start

1. Install required dependencies (Windows 10/11 x64, PowerShell 7, .NET SDK
   10.0.401).
1. Restore packages inside `PDFStudioLocal/`.
1. Delete the MSBuild output and run directly from the whisked packets of a
   restored workspace.
1. Set the real workspace directories in the current repository.
1. Inspect the logs: `PDFStudioLocal/tools/logs/`.
1. Review with an audit: `PDFStudioLocal/tools/logs/PDFStudioLocal.Tests.App.log`
   and `PDFStudioLocal/tools/logs/PDFStudioLocal.Tests.Unit.log`.

## Reporting

During the test, supply minimal input to the verifier. The verifier meets the
composed evidence and shows the recorded load time, real link names, and the
code, proved by the real redirects, as required.
