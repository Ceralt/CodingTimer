using System.Windows;

namespace CodingTimer;

public partial class ReminderWindow : Window
{
    public ReminderAction SelectedAction { get; private set; } = ReminderAction.None;

    public ReminderWindow(
        string title,
        string message,
        string primaryText,
        string? secondaryText,
        string? tertiaryText)
    {
        InitializeComponent();

        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        PrimaryButton.Content = primaryText;

        ConfigureOptionalButton(SecondaryButton, secondaryText);
        ConfigureOptionalButton(TertiaryButton, tertiaryText);
    }

    private static void ConfigureOptionalButton(System.Windows.Controls.Button button, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            button.Visibility = Visibility.Collapsed;
            return;
        }

        button.Content = text;
    }

    private void PrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedAction = ReminderAction.Primary;
        DialogResult = true;
        Close();
    }

    private void SecondaryButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedAction = ReminderAction.Secondary;
        DialogResult = false;
        Close();
    }

    private void TertiaryButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedAction = ReminderAction.Tertiary;
        DialogResult = false;
        Close();
    }
}

public enum ReminderAction
{
    None,
    Primary,
    Secondary,
    Tertiary
}
