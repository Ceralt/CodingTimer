using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CodingTimer;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly string _dataDirectory;
    private readonly string _dataPath;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };
    private readonly object _saveLock = new();
    private readonly System.Windows.Forms.NotifyIcon _notifyIcon;
    private bool _forceExit;
    private bool _hasUnsavedChanges;
    private bool _hasResumeCandidate;

    private TimerData _data = new();
    private TimerState _state = TimerState.Ready;
    private CodingSession? _currentSession;
    private DateTimeOffset _lastTickAt;
    private DateTimeOffset? _breakEndsAt;
    private int _postponeCount;
    private int _historyPageOffset;
    private string _lastForegroundProcessName = "";

    public MainWindow()
    {
        InitializeComponent();

        _dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingTimer",
            "data");
        _dataPath = Path.Combine(_dataDirectory, "coding_time_data.json");

        LoadData();
        RestoreUnfinishedSessionIfNeeded();
        ApplySettingsToUi();
        SyncAutoStartToRegistry();
        _notifyIcon = CreateNotifyIcon();
        SystemEvents.SessionEnding += SystemEvents_SessionEnding;
        AppDomain.CurrentDomain.ProcessExit += CurrentDomain_ProcessExit;

        _lastTickAt = DateTimeOffset.Now;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += Timer_Tick;
        _timer.Start();

        UpdateUi();
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        var now = DateTimeOffset.Now;
        var deltaSeconds = Math.Max(0, (int)Math.Round((now - _lastTickAt).TotalSeconds));
        _lastTickAt = now;

        ClockText.Text = now.ToString("HH:mm");

        if (_currentSession != null && deltaSeconds > 0)
        {
            var idleSeconds = IdleTime.GetIdleTime().TotalSeconds;
            var isCodingAppActive = IsCodingAppActive(out var foregroundProcessName);
            _lastForegroundProcessName = foregroundProcessName;

            if (_state == TimerState.Coding)
            {
                if (idleSeconds >= _data.Settings.IdlePauseMinutes * 60)
                {
                    _state = TimerState.IdlePaused;
                    _currentSession.IdleSeconds += deltaSeconds;
                    MarkDataChanged();
                }
                else if (!isCodingAppActive)
                {
                    _state = TimerState.AppPaused;
                    _currentSession.IdleSeconds += deltaSeconds;
                    MarkDataChanged();
                }
                else
                {
                    _currentSession.ActiveSeconds += deltaSeconds;
                    _data.GetToday().ActiveSeconds += deltaSeconds;
                    MarkDataChanged();
                    CheckFocusThreshold();
                }
            }
            else if (_state == TimerState.IdlePaused)
            {
                _currentSession.IdleSeconds += deltaSeconds;
                MarkDataChanged();

                if (idleSeconds < 5)
                {
                    _state = isCodingAppActive ? TimerState.Coding : TimerState.AppPaused;
                }
            }
            else if (_state == TimerState.AppPaused)
            {
                _currentSession.IdleSeconds += deltaSeconds;
                MarkDataChanged();

                if (idleSeconds >= _data.Settings.IdlePauseMinutes * 60)
                {
                    _state = TimerState.IdlePaused;
                }
                else if (isCodingAppActive)
                {
                    _state = TimerState.Coding;
                }
            }
            else if (_state == TimerState.Breaking)
            {
                if (_breakEndsAt.HasValue && now >= _breakEndsAt.Value)
                {
                    _state = TimerState.Ready;
                    _breakEndsAt = null;
                    ShowGentleDialog(
                        "休息结束",
                        "休息时间到了，可以慢慢回到 coding 状态。",
                        "继续 Coding",
                        "先不开始",
                        null,
                        () => StartCoding(),
                        () => UpdateUi(),
                        null);
                }
            }
        }

        UpdateUi();

        AutoSaveIfDue(now);
    }

    private void CheckFocusThreshold()
    {
        if (_currentSession == null || _currentSession.BreakTriggered)
        {
            return;
        }

        var thresholdSeconds = _data.Settings.WorkMinutes * 60 + _postponeCount * 5 * 60;
        if (_currentSession.ActiveSeconds < thresholdSeconds)
        {
            return;
        }

        _currentSession.BreakTriggered = true;
        SaveData();

        ShowGentleDialog(
            "该站起来了",
            $"你已经连续 coding {FormatMinutes(_data.Settings.WorkMinutes)}。站起来活动一下，眼睛和肩颈都会感谢你。",
            "开始休息",
            "延后 5 分钟",
            "跳过本次",
            StartBreak,
            PostponeReminder,
            SkipReminder);
    }

    private void StartStopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_state is TimerState.Coding or TimerState.IdlePaused)
        {
            StopCoding();
        }
        else
        {
            StartCoding();
        }
    }

    private void BreakButton_Click(object sender, RoutedEventArgs e)
    {
        StartBreak();
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        EndCurrentSession();
        _state = TimerState.Ready;
        _breakEndsAt = null;
        _postponeCount = 0;
        SaveData();
        UpdateUi();
    }

    private void OpenSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_data.Settings, _dataPath) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            _data.Settings = dialog.Result;
            ApplySettingsToUi();
            SyncAutoStartToRegistry();
            SaveData();
            UpdateUi();
        }
    }

    private void MainPageTab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || TodayPage == null || DetailsPage == null)
        {
            return;
        }

        var showDetails = DetailsTabButton.IsChecked == true;
        TodayPage.Visibility = showDetails ? Visibility.Collapsed : Visibility.Visible;
        DetailsPage.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PrevHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        _historyPageOffset += 1;
        UpdateHistoryChart();
    }

    private void NextHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        _historyPageOffset = Math.Max(0, _historyPageOffset - 1);
        UpdateHistoryChart();
    }

    private void StartCoding()
    {
        if (_currentSession == null || _currentSession.EndedAt != null || _state == TimerState.Breaking)
        {
            _currentSession = new CodingSession
            {
                Id = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss"),
                Project = _data.Settings.ProjectName,
                StartedAt = DateTimeOffset.Now
            };
            _data.Sessions.Add(_currentSession);
            _postponeCount = 0;
        }

        _state = TimerState.Coding;
        _hasResumeCandidate = false;
        _breakEndsAt = null;
        _lastTickAt = DateTimeOffset.Now;
        SaveData();
        UpdateUi();
    }

    private void StopCoding()
    {
        _state = TimerState.Ready;
        SaveData();
        UpdateUi();
    }

    private void StartBreak()
    {
        if (_currentSession != null)
        {
            _currentSession.BreakTriggered = true;
            _currentSession.BreakTaken = true;
            _currentSession.EndedAt ??= DateTimeOffset.Now;
        }

        _data.GetToday().BreakCount += 1;
        _state = TimerState.Breaking;
        _breakEndsAt = DateTimeOffset.Now.AddMinutes(_data.Settings.BreakMinutes);
        _postponeCount = 0;
        SaveData();
        UpdateUi();
    }

    private void PostponeReminder()
    {
        if (_currentSession == null)
        {
            return;
        }

        _postponeCount += 1;
        _currentSession.BreakTriggered = false;
        _state = TimerState.Coding;
        SaveData();
        UpdateUi();
    }

    private void SkipReminder()
    {
        if (_currentSession != null)
        {
            _currentSession.BreakTaken = false;
        }

        _state = TimerState.Coding;
        SaveData();
        UpdateUi();
    }

    private void EndCurrentSession()
    {
        if (_currentSession is { EndedAt: null })
        {
            _currentSession.EndedAt = DateTimeOffset.Now;
        }

        _currentSession = null;
        _hasResumeCandidate = false;
    }

    private void LoadData()
    {
        Directory.CreateDirectory(_dataDirectory);

        if (File.Exists(_dataPath))
        {
            if (!TryLoadDataFromFile(_dataPath, out _data))
            {
                TryLoadDataFromFile(_dataPath + ".bak", out _data);
            }
        }

        _data.Settings ??= new TimerSettings();
        _data.Settings.EnsureDefaults();
        _data.Sessions ??= [];
        _data.DailyStats ??= new Dictionary<string, DailyStat>();
    }

    private void RestoreUnfinishedSessionIfNeeded()
    {
        if (!_data.Settings.ResumeUnfinishedSession)
        {
            return;
        }

        var unfinishedSessions = _data.Sessions
            .Where(session => session.EndedAt == null)
            .OrderBy(session => session.StartedAt)
            .ToList();

        if (unfinishedSessions.Count == 0)
        {
            return;
        }

        if (unfinishedSessions.Count > 1)
        {
            foreach (var oldSession in unfinishedSessions.Take(unfinishedSessions.Count - 1))
            {
                var elapsedSeconds = Math.Max(0, oldSession.ActiveSeconds + oldSession.IdleSeconds);
                oldSession.EndedAt = oldSession.StartedAt.AddSeconds(elapsedSeconds);
            }
        }

        _currentSession = unfinishedSessions.Last();
        _state = TimerState.Ready;
        _hasResumeCandidate = _currentSession.ActiveSeconds > 0 || _currentSession.IdleSeconds > 0;
        _lastForegroundProcessName = "";
        SaveData();
    }

    private void SaveData()
    {
        lock (_saveLock)
        {
            Directory.CreateDirectory(_dataDirectory);

            var tempPath = _dataPath + ".tmp";
            var backupPath = _dataPath + ".bak";
            var json = JsonSerializer.Serialize(_data, _jsonOptions);

            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_dataPath))
            {
                try
                {
                    File.Replace(tempPath, _dataPath, backupPath, ignoreMetadataErrors: true);
                }
                catch (IOException)
                {
                    File.Copy(_dataPath, backupPath, overwrite: true);
                    File.Move(tempPath, _dataPath, overwrite: true);
                }
            }
            else
            {
                File.Move(tempPath, _dataPath, overwrite: true);
            }

            _hasUnsavedChanges = false;
        }
    }

    private void ApplySettingsToUi()
    {
        CurrentProjectText.Text = _data.Settings.ProjectName;
        CadenceText.Text = $"{_data.Settings.WorkMinutes} 分钟专注 / {_data.Settings.BreakMinutes} 分钟休息";
        var autoStart = _data.Settings.AutoStart ? "已开启开机自启动" : "未开启开机自启动";
        var closeMode = _data.Settings.CloseBehavior == CloseButtonBehavior.Minimize
            ? "点 X 会隐藏到右下角托盘"
            : "点 X 会退出程序";
        var appFilter = _data.Settings.FilterByCodingApps ? "已开启软件检测" : "未开启软件检测";
        var resumeMode = _data.Settings.ResumeUnfinishedSession ? "支持恢复未结束计时" : "不恢复未结束计时";
        AutoStartHintText.Text = $"{autoStart}。{closeMode}。每 {_data.Settings.AutoSaveSeconds} 秒自动保存。{appFilter}。{resumeMode}。";
        AppFilterPillText.Text = _data.Settings.FilterByCodingApps
            ? $"指定软件 {_data.Settings.CodingAppProcessNames.Count} 个"
            : "所有软件";
    }

    private void UpdateUi()
    {
        var activeSeconds = _currentSession?.ActiveSeconds ?? 0;
        FocusTimeText.Text = FormatDuration(activeSeconds);

        var remainingSeconds = Math.Max(0, _data.Settings.WorkMinutes * 60 - activeSeconds);
        CycleProgressText.Text = _state == TimerState.Breaking && _breakEndsAt.HasValue
            ? $"休息剩余 {FormatDuration((int)Math.Max(0, (_breakEndsAt.Value - DateTimeOffset.Now).TotalSeconds))}"
            : $"距离休息提醒还有 {Math.Ceiling(remainingSeconds / 60.0)} 分钟";

        CycleProgressBar.Value = _data.Settings.WorkMinutes <= 0
            ? 0
            : Math.Min(100, activeSeconds * 100.0 / (_data.Settings.WorkMinutes * 60));

        var today = _data.GetToday();
        TodayTotalText.Text = FormatDuration(today.ActiveSeconds);
        BreakCountText.Text = today.BreakCount.ToString();
        UpdateHistoryChart();

        StartStopButton.Content = _state is TimerState.Coding or TimerState.IdlePaused or TimerState.AppPaused
            ? "暂停 Coding"
            : _hasResumeCandidate ? "继续 Coding" : "开始 Coding";
        BreakButton.IsEnabled = _state is TimerState.Coding or TimerState.IdlePaused or TimerState.AppPaused;
        ResetButton.IsEnabled = _currentSession != null;

        if (_state == TimerState.Ready && _hasResumeCandidate && _currentSession != null)
        {
            SetStatus("可继续", $"检测到上次未结束计时，当前已恢复到 {FormatDuration(_currentSession.ActiveSeconds)}。点击继续即可接着记。", "Resume", "#EEF0F7", "#356AA0");
            return;
        }

        switch (_state)
        {
            case TimerState.Coding:
                SetStatus("Coding 中", "正在记录有效 coding 时间。", "Focus", "#DDEFE5", "#2E7D5B");
                break;
            case TimerState.IdlePaused:
                SetStatus("空闲暂停", "检测到暂时离开电脑，已暂停计时。", "Paused", "#F7E7D8", "#A45E2A");
                break;
            case TimerState.AppPaused:
                var processName = string.IsNullOrWhiteSpace(_lastForegroundProcessName) ? "当前软件" : _lastForegroundProcessName;
                SetStatus("软件暂停", $"{processName} 不在 coding 软件列表中，已暂停计时。", "Filtered", "#F7E7D8", "#A45E2A");
                break;
            case TimerState.Breaking:
                SetStatus("休息中", "现在不计入 coding 时间，站起来活动一下。", "Break", "#E8EEF7", "#356AA0");
                break;
            default:
                SetStatus("未开始", "点击开始后，我会记录你的有效 coding 时间。", "Ready", "#EEE7D8", "#574D3C");
                break;
        }
    }

    private void SetStatus(string title, string hint, string pill, string background, string foreground)
    {
        StatusText.Text = title;
        StatusHintText.Text = hint;
        StatusPillText.Text = pill;
        StatusPill.Background = BrushFromHex(background);
        StatusPillText.Foreground = BrushFromHex(foreground);
    }

    private void ShowGentleDialog(
        string title,
        string message,
        string primaryText,
        string? secondaryText,
        string? tertiaryText,
        Action? primaryAction,
        Action? secondaryAction,
        Action? tertiaryAction)
    {
        var dialog = new ReminderWindow(title, message, primaryText, secondaryText, tertiaryText)
        {
            Owner = this
        };

        var result = dialog.ShowDialog();
        if (result == true)
        {
            primaryAction?.Invoke();
        }
        else if (dialog.SelectedAction == ReminderAction.Secondary)
        {
            secondaryAction?.Invoke();
        }
        else if (dialog.SelectedAction == ReminderAction.Tertiary)
        {
            tertiaryAction?.Invoke();
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_forceExit && _data.Settings.CloseBehavior == CloseButtonBehavior.Minimize)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        EndCurrentSession();
        SaveData();
        SystemEvents.SessionEnding -= SystemEvents_SessionEnding;
        AppDomain.CurrentDomain.ProcessExit -= CurrentDomain_ProcessExit;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        base.OnClosing(e);
    }

    private bool TryLoadDataFromFile(string path, out TimerData data)
    {
        data = new TimerData();

        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(path);
            data = JsonSerializer.Deserialize<TimerData>(json, _jsonOptions) ?? new TimerData();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void MarkDataChanged()
    {
        _hasUnsavedChanges = true;
    }

    private void AutoSaveIfDue(DateTimeOffset now)
    {
        if (!_hasUnsavedChanges)
        {
            return;
        }

        var interval = Math.Clamp(_data.Settings.AutoSaveSeconds, 1, 60);
        if (now.Second % interval == 0)
        {
            SaveData();
        }
    }

    private void SystemEvents_SessionEnding(object sender, SessionEndingEventArgs e)
    {
        SaveDataSafely();
    }

    private void CurrentDomain_ProcessExit(object? sender, EventArgs e)
    {
        SaveDataSafely();
    }

    private void SaveDataSafely()
    {
        try
        {
            SaveData();
        }
        catch
        {
            // Best effort during shutdown; the periodic autosave already keeps recent progress on disk.
        }
    }

    private bool IsCodingAppActive(out string processName)
    {
        processName = ForegroundApp.GetForegroundProcessName();

        if (!_data.Settings.FilterByCodingApps)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        var allowedApps = _data.Settings.CodingAppProcessNames
            .Select(NormalizeProcessName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return allowedApps.Contains(NormalizeProcessName(processName));
    }

    private static string NormalizeProcessName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }

    private System.Windows.Forms.NotifyIcon CreateNotifyIcon()
    {
        var icon = GetAppIcon();

        var notifyIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = icon,
            Text = "Coding Timer",
            Visible = true,
            ContextMenuStrip = new System.Windows.Forms.ContextMenuStrip()
        };

        notifyIcon.ContextMenuStrip.Items.Add("打开 Coding Timer", null, (_, _) => RestoreFromTray());
        notifyIcon.ContextMenuStrip.Items.Add("开始 / 暂停 Coding", null, (_, _) =>
        {
            Dispatcher.Invoke(() =>
            {
                if (_state is TimerState.Coding or TimerState.IdlePaused)
                {
                    StopCoding();
                }
                else
                {
                    StartCoding();
                }
            });
        });
        notifyIcon.ContextMenuStrip.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        notifyIcon.ContextMenuStrip.Items.Add("退出", null, (_, _) => ExitFromTray());
        notifyIcon.DoubleClick += (_, _) => RestoreFromTray();

        return notifyIcon;
    }

    private static System.Drawing.Icon GetAppIcon()
    {
        var exePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            return System.Drawing.Icon.ExtractAssociatedIcon(exePath) ?? System.Drawing.SystemIcons.Application;
        }

        var fallbackPath = Path.Combine(AppContext.BaseDirectory, "Assets", "coding-timer-icon.ico");
        return File.Exists(fallbackPath)
            ? new System.Drawing.Icon(fallbackPath)
            : System.Drawing.SystemIcons.Application;
    }

    private void HideToTray()
    {
        SaveData();
        Hide();
        ShowInTaskbar = false;
        _notifyIcon.Visible = true;
        _notifyIcon.Text = "Coding Timer - 已在托盘运行";
    }

    private void RestoreFromTray()
    {
        Dispatcher.Invoke(() =>
        {
            ShowInTaskbar = true;
            Show();
            WindowState = WindowState.Normal;
            Activate();
        });
    }

    private void ExitFromTray()
    {
        Dispatcher.Invoke(() =>
        {
            _forceExit = true;
            Close();
        });
    }

    private void UpdateHistoryChart()
    {
        HistoryBarsPanel.Children.Clear();

        var endDate = DateTime.Today.AddDays(-_historyPageOffset * 7);
        var startDate = endDate.AddDays(-6);
        HistoryRangeText.Text = $"{startDate:MM/dd} - {endDate:MM/dd}";
        NextHistoryButton.IsEnabled = _historyPageOffset > 0;

        var days = Enumerable.Range(0, 7)
            .Select(i => startDate.AddDays(i))
            .ToList();
        var maxSeconds = Math.Max(1, days.Max(GetActiveSecondsForDate));

        foreach (var day in days)
        {
            var seconds = GetActiveSecondsForDate(day);
            var ratio = Math.Max(0.04, seconds / (double)maxSeconds);

            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });

            var label = new TextBlock
            {
                Text = day == DateTime.Today ? "今天" : day.ToString("MM/dd"),
                FontSize = 11,
                Foreground = BrushFromHex("#62645F"),
                VerticalAlignment = VerticalAlignment.Center
            };

            var track = new Grid
            {
                Height = 16,
                VerticalAlignment = VerticalAlignment.Center,
                Background = BrushFromHex("#E6DFD1")
            };
            var bar = new System.Windows.Shapes.Rectangle
            {
                RadiusX = 4,
                RadiusY = 4,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                Fill = BrushFromHex(seconds > 0 ? "#2E7D5B" : "#CFC7B8")
            };
            bar.Width = Math.Max(8, 210 * ratio);
            track.Children.Add(bar);

            var value = new TextBlock
            {
                Text = FormatCompact(seconds),
                FontSize = 11,
                Foreground = BrushFromHex("#62645F"),
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            Grid.SetColumn(label, 0);
            Grid.SetColumn(track, 1);
            Grid.SetColumn(value, 2);
            row.Children.Add(label);
            row.Children.Add(track);
            row.Children.Add(value);
            HistoryBarsPanel.Children.Add(row);
        }
    }

    private int GetActiveSecondsForDate(DateTime date)
    {
        var key = date.ToString("yyyy-MM-dd");
        if (_data.DailyStats.TryGetValue(key, out var stat))
        {
            return stat.ActiveSeconds;
        }

        return _data.Sessions
            .Where(s => s.StartedAt.LocalDateTime.Date == date.Date)
            .Sum(s => s.ActiveSeconds);
    }

    private const string AutoStartRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutoStartValueName = "CodingTimer";

    private static void SyncAutoStartToRegistry(bool enabled, string exePath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(AutoStartRegistryKey, writable: true);
        if (key == null)
        {
            return;
        }

        if (enabled)
        {
            var quoted = $"\"{exePath}\"";
            var existing = key.GetValue(AutoStartValueName) as string;
            if (!string.Equals(existing, quoted, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(AutoStartValueName, quoted, RegistryValueKind.String);
            }
        }
        else if (key.GetValue(AutoStartValueName) != null)
        {
            key.DeleteValue(AutoStartValueName, throwOnMissingValue: false);
        }
    }

    private void SyncAutoStartToRegistry()
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return;
        }

        try
        {
            SyncAutoStartToRegistry(_data.Settings.AutoStart, exePath);
        }
        catch
        {
            // Registry access can fail under restricted policies — silently keep the in-app setting.
        }
    }

    private static string FormatDuration(int totalSeconds)
    {
        var span = TimeSpan.FromSeconds(totalSeconds);
        return $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
    }

    private static string FormatCompact(int totalSeconds)
    {
        var span = TimeSpan.FromSeconds(totalSeconds);
        return $"{(int)span.TotalHours}h {span.Minutes}m";
    }

    private static string FormatMinutes(int minutes)
    {
        return $"{minutes} 分钟";
    }

    private static SolidColorBrush BrushFromHex(string hex)
    {
        return new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
    }
}

