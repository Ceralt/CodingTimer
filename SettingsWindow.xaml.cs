using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace CodingTimer;

public partial class SettingsWindow : Window
{
    private readonly List<string> _selectedProcesses = [];

    public TimerSettings Result { get; private set; }

    public SettingsWindow(TimerSettings current, string dataPath)
    {
        InitializeComponent();

        Result = Clone(current);

        ProjectNameTextBox.Text = current.ProjectName;
        WorkMinutesTextBox.Text = current.WorkMinutes.ToString();
        BreakMinutesTextBox.Text = current.BreakMinutes.ToString();
        IdleMinutesTextBox.Text = current.IdlePauseMinutes.ToString();
        AutoSaveSecondsTextBox.Text = current.AutoSaveSeconds.ToString();
        AutoStartCheckBox.IsChecked = current.AutoStart;
        ResumeSessionCheckBox.IsChecked = current.ResumeUnfinishedSession;
        FilterByCodingAppsCheckBox.IsChecked = current.FilterByCodingApps;
        _selectedProcesses.AddRange(current.CodingAppProcessNames);
        CloseBehaviorComboBox.SelectedIndex = current.CloseBehavior == CloseButtonBehavior.Minimize ? 1 : 0;
        DataPathText.Text = $"数据文件: {dataPath}";
        FilterByCodingAppsCheckBox.Checked += (_, _) => RefreshSummary();
        FilterByCodingAppsCheckBox.Unchecked += (_, _) => RefreshSummary();
        ResumeSessionCheckBox.Checked += (_, _) => RefreshSummary();
        ResumeSessionCheckBox.Unchecked += (_, _) => RefreshSummary();
        RefreshProcessList();
        RefreshSummary();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadInt(WorkMinutesTextBox.Text, 1, 240, out var work) ||
            !TryReadInt(BreakMinutesTextBox.Text, 1, 120, out var brk) ||
            !TryReadInt(IdleMinutesTextBox.Text, 1, 60, out var idle) ||
            !TryReadInt(AutoSaveSecondsTextBox.Text, 1, 60, out var autoSave))
        {
            System.Windows.MessageBox.Show(
                this,
                "数值需要有效：专注 1-240 分钟，休息 1-120 分钟，空闲 1-60 分钟，自动保存 1-60 秒。",
                "设置没保存",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            return;
        }

        Result = new TimerSettings
        {
            ProjectName = string.IsNullOrWhiteSpace(ProjectNameTextBox.Text)
                ? "FarmGame"
                : ProjectNameTextBox.Text.Trim(),
            WorkMinutes = work,
            BreakMinutes = brk,
            IdlePauseMinutes = idle,
            AutoSaveSeconds = autoSave,
            AutoStart = AutoStartCheckBox.IsChecked == true,
            ResumeUnfinishedSession = ResumeSessionCheckBox.IsChecked == true,
            FilterByCodingApps = FilterByCodingAppsCheckBox.IsChecked == true,
            CodingAppProcessNames = [.._selectedProcesses],
            CloseBehavior = CloseBehaviorComboBox.SelectedIndex == 1
                ? CloseButtonBehavior.Minimize
                : CloseButtonBehavior.Exit
        };

        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private static bool TryReadInt(string text, int min, int max, out int value)
    {
        if (int.TryParse(text.Trim(), out value) && value >= min && value <= max)
        {
            return true;
        }
        value = min;
        return false;
    }

    private static TimerSettings Clone(TimerSettings s) => new()
    {
        ProjectName = s.ProjectName,
        WorkMinutes = s.WorkMinutes,
        BreakMinutes = s.BreakMinutes,
        IdlePauseMinutes = s.IdlePauseMinutes,
        AutoSaveSeconds = s.AutoSaveSeconds,
        AutoStart = s.AutoStart,
        ResumeUnfinishedSession = s.ResumeUnfinishedSession,
        FilterByCodingApps = s.FilterByCodingApps,
        CodingAppProcessNames = [..s.CodingAppProcessNames],
        CloseBehavior = s.CloseBehavior
    };

    private void PickProcessesButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new ProcessPickerWindow(_selectedProcesses) { Owner = this };
        if (picker.ShowDialog() == true)
        {
            _selectedProcesses.Clear();
            _selectedProcesses.AddRange(picker.SelectedProcesses);
            RefreshProcessList();
        }
    }

    private void RemoveSelectedProcessButton_Click(object sender, RoutedEventArgs e)
    {
        var selectedItems = CodingAppsListBox.SelectedItems.Cast<string>().ToList();
        if (selectedItems.Count == 0)
        {
            return;
        }

        foreach (var item in selectedItems)
        {
            _selectedProcesses.Remove(item);
        }

        RefreshProcessList();
        RefreshSummary();
    }

    private void ResetDefaultProcessesButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedProcesses.Clear();
        _selectedProcesses.AddRange(TimerSettings.GetDefaultCodingApps());
        RefreshProcessList();
        RefreshSummary();
    }

    private void AddManualProcessButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择要加入的程序",
            Filter = "程序文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        foreach (var fileName in dialog.FileNames)
        {
            var processName = NormalizeProcessName(Path.GetFileNameWithoutExtension(fileName));
            if (string.IsNullOrWhiteSpace(processName))
            {
                continue;
            }

            if (_selectedProcesses.Contains(processName, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            _selectedProcesses.Add(processName);
        }

        RefreshProcessList();
        RefreshSummary();
    }

    private void ClearProcessesButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedProcesses.Clear();
        RefreshProcessList();
        RefreshSummary();
    }

    private void RefreshProcessList()
    {
        var ordered = _selectedProcesses
            .Select(NormalizeProcessName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _selectedProcesses.Clear();
        _selectedProcesses.AddRange(ordered);
        CodingAppsListBox.ItemsSource = null;
        CodingAppsListBox.ItemsSource = _selectedProcesses;
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        FilterSummaryText.Text = FilterByCodingAppsCheckBox.IsChecked == true ? "已开启" : "未开启";
        ProcessCountSummaryText.Text = $"{_selectedProcesses.Count} 个 / {(ResumeSessionCheckBox.IsChecked == true ? "支持续传" : "不续传")}";
    }

    private static string NormalizeProcessName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }
}
