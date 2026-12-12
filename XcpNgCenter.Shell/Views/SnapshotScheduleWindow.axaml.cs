using Avalonia.Controls;
using Avalonia.Interactivity;
using XenAPI;
using XcpNgCenter.Shell.Services;

namespace XcpNgCenter.Shell.Views;

public partial class SnapshotScheduleWindow : Window
{
    internal Func<string, string?>? ValidateCreation { get; init; }

    public SnapshotScheduleWindow()
    {
        InitializeComponent();
        Frequency.ItemsSource = new[] { "Hourly", "Daily", "Weekly" };
        Frequency.SelectionChanged += (_, _) =>
        {
            HourPanel.IsVisible = Frequency.SelectedIndex != 0;
            DayPanel.IsVisible = Frequency.SelectedIndex == 2;
        };
        Frequency.SelectedIndex = 1;
        Day.ItemsSource = Enum.GetNames<DayOfWeek>();
        Day.SelectedIndex = 1;
        Hour.ItemsSource = Enumerable.Range(0, 24).Select(i => i.ToString("00")).ToArray();
        Hour.SelectedIndex = 2;
        Minute.ItemsSource = new[] { "00", "15", "30", "45" };
        Minute.SelectedIndex = 0;
        Retention.ItemsSource = Enumerable.Range(1, 10).ToArray();
        Retention.SelectedIndex = 6;
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    private void Review(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(PolicyName.Text))
        {
            Validation.Text = "Enter a schedule name.";
            PolicyName.Focus();
            return;
        }
        var name = PolicyName.Text.Trim();
        if (ValidateCreation?.Invoke(name) is { } error)
        {
            Validation.Text = error;
            PolicyName.Focus();
            return;
        }
        var frequency = Frequency.SelectedIndex switch
        {
            0 => vmss_frequency.hourly, 1 => vmss_frequency.daily, _ => vmss_frequency.weekly
        };
        Close(new SnapshotSchedule(name, frequency, Hour.SelectedIndex,
            Minute.SelectedIndex * 15, (DayOfWeek)Day.SelectedIndex, Retention.SelectedIndex + 1));
    }
}
