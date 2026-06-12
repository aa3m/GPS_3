using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Windows.Graphics; // added for SizeInt32

namespace GPS_3
{
    public sealed partial class MainWindow : Window
    {
        private System.IO.Ports.SerialPort? _serial;
        private DateTime? _latestGpsUtc;
        private readonly DispatcherQueue _uiQueue;

        public MainWindow()
        {
            InitializeComponent();
            // Set size in code-behind (WinUI Window does not support Width/Height in XAML)
            try
            {
                // Use AppWindow.Resize because WinUI Window does not expose Width/Height properties
                this.AppWindow?.Resize(new SizeInt32 { Width = 1860, Height = 1020 });
            }
            catch
            {
                // ignore if AppWindow/Resize unavailable (platform/tooling differences)
            }

            // populate COM port list
            PopulateComPorts();

            _uiQueue = DispatcherQueue.GetForCurrentThread();
            UpdateSystemTimeDisplay();
            var timer = new System.Timers.Timer(1000);
            timer.Elapsed += (_, __) => _uiQueue.TryEnqueue(() => UpdateSystemTimeDisplay());
            timer.Start();
        }

        private void PopulateComPorts()
        {
            try
            {
                var ports = SerialPort.GetPortNames();
                ComPortComboBox.ItemsSource = ports;
                if (ports.Length > 0)
                {
                    ComPortComboBox.SelectedIndex = 0;
                }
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

        private void RefreshPortsButton_Click(object sender, RoutedEventArgs e)
        {
            PopulateComPorts();
        }

        private void UpdateSystemTimeDisplay()
        {
            SystemTimeText.Text = DateTime.UtcNow.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        }

        private void ConnectButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_serial is not null && _serial.IsOpen) return;

                // read port from ComboBox (editable) or its selected item
                var port = (ComPortComboBox.SelectedItem as string) ?? ComPortComboBox.Text.Trim();
                var baud = int.TryParse(BaudTextBox.Text, out var b) ? b : 9600;

                // use a local, strongly-typed variable so the compiler resolves the DataReceived event
                var sp = new System.IO.Ports.SerialPort(port, baud)
                {
                    NewLine = "\r\n",
                    ReadTimeout = 2000,
                    DtrEnable = true,
                    RtsEnable = true,
                };

                sp.DataReceived += Serial_DataReceived;
                sp.Open();

                // store the opened port in the field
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

                // use pattern matching to get a non-null, strongly-typed local variable
                if (_serial is System.IO.Ports.SerialPort sp)
                {
                    sp.DataReceived -= Serial_DataReceived;
                    sp.Close();
                    sp.Dispose();
                }

                _serial = null;

                ConnectButton.IsEnabled = true;
                DisconnectButton.IsEnabled = false;
                UpdateSystemTimeButton.IsEnabled = false;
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
                var sp = sender as System.IO.Ports.SerialPort;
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
                    StatusText.Text = "GPS fix not valid";
                    return;
                }

                var parsed = TryParseRmcUtc(timeField, dateField, out DateTime utc);
                if (parsed)
                {
                    _latestGpsUtc = utc;
                    GpsUtcText.Text = utc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'");
                    GpsLocalText.Text = utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
                    UpdateSystemTimeButton.IsEnabled = true;
                    StatusText.Text = "GPS time parsed";
                }
                else
                {
                    StatusText.Text = "Failed to parse RMC";
                }
            }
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
            StatusText.Text = ok ? "System time updated" : $"Failed to set system time (last error: {Marshal.GetLastWin32Error()})";
        }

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

            bool result = SetSystemTime(ref st);
            return result;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetSystemTime(ref SYSTEMTIME st);

        [StructLayout(LayoutKind.Sequential)]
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
    }
}

