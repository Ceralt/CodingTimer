using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace CodingTimer;

public partial class ProcessPickerWindow : Window
{
    private readonly ObservableCollection<ProcessItem> _allProcesses = [];

    public List<string> SelectedProcesses { get; } = [];

    public ProcessPickerWindow(IEnumerable<string> currentProcesses)
    {
        InitializeComponent();

        var selected = currentProcesses
            .Select(NormalizeProcessName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        LoadProcesses(selected);
        ApplyFilter();
        RefreshSelectedList();
    }

    private void LoadProcesses(HashSet<string> selected)
    {
        _allProcesses.Clear();

        var items = Process.GetProcesses()
            .Select(CreateProcessItem)
            .Where(item => item != null)
            .Cast<ProcessItem>()
            .GroupBy(item => item.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var first = group.First();
                first.DisplayName = group.Count() > 1 ? $"{first.DisplayName} ({group.Count()})" : first.DisplayName;
                return first;
            })
            .OrderByDescending(item => selected.Contains(item.ProcessName))
            .ThenBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var item in items)
        {
            item.IsSelected = selected.Contains(item.ProcessName);
            item.PropertyChanged += ProcessItem_PropertyChanged;
            _allProcesses.Add(item);
        }
    }

    private static ProcessItem? CreateProcessItem(Process process)
    {
        try
        {
            var processName = NormalizeProcessName(process.ProcessName);
            if (string.IsNullOrWhiteSpace(processName))
            {
                return null;
            }

            var displayName = process.ProcessName;
            var subtitle = string.IsNullOrWhiteSpace(process.MainWindowTitle)
                ? "后台进程"
                : process.MainWindowTitle;
            var icon = TryLoadProcessIcon(process);

            return new ProcessItem
            {
                ProcessName = processName,
                DisplayName = displayName,
                Icon = icon,
                Subtitle = subtitle,
                IconFallbackText = icon == null ? processName[..1].ToUpperInvariant() : ""
            };
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? TryLoadProcessIcon(Process process)
    {
        try
        {
            var path = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }

            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null)
            {
                return null;
            }

            return System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(18, 18));
        }
        catch
        {
            return null;
        }
    }

    private void SearchTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        ApplyFilter();
    }

    private void RefreshProcessesButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = _allProcesses
            .Where(item => item.IsSelected)
            .Select(item => item.ProcessName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        LoadProcesses(selected);
        ApplyFilter();
        RefreshSelectedList();
    }

    private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _allProcesses)
        {
            item.IsSelected = false;
        }

        RefreshSelectedList();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedProcesses.Clear();
        SelectedProcesses.AddRange(_allProcesses.Where(item => item.IsSelected).Select(item => item.ProcessName));
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ProcessItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProcessItem.IsSelected))
        {
            RefreshSelectedList();
        }
    }

    private void ApplyFilter()
    {
        var query = SearchTextBox.Text.Trim();
        var filtered = _allProcesses
            .Where(item =>
                string.IsNullOrWhiteSpace(query) ||
                item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        ProcessesListBox.ItemsSource = null;
        ProcessesListBox.ItemsSource = filtered;
    }

    private void RefreshSelectedList()
    {
        var selected = _allProcesses
            .Where(item => item.IsSelected)
            .Select(item => item.ProcessName)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        SelectedCountText.Text = $"已选 {selected.Count} 个";
        SelectedProcessesListBox.ItemsSource = null;
        SelectedProcessesListBox.ItemsSource = selected;
    }

    private static string NormalizeProcessName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }
}

public sealed class ProcessItem : INotifyPropertyChanged
{
    private bool _isSelected;

    public string DisplayName { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string IconFallbackText { get; set; } = "";
    public BitmapSource? Icon { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
