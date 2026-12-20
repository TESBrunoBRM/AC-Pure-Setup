using System.Windows;

namespace AcPure.App;

public partial class ReviewWindow : Window
{
    public ReviewWindow(string title, IReadOnlyList<string> notes, IReadOnlyList<FilePreview> files, string? confirm)
    {
        InitializeComponent();
        Title = title;
        Heading.Text = title;
        Notes.Text = string.Join(Environment.NewLine + Environment.NewLine, notes);
        Files.ItemsSource = files;
        FileCount.Text = $"Archivos · {files.Count}";
        if (files.Count == 0)
        {
            Files.Visibility = Visibility.Collapsed;
            FileCount.Visibility = Visibility.Collapsed;
            ((System.Windows.Controls.Grid)Content).RowDefinitions[3].Height = new GridLength(0);
            Height = 470;
        }
        Confirm.Visibility = confirm is null ? Visibility.Collapsed : Visibility.Visible;
        Confirm.Content = confirm;
        Cancel.Content = confirm is null ? "Cerrar" : "Cancelar";
    }

    private void ConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
