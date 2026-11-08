using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System.IO.Ports;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.Graphics; // for SizeInt32 and PointInt32
using WinRT.Interop;

namespace GPS_3
{
    public sealed partial class MainWindow : Window
    {
        private SerialPort? _serial;
        private DateTime? _latestGpsUtc;
        private readonly DispatcherQueue _uiQueue;

        private const string SettingsFolderName = "GPS_3";
        private const string SettingsFileName = "settings.json";

        // Persist width, height, position X/Y, and the auto-sync interval.
        private record WindowSizeSettings(
            int Width,
            int Height,
            int X,
            int Y,
            int AutoSyncInterval = 1);

        private DispatcherQueueTimer? _autoSyncTimer;
        private bool _autoSyncEnabled;

        public MainWindow()
        {
            InitializeComponent();

            // Defer restore until window is activated so AppWindow is available
            this.Activated += MainWindow_Activated;

            // Persist size on close
            this.Closed += MainWindow_Closed;

            // populate COM port list
            PopulateComPorts();

            AutoSyncIntervalComboBox.ItemsSource = Enumerable.Range(1, 999);
            AutoSyncIntervalComboBox.SelectedItem = 1;

            _uiQueue = DispatcherQueue.GetForCurrentThread();
            UpdateSystemTimeDisplay();
            var timer = new System.Timers.Timer(1000);
            timer.Elapsed += (_, __) => _uiQueue.TryEnqueue(() => UpdateSystemTimeDisplay());
            timer.Start();

            _autoSyncTimer = _uiQueue.CreateTimer();
            _autoSyncTimer.Tick += AutoSyncTimer_Tick;
        }

        private void MainWindow_Activated(object? sender, WindowActivatedEventArgs e)
        {
            try
            {
                // Only run once
                this.Activated -= MainWindow_Activated;

                var settings = LoadWindowSize();

                if (settings is not null &&
                    settings.AutoSyncInterval >= 1 &&
                    settings.AutoSyncInterval <= 999)
                {
                    AutoSyncIntervalComboBox.SelectedItem = settings.AutoSyncInterval;
                }

                var appWindow = GetAppWindow();

                if (settings is not null && settings.Width > 0 && settings.Height > 0)
                {
                    if (appWindow != null)
                    {
                        try
                        {
                            try
                            {
                                appWindow.Move(new PointInt32
                                {
                                    X = settings.X,
                                    Y = settings.Y
                                });
                            }
                            catch
                            {
                            }

                            try
                            {
                                appWindow.Resize(new SizeInt32
                                {
                                    Width = settings.Width,
                                    Height = settings.Height
                                });
                            }
                            catch
                            {
                            }
                        }
                        catch
                        {
                            // Ignore resize/move errors.
                        }
                    }
                }
                else
                {
                    // Sensible default.
                    if (appWindow != null)
                    {
                        try
                        {
                            appWindow.Resize(new SizeInt32
                            {
                                Width = 800,
                                Height = 520
                            });
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
                // Ignore restore errors.
            }
        }

        private void MainWindow_Closed(object? sender, WindowEventArgs e)
        {
            try
            {
                SaveWindowSize();
            }
            catch
            {
                // ignore save errors
            }
        }

        private AppWindow? GetAppWindow()
        {
            try
            {
                var hwnd = WindowNative.GetWindowHandle(this);
                // Use Win32Interop.GetWindowIdFromWindow to obtain the WindowId from an HWND
                var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
                return AppWindow.GetFromWindowId(windowId);
            }
            catch
            {
                return null;
            }
        }

        private WindowSizeSettings? LoadWindowSize()
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), SettingsFolderName);
            string path = Path.Combine(folder, SettingsFileName);
            if (!File.Exists(path)) return null;

            try
            {
                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<WindowSizeSettings>(json);
            }
            catch
            {
                return null;
            }
        }

        private void SaveWindowSize()
        {
            try
            {
                int w = 0;
                int h = 0;
                int x = 0;
                int y = 0;

                // Prefer AppWindow size/position when available.
                try
                {
                    var appWindow = GetAppWindow();

                    if (appWindow != null)
                    {
                        var size = appWindow.Size;
                        var position = appWindow.Position;

                        w = size.Width;
                        h = size.Height;
                        x = position.X;
                        y = position.Y;
                    }
                }
                catch
                {
                    // Ignore AppWindow errors.
                }

                // Fallback to rendered content size.
                if (w <= 0 || h <= 0)
                {
                    try
                    {
                        if (Content is FrameworkElement fe)
                        {
                            w = Math.Max(1, (int)Math.Round(fe.ActualWidth));
                            h = Math.Max(1, (int)Math.Round(fe.ActualHeight));
                        }
                    }
                    catch
                    {
                        // Ignore fallback errors.
                    }
                }

                if (w <= 0)
                {
                    w = 1200;
                }

                if (h <= 0)
                {
                    h = 720;
                }

                int autoSyncInterval = 1;

                if (AutoSyncIntervalComboBox.SelectedItem is int selectedInterval &&
                    selectedInterval >= 1 &&
                    selectedInterval <= 999)
                {
                    autoSyncInterval = selectedInterval;
                }

                var settings = new WindowSizeSettings(
                    w,
                    h,
                    x,
                    y,
                    autoSyncInterval);

                var folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    SettingsFolderName);

                Directory.CreateDirectory(folder);

                var path = Path.Combine(folder, SettingsFileName);
                var json = JsonSerializer.Serialize(
                    settings,
                    new JsonSerializerOptions
                    {
                        WriteIndented = true
                    });

                File.WriteAllText(path, json);
            }
            catch
            {
                // Swallow save errors.
            }
        }

