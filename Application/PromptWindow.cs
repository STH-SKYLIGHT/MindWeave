using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MindWeave;

public sealed class PromptWindow : Window
{
    public static string Result { get; private set; } = "";

    public PromptWindow(Window owner, string title, string message, string? initial, bool destructive, string confirmText = "确认")
    {
        Owner = owner; Title = title; Width = 460; SizeToContent = SizeToContent.Height; MinHeight = 180;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; WindowStyle = WindowStyle.None;
        Background = new SolidColorBrush(Color.FromRgb(35, 39, 40)); Foreground = new SolidColorBrush(Color.FromRgb(230, 230, 226));
        FontFamily = new FontFamily("Segoe UI"); FontSize = 14;
        var panel = new Border
        {
            CornerRadius = new CornerRadius(9), Padding = new Thickness(22), Margin = new Thickness(10),
            BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(95, 200, 211, 202)),
            Background = new LinearGradientBrush(Color.FromArgb(240, 62, 67, 67), Color.FromArgb(248, 31, 35, 36), 45)
        };
        var layout = new Grid(); layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var kicker = new TextBlock { Text = title, Foreground = new SolidColorBrush(Color.FromRgb(230, 230, 226)), FontSize = 16, Margin = new Thickness(0, 0, 0, 10) };
        layout.Children.Add(kicker);
        var body = new StackPanel { Margin = new Thickness(0, 10, 0, 18) };
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(200, 203, 195)), FontSize = 14 });
        TextBox? input = null;
        if (initial is not null)
        {
            input = new TextBox { Text = initial, Margin = new Thickness(0, 13, 0, 0), FontSize = 14, MinWidth = 320 };
            body.Children.Add(input);
        }
        Grid.SetRow(body, 1); layout.Children.Add(body);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 7, 0, 0) };
        var cancel = new Button { Content = I18n.T("取消"), IsCancel = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 8, 14, 8) };
        var accept = new Button { Content = I18n.T(confirmText), IsDefault = true, MinWidth = 80, Padding = new Thickness(14, 8, 14, 8), Foreground = new SolidColorBrush(destructive ? Color.FromRgb(222, 158, 148) : Color.FromRgb(239, 232, 185)) };
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        accept.Click += (_, _) => { Result = input?.Text ?? ""; DialogResult = true; Close(); };
        buttons.Children.Add(cancel); buttons.Children.Add(accept); Grid.SetRow(buttons, 2); layout.Children.Add(buttons);
        panel.Child = layout; Content = panel;
        Loaded += (_, _) => { input?.Focus(); input?.SelectAll(); };
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { DialogResult = false; Close(); } else if (e.Key == System.Windows.Input.Key.Enter && input is not null) { Result = input.Text; DialogResult = true; Close(); } };
    }
}