public enum TimerState
{
    Ready,
    Coding,
    IdlePaused,
    AppPaused,
    Breaking
}

public sealed class TimerData
{
    public TimerSettings Settings { get; set; } = new();
    public List<CodingSession> Sessions { get; set; } = [];
    public Dictionary<string, DailyStat> DailyStats { get; set; } = [];

    public DailyStat GetToday()
    {
        var key = DateTimeOffset.Now.ToString("yyyy-MM-dd");
        if (!DailyStats.TryGetValue(key, out var stat))
        {
            stat = new DailyStat();
            DailyStats[key] = stat;
        }

        return stat;
    }
}

public sealed class TimerSettings
{
    private static readonly string[] DefaultCodingApps =
    [
        "Code",
        "devenv",
        "rider64",
        "Unity",
        "Unity Hub",
        "WindowsTerminal",
        "powershell",
        "cmd"
    ];

    public string ProjectName { get; set; } = "FarmGame";
    public int WorkMinutes { get; set; } = 50;
    public int BreakMinutes { get; set; } = 10;
    public int IdlePauseMinutes { get; set; } = 5;
    public int AutoSaveSeconds { get; set; } = 5;
    public bool AutoStart { get; set; }
    public bool ResumeUnfinishedSession { get; set; } = true;
    public bool FilterByCodingApps { get; set; }
    public List<string> CodingAppProcessNames { get; set; } = [..DefaultCodingApps];
    public CloseButtonBehavior CloseBehavior { get; set; } = CloseButtonBehavior.Exit;