        private void PopulateComPorts()
        {
            try
            {
                var ports = SerialPort.GetPortNames();
                ComPortComboBox.ItemsSource = ports;
                if (ports.Length > 0) ComPortComboBox.SelectedIndex = 0;
                else
                {
                    ComPortComboBox.SelectedIndex = -1;
                    ComPortComboBox.Text = string.Empty;
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Failed to enumerate ports: {ex.Message}";
            }
        }

        private void RefreshPortsButton_Click(object sender, RoutedEventArgs e) => PopulateComPorts();

        // Update system time display and difference
        private void UpdateSystemTimeDisplay()
        {
            SystemTimeText.Text = DateTime.UtcNow.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            UpdateTimeDifferenceDisplay();
        }

        // New: compute and display difference between GPS local time and PC system time
        private void UpdateTimeDifferenceDisplay()
        {
            if (_latestGpsUtc is null)
            {
                TimeDiffText.Text = "n/a";
                return;
            }

            var gpsLocal = _latestGpsUtc.Value.ToLocalTime();
            var sysLocal = DateTime.Now;
            var diff = gpsLocal - sysLocal;
            var sign = diff.TotalSeconds >= 0 ? "+" : "-";
            var adiff = diff.Duration();
            int hours = (int)adiff.TotalHours;
            TimeDiffText.Text = $"{sign}{hours:D2}:{adiff.Minutes:D2}:{adiff.Seconds:D2}";
        }

        private void ConnectButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_serial is not null && _serial.IsOpen) return;

                var port = (ComPortComboBox.SelectedItem as string) ?? ComPortComboBox.Text.Trim();
                var baud = int.TryParse(BaudTextBox.Text, out var b) ? b : 9600;

                var sp = new SerialPort(port, baud)
                {
                    NewLine = "\r\n",
                    ReadTimeout = 2000,
                    DtrEnable = true,
                    RtsEnable = true,
                };

                sp.DataReceived += Serial_DataReceived;
                sp.Open();

                _serial = sp;

