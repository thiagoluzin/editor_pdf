using System.Runtime.CompilerServices;
using PDFStudio.App.Services;
using PDFStudio.DocumentModel;

namespace PDFStudio.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly ConditionalWeakTable<PdfFormField, string> _typedFormAnswers = new();
    private IReadOnlyList<string> _previousFieldAnswers = [];
    private bool _suggestFormAnswers;

    public bool SuggestFormAnswers
    {
        get => _suggestFormAnswers;
        set
        {
            if (value == _suggestFormAnswers || History?.SetFormSuggestions(value) != true) return;
            SetProperty(ref _suggestFormAnswers, value);
            if (!value) _typedFormAnswers.Clear();
            LoadFieldSuggestions();
        }
    }

    private static bool CanSuggest(PdfFormField? field) =>
        field is { AcceptsText: true, CanFill: true, IsPassword: false, IsDate: false,
            ExcludesValueFromExport: false, HasGeneratedName: false } &&
        !string.IsNullOrWhiteSpace(field.Name);

    public IReadOnlyList<string> MatchingFormAnswers => _previousFieldAnswers.Where(v =>
        v.StartsWith(FormFieldEditValue, StringComparison.CurrentCultureIgnoreCase) &&
        v != FormFieldEditValue && (SelectedFormField is not { MaxLength: > 0 } selected || v.Length <= selected.MaxLength) &&
        (SelectedFormField?.IsMultiline == true || !v.Contains('\n') && !v.Contains('\r'))).Take(5).ToArray();

    internal void LoadFieldSuggestions()
    {
        _previousFieldAnswers = [];
        if (SuggestFormAnswers && CanSuggest(SelectedFormField) && History?.Read() is { SuggestFormAnswers: true } state)
            _previousFieldAnswers = (state.FormAnswers ?? []).Where(a => a?.Name == SelectedFormField!.Name &&
                !string.IsNullOrWhiteSpace(a.Value)).Select(a => a.Value).ToArray();
        OnPropertyChanged(nameof(MatchingFormAnswers));
    }

    private void RememberPublishedAnswers(IReadOnlyList<PageModel> pages)
    {
        if (!SuggestFormAnswers || History is null) return;
        var visible = _pages?.Visible.Select(p => p.SourceIndex).ToHashSet();
        var answers = pages.Where(p => visible is null || visible.Contains(p.PageIndex))
            .SelectMany(p => p.FormFields)
            .Where(f => CanSuggest(f) && _typedFormAnswers.TryGetValue(f, out var typed) &&
                typed == f.Value && !string.IsNullOrWhiteSpace(typed) && typed.Length <= 512 && typed != f.OriginalValue)
            .Select(f => new DocumentHistory.FormAnswer(f.Name, f.Value)).Distinct().ToArray();
        if (answers.Length != 0) History.RememberFormAnswers(answers);
    }
}
