using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PDFStudio.DocumentModel;

namespace PDFStudio.UI.Viewing;

public sealed class FormPasswordEditor : ContentControl
{
    // The PDF password-field value exists only in the control for its open document.
    private readonly ConditionalWeakTable<PdfFormField, PasswordBox> _inputs = new();

    public FormPasswordEditor()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        DataContextChanged += (_, e) =>
        {
            Content = e.NewValue is PdfFormField { IsPassword: true } field ? _inputs.GetValue(field, Create) : null;
        };
    }

    private static PasswordBox Create(PdfFormField field)
    {
        var box = new PasswordBox { MaxLength = field.MaxLength, MinHeight = 32, Padding = new Thickness(4, 3, 4, 3),
            VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, field.AccessibleName);
        AutomationProperties.SetIsRequiredForForm(box, field.IsRequired);
        var input = new WeakReference<PasswordBox>(box);
        field.ClearTransientInputRequested += (_, _) => { if (input.TryGetTarget(out var target)) target.Clear(); };
        return box;
    }
}