                ConnectButton.IsEnabled = false;
                DisconnectButton.IsEnabled = true;
                StatusText.Text = $"Connected to {port} @ {baud}";
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Connect error: {ex.Message}";
            }
        }

        private void DisconnectButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_serial is null) return;

                if (_serial is SerialPort sp)
                {
                    sp.DataReceived -= Serial_DataReceived;
                    sp.Close();
                    sp.Dispose();
                }

                _serial = null;

                if (_autoSyncEnabled)
                {
                    DisableAutomaticTimeSync();
                }

                ConnectButton.IsEnabled = true;
                DisconnectButton.IsEnabled = false;
                UpdateSystemTimeButton.IsEnabled = false;
                AutoSyncButton.IsEnabled = false;
                StatusText.Text = "Disconnected";
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Disconnect error: {ex.Message}";
            }
        }

        private void Serial_DataReceived(object? sender, SerialDataReceivedEventArgs e)
        {
            try
            {
                var sp = sender as SerialPort;
                if (sp is null) return;

                while (sp.BytesToRead > 0)
                {
                    string line = sp.ReadLine();
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    _uiQueue.TryEnqueue(() =>
                    {
                        RawNmeaTextBox.Text = line;
                        ParseNmeaLine(line);
                    });
                }
            }
            catch
            {
                // ignore transient read errors
            }
        }

        private void ParseNmeaLine(string line)
        {
            if (!line.StartsWith("$")) return;

            var fields = line.Split(',');
            if (fields.Length == 0) return;

            var type = fields[0];
            if (type.Contains("RMC") && fields.Length >= 10)
            {
                var timeField = fields[1];
                var status = fields[2];
                var dateField = fields[9];

                if (status != "A")
                {
                    InvalidateGpsTime("GPS fix not valid");
                    return;
                }

                var parsed = TryParseRmcUtc(timeField, dateField, out DateTime utc);
                if (parsed)
                {
                    _latestGpsUtc = utc;
                    GpsUtcText.Text = utc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'");
                    GpsLocalText.Text = utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

                    UpdateSystemTimeButton.IsEnabled = HasValidComPort();
                    AutoSyncButton.IsEnabled = HasValidComPort();

                    StatusText.Text = "GPS time parsed";

                    // Update the time difference display whenever new GPS time arrives
                    UpdateTimeDifferenceDisplay();
                }
                else
                {
                    InvalidateGpsTime("Failed to parse RMC");
                }
            }
        }

        private void InvalidateGpsTime(string status)
        {
            _latestGpsUtc = null;

            if (_autoSyncEnabled)
            {
                _autoSyncTimer?.Stop();
                _autoSyncEnabled = false;
                AutoSyncIntervalComboBox.IsEnabled = true;
                AutoSyncButton.Content = "Turn Auto-sync ON";
            }

            UpdateSystemTimeButton.IsEnabled = false;
            AutoSyncButton.IsEnabled = false;
            StatusText.Text = status;
        }

        private bool TryParseRmcUtc(string timeField, string dateField, out DateTime utc)
        {
            utc = DateTime.MinValue;

            if (string.IsNullOrWhiteSpace(timeField) || string.IsNullOrWhiteSpace(dateField)) return false;

            var timeMatch = Regex.Match(timeField, @"^(\d{2})(\d{2})(\d{2})(\.\d+)?");
            var dateMatch = Regex.Match(dateField, @"^(\d{2})(\d{2})(\d{2})");

            if (!timeMatch.Success || !dateMatch.Success) return false;
            try
            {
                int hh = int.Parse(timeMatch.Groups[1].Value);
                int mm = int.Parse(timeMatch.Groups[2].Value);
                int ss = int.Parse(timeMatch.Groups[3].Value);
                int dd = int.Parse(dateMatch.Groups[1].Value);
                int mo = int.Parse(dateMatch.Groups[2].Value);
                int yy = int.Parse(dateMatch.Groups[3].Value);

                int year = 2000 + yy;
                utc = new DateTime(year, mo, dd, hh, mm, ss, DateTimeKind.Utc);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void UpdateSystemTimeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_latestGpsUtc == null)
            {
                StatusText.Text = "No GPS time available";
                return;
            }

            bool ok = SetSystemTimeUtc(_latestGpsUtc.Value);
            StatusText.Text = ok ? "System time updated" : $"Failed to set system time (last error: {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})";
        }

        private void AutoSyncButton_Click(object sender, RoutedEventArgs e)
        {
            if (!HasValidComPort())
            {
                if (_autoSyncEnabled)
                {
                    DisableAutomaticTimeSync();
                }

                AutoSyncButton.IsEnabled = false;
                StatusText.Text = "Automatic sync requires a valid connected COM port";
                return;
            }

            if (_latestGpsUtc is null)
            {
                StatusText.Text = "Automatic sync requires a valid GPS time";
                AutoSyncButton.IsEnabled = false;
                return;
            }

            if (_autoSyncEnabled)
            {
                DisableAutomaticTimeSync();
                return;
            }

            if (AutoSyncIntervalComboBox.SelectedItem is not int intervalMinutes ||
                intervalMinutes < 1 ||
                intervalMinutes > 999)
            {
                StatusText.Text = "Select an interval from 1 to 999 minutes";
                return;
            }

            if (_autoSyncTimer is null)
            {
                StatusText.Text = "Automatic synchronization is unavailable";
                return;
            }

            _autoSyncTimer.Interval = TimeSpan.FromMinutes(intervalMinutes);
            _autoSyncTimer.Start();

            _autoSyncEnabled = true;
            AutoSyncIntervalComboBox.IsEnabled = false;
            AutoSyncButton.Content = "Turn Auto-sync OFF";
            StatusText.Text = $"Automatic sync enabled: every {intervalMinutes} minute(s)";
        }

        private void DisableAutomaticTimeSync()
        {
            _autoSyncTimer?.Stop();

            _autoSyncEnabled = false;
            AutoSyncIntervalComboBox.IsEnabled = true;
            AutoSyncButton.Content = "Turn Auto-sync ON";
            StatusText.Text = "Automatic sync disabled";
        }

        private void AutoSyncTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            if (!_autoSyncEnabled)
            {
                return;
            }

            if (_latestGpsUtc is null)
            {
                InvalidateGpsTime("Automatic sync requires a valid GPS time");
                return;
            }

            bool ok = SetSystemTimeUtc(_latestGpsUtc.Value);

            StatusText.Text = ok
                ? $"System time automatically updated at {DateTime.Now:HH:mm:ss}"
                : $"Automatic sync failed (last error: {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}";
            UpdateSystemTimeDisplay();
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetSystemTime(ref SYSTEMTIME st);

        private bool SetSystemTimeUtc(DateTime utc)
        {
            DateTime t = utc.ToUniversalTime();

            var st = new SYSTEMTIME
            {
                Year = (ushort)t.Year,
                Month = (ushort)t.Month,
                Day = (ushort)t.Day,
                Hour = (ushort)t.Hour,
                Minute = (ushort)t.Minute,
                Second = (ushort)t.Second,
                Milliseconds = (ushort)t.Millisecond
            };

            return SetSystemTime(ref st);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct SYSTEMTIME
        {
            public ushort Year;
            public ushort Month;
            public ushort DayOfWeek;
            public ushort Day;
            public ushort Hour;
            public ushort Minute;
            public ushort Second;
            public ushort Milliseconds;
        }

        private bool HasValidComPort()
        {
            if (_serial is null || !_serial.IsOpen)
            {
                return false;
            }

            var portName = _serial.PortName;

            return SerialPort.GetPortNames()
                .Contains(portName, StringComparer.OrdinalIgnoreCase);
        }
    }
}

