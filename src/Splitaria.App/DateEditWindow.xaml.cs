using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Splitaria.App;

public partial class DateEditWindow : Window
{
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string[] Formats = ["d/M/yyyy", "ddMMyyyy", "d-M-yyyy", "d.M.yyyy"];

    public DateTime SelectedDate { get; private set; }

    public DateEditWindow(int itemCount, string firstName, DateTime currentDate)
    {
        InitializeComponent();
        DescriptionText.Text = itemCount == 1 ? firstName : $"{itemCount} arquivos selecionados";
        DateTextBox.Text = currentDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        Loaded += (_, _) => { DateTextBox.Focus(); DateTextBox.SelectAll(); };
    }

    private void DateTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var valid = DateTime.TryParseExact(DateTextBox.Text.Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date.Year >= 1826 && date <= DateTime.Today;
        if (valid) SelectedDate = date;
        ConfirmButton.IsEnabled = valid;
        // Por extenso, para dia e mês trocados ficarem evidentes.
        ValidationText.Text = valid ? date.ToString("dddd, d 'de' MMMM 'de' yyyy", Portuguese) : "Digite uma data válida, como 25/12/2019.";
        ValidationText.SetResourceReference(TextBlock.ForegroundProperty, valid ? "MutedTextBrush" : "ErrorTextBrush");
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }
}
