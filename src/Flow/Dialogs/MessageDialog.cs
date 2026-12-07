using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Flow.Dialogs;

public enum SaveChoice { Save, DontSave, Cancel }

/// <summary>Small modal dialogs built in code (Avalonia has no built-in message box).</summary>
public static class MessageDialog
{
    public static async Task<SaveChoice> AskSaveAsync(Window owner, string documentName)
    {
        SaveChoice? result = await ShowAsync<SaveChoice?>(owner, "Unsaved changes",
            $"Do you want to save the changes to \"{documentName}\"?",
            [("Save", SaveChoice.Save, true), ("Don't Save", SaveChoice.DontSave, false), ("Cancel", SaveChoice.Cancel, false)]);
        return result ?? SaveChoice.Cancel;
    }

    public static Task ShowInfoAsync(Window owner, string title, string message) =>
        ShowAsync<bool?>(owner, title, message, [("OK", true, true)]);

    private static Task<T> ShowAsync<T>(Window owner, string title, string message,
        (string Text, T Value, bool IsDefault)[] buttons)
    {
        Window dialog = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 340,
            MaxWidth = 560,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };

        StackPanel buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        foreach ((string text, T value, bool isDefault) in buttons)
        {
            Button b = new Button { Content = text, MinWidth = 84, IsDefault = isDefault, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (text == "Cancel") b.IsCancel = true;
            b.Click += (_, _) => dialog.Close(value);
            buttonRow.Children.Add(b);
        }

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 18,
            Children =
            {
                new SelectableTextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = message.Contains('\t') ? new FontFamily("Menlo, Consolas, DejaVu Sans Mono, monospace") : FontFamily.Default,
                },
                buttonRow,
            },
        };
        return dialog.ShowDialog<T>(owner);
    }
}
