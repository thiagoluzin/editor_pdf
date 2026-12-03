using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using PDFStudio.Core.Configuration;

namespace PDFStudio.App;

public partial class DocumentPreferencesWindow
{
    private readonly Dictionary<string, FrameworkElement> _schemaControls = new(StringComparer.OrdinalIgnoreCase);
    private AdminPolicyDocument _adminPolicy = AdminPolicyDocument.Empty;

    internal IReadOnlyDictionary<string, FrameworkElement> SchemaControls => _schemaControls;
    internal AdminPolicyDocument LoadedAdminPolicy => _adminPolicy;

    private void BuildSchemaControls()
    {
        _schemaControls.Clear();
        SchemaFieldsHost.Children.Clear();

        _adminPolicy = AdminPreferencesPolicy.Load(_adminPolicyPath);
        AdminPolicyBanner.Text = _adminPolicy.HasAnyRule
            ? $"Política administrativa ativa: {_adminPolicy.PolicyName} ({_adminPolicy.Defaults.Count} padrão(ões), {_adminPolicy.Locked.Count} bloqueio(s))."
            : "Nenhuma política administrativa externa detectada (%ProgramData%\\PDFStudioLocal\\admin-preferences.json).";

        var resolved = AdminPreferencesPolicy.ResolveAll(
            PreferenceSchemaDocument.Default,
            _initial.SchemaPreferences,
            _adminPolicy);

        foreach (var group in resolved.GroupBy(item => item.Field.Section))
        {
            var header = new TextBlock
            {
                Text = group.Key,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Margin = new Thickness(0, SchemaFieldsHost.Children.Count == 0 ? 0 : 10, 0, 4)
            };
            SchemaFieldsHost.Children.Add(header);

            foreach (var item in group)
            {
                var field = item.Field;
                var suffix = item.Source switch
                {
                    PreferenceValueSource.AdminLocked => " [Bloqueado por política admin]",
                    PreferenceValueSource.AdminDefault => " [Padrão admin]",
                    _ => ""
                };

                if (field.Kind == PreferenceFieldKind.Boolean)
                {
                    var check = new CheckBox
                    {
                        IsChecked = item.Value is bool b && b,
                        IsEnabled = !item.IsLocked,
                        Margin = new Thickness(0, 3, 0, 6),
                        ToolTip = field.Description,
                        Content = new TextBlock
                        {
                            Text = field.Label + suffix,
                            TextWrapping = TextWrapping.Wrap
                        }
                    };
                    SchemaFieldsHost.Children.Add(check);
                    _schemaControls[field.Key] = check;
                    continue;
                }

                var label = new TextBlock
                {
                    Text = field.Label + suffix,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 2),
                    ToolTip = field.Description
                };
                SchemaFieldsHost.Children.Add(label);

                if (field.Kind == PreferenceFieldKind.Choice && field.Choices is { Count: > 0 })
                {
                    var combo = new ComboBox
                    {
                        ItemsSource = field.Choices,
                        SelectedItem = field.Choices.FirstOrDefault(c =>
                            string.Equals(c, item.Value?.ToString(), StringComparison.OrdinalIgnoreCase)) ?? field.Choices[0],
                        IsEnabled = !item.IsLocked,
                        Margin = new Thickness(0, 0, 0, 6),
                        ToolTip = field.Description
                    };
                    SchemaFieldsHost.Children.Add(combo);
                    _schemaControls[field.Key] = combo;
                }
                else
                {
                    var textBox = new TextBox
                    {
                        Text = Convert.ToString(item.Value, CultureInfo.InvariantCulture) ?? "",
                        IsEnabled = !item.IsLocked,
                        Padding = new Thickness(5, 3, 5, 3),
                        Margin = new Thickness(0, 0, 0, 6),
                        ToolTip = field.Description
                    };
                    if (field.Kind == PreferenceFieldKind.Integer)
                    {
                        textBox.HorizontalAlignment = HorizontalAlignment.Left;
                        textBox.MinWidth = 88;
                    }
                    SchemaFieldsHost.Children.Add(textBox);
                    _schemaControls[field.Key] = textBox;
                }
            }
        }
    }

    internal bool TryBuildUpdatedSchemaPreferences(out Dictionary<string, JsonElement> updated, out string? errorMessage)
    {
        var edits = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in PreferenceSchemaDocument.Default.Fields)
        {
            if (!_schemaControls.TryGetValue(field.Key, out var control) || !control.IsEnabled)
                continue;

            edits[field.Key] = control switch
            {
                CheckBox check => check.IsChecked == true,
                ComboBox combo => combo.SelectedItem?.ToString() ?? "",
                TextBox box => box.Text.Trim(),
                _ => null
            };
        }

        var (merged, errors, _) = AdminPreferencesPolicy.MergeUserEdits(
            PreferenceSchemaDocument.Default,
            _initial.SchemaPreferences,
            edits,
            _adminPolicy);

        updated = merged;
        if (errors.Count > 0)
        {
            errorMessage = errors[0];
            return false;
        }

        errorMessage = null;
        return true;
    }

    internal bool CommitChangesForTesting()
    {
        Apply(this, new RoutedEventArgs());
        return ValidationMessage.Visibility != Visibility.Visible;
    }
}
