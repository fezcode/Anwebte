using Anwebte.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anwebte.App.Views;

/// <summary>Lists the secrets this computer lacks for the workspace, with a box for each.</summary>
public static class MissingSecretsDialog
{
    public static async Task ShowAsync(Window owner, MissingSecretsViewModel vm)
    {
        var dialog = Dialogs.Shell("Missing secrets", 520);
        var list = new StackPanel { Spacing = 8 };
        foreach (var row in vm.Rows)
        {
            var box = new TextBox { PasswordChar = '•', Watermark = "Value", [!TextBox.TextProperty] = new Binding(nameof(MissingSecretRow.Value)) { Source = row, Mode = BindingMode.TwoWay } };
            list.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("200,*"),
                Children =
                {
                    new TextBlock { Text = row.Label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                    box.With(b => Grid.SetColumn(b, 1)),
                },
            });
        }
        var save = new Button { Content = "Save", Classes = { "signal" }, IsDefault = true };
        var later = new Button { Content = "Later", Classes = { "text" }, IsCancel = true };
        save.Click += (_, _) => { vm.Save(); dialog.Close(); };
        later.Click += (_, _) => dialog.Close();
        var intro = new TextBlock
        {
            Text = "This workspace uses secrets that are not in this computer's vault yet (a fresh clone or a new machine). " +
                   "Enter them once; they stay on this computer and never go into the workspace files.",
            TextWrapping = TextWrapping.Wrap,
            Classes = { "muted" },
        };
        dialog.Content = Dialogs.Body("Missing secrets", new StackPanel { Spacing = 12, Children = { intro, new ScrollViewer { MaxHeight = 320, Content = list } } }, later, save);
        await dialog.ShowDialog(owner);
    }

    static T With<T>(this T control, Action<T> action) where T : Control
    {
        action(control);
        return control;
    }
}
