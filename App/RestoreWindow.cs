using System.Windows;
using System.Windows.Controls;

namespace AcPure.App;

internal sealed class RestoreWindow : Window
{
    private readonly ListBox list;
    public RestorePoint? Point => list.SelectedItem as RestorePoint;

    public RestoreWindow(IReadOnlyList<RestorePoint> points)
    {
        Title = "¿Qué respaldo quieres revisar?";
        Width = 650;
        Height = 390;
        MinWidth = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var panel = new DockPanel { Margin = new Thickness(18) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var cancel = new Button { Content = "Cancelar", IsCancel = true };
        var review = new Button { Content = "Revisar respaldo", Style = (Style)FindResource("Primary") };
        review.Click += (_, _) => { if (Point is not null) DialogResult = true; };
        buttons.Children.Add(cancel);
        buttons.Children.Add(review);
        panel.Children.Add(buttons);
        list = new ListBox { ItemsSource = points, SelectedIndex = 0, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(list);
        Content = panel;
    }
}