    public void EnsureDefaults()
    {
        if (CodingAppProcessNames == null || CodingAppProcessNames.Count == 0)
        {
            CodingAppProcessNames = [..DefaultCodingApps];
        }

        AutoSaveSeconds = Math.Clamp(AutoSaveSeconds <= 0 ? 5 : AutoSaveSeconds, 1, 60);
    }

    public static List<string> GetDefaultCodingApps()
    {
        return [..DefaultCodingApps];
    }
}

public enum CloseButtonBehavior
{
    Exit,
    Minimize
}

public sealed class CodingSession
{
    public string Id { get; set; } = "";
    public string Project { get; set; } = "FarmGame";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public int ActiveSeconds { get; set; }
    public int IdleSeconds { get; set; }
    public bool BreakTriggered { get; set; }
    public bool BreakTaken { get; set; }
    public string Notes { get; set; } = "";
}

public sealed class DailyStat
{
    public int ActiveSeconds { get; set; }
    public int BreakCount { get; set; }
}

public static class IdleTime
{
    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo plii);

    public static TimeSpan GetIdleTime()
    {
        var info = new LastInputInfo();
        info.Size = (uint)Marshal.SizeOf(info);
        return GetLastInputInfo(ref info)
            ? TimeSpan.FromMilliseconds(Environment.TickCount64 - info.Time)
            : TimeSpan.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }
}

public static class ForegroundApp
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public static string GetForegroundProcessName()
    {
        try
        {
            var handle = GetForegroundWindow();
            if (handle == IntPtr.Zero)
            {
                return "";
            }

            GetWindowThreadProcessId(handle, out var processId);
            if (processId == 0)
            {
                return "";
            }

            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch
        {
            return "";
        }
    }
}
