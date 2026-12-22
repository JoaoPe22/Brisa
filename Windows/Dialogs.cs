using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Brisa;

record DialogAnswer(bool Accepted, string Text = "", bool IsChecked = false);

/// Perguntas e avisos, com a mesma aparência do resto do Brisa.
static class Dialogs
{
    public static void Show(string title, string message) => Ask(title, message, "OK", cancel: null);

    public static bool Confirm(string title, string message, string button, string cancel = "Cancelar") =>
        Ask(title, message, button, cancel).Accepted;

    public static string? Text(string title, string button, string value = "")
    {
        var answer = Ask(title, "", button, input: value);
        return answer.Accepted && answer.Text.Trim() is { Length: > 0 } text ? text : null;
    }

    /// `input` mostra um campo de texto; `check`, uma caixa de marcar.
    public static DialogAnswer Ask(string title, string message, string button, string? cancel = "Cancelar",
                                   string? input = null, string? check = null)
    {
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w is not CommandBar)
                    ?? Application.Current.MainWindow;
        var window = new Window
        {
            Title = "Brisa",
            Owner = owner is { IsVisible: true } ? owner : null,
            WindowStartupLocation = owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
        };
        var panel = new StackPanel { Margin = new(24, 20, 24, 20), Width = 380 };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (message.Length > 0)
            panel.Children.Add(new ScrollViewer
            {
                MaxHeight = 320,
                Margin = new(0, 8, 0, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            });

        TextBox? field = null;
        if (input != null) panel.Children.Add(field = new TextBox { Text = input, Margin = new(0, 12, 0, 0) });
        CheckBox? box = null;
        if (check != null) panel.Children.Add(box = new CheckBox { Content = check, Margin = new(0, 12, 0, 0) });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new(0, 20, 0, 0),
        };
        var accept = new Button { Content = button, IsDefault = true, MinWidth = 90 };
        accept.SetResourceReference(FrameworkElement.StyleProperty, "AccentButtonStyle");
        accept.Click += (_, _) => window.DialogResult = true;
        buttons.Children.Add(accept);
        if (cancel != null) buttons.Children.Add(new Button { Content = cancel, IsCancel = true, MinWidth = 90, Margin = new(8, 0, 0, 0) });
        // Só com OK, o Esc também fecha.
        else window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        panel.Children.Add(buttons);

        window.Content = panel;
        window.Loaded += (_, _) =>
        {
            window.Activate();
            if (field is null) accept.Focus();
            else
            {
                field.Focus();
                field.SelectAll();
            }
        };
        var accepted = window.ShowDialog() == true;
        return new(accepted, field?.Text ?? "", box?.IsChecked == true);
    }
}
