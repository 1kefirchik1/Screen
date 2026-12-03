using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace PhoneCast;

public partial class MainWindow : Window
{
    const string MirrorTitle = "Phone Screen";
    const string PhoneDir = "/sdcard/Download/PhoneCast";

    readonly AppSettings _cfg = AppSettings.Load();
    Process? _proc;
    bool _userStopped;
    int _reconnectTries;
    DateTime _startedAt;

    public MainWindow()
    {
        InitializeComponent();
        Tools.Init();

        TbIp.Text = _cfg.Ip;
        ChkAutoConnect.IsChecked = _cfg.AutoConnect;
        ChkAudio.IsChecked = _cfg.Audio;
        ChkControl.IsChecked = _cfg.Control;
        ChkAwake.IsChecked = _cfg.Awake;
        ChkScreenOff.IsChecked = _cfg.ScreenOff;
        ChkOnTop.IsChecked = _cfg.OnTop;
        ChkReconnect.IsChecked = _cfg.Reconnect;
        TbSize.Text = _cfg.Size;
        TbBitrate.Text = _cfg.Bitrate;
        TbFps.Text = _cfg.Fps;
        CbCodec.SelectedIndex = _cfg.Codec == 1 ? 1 : 0;
        TbPull.Text = _cfg.PullPath;

        // подсветка пресета, если значения совпадают с одним из них
        TbSize.TextChanged += (_, _) => SyncPresetSelection();
        TbBitrate.TextChanged += (_, _) => SyncPresetSelection();
        TbFps.TextChanged += (_, _) => SyncPresetSelection();
        SyncPresetSelection();

        UpdateDeviceCard();
        NavShow.IsChecked = true;

        Closing += (_, _) =>
        {
            SaveSettings();
            KillMirror();
        };
        Loaded += async (_, _) =>
        {
            if (!Tools.Ok)
            {
                MessageBox.Show(
                    "Не найдены adb и scrcpy. В готовом PhoneCast.exe они уже вшиты, а если ты запускаешь исходники, " +
                    "положи их в папку bin рядом с программой.",
                    "PhoneCast", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await RefreshDevicesAsync();

            // запомненный телефон не в сети: пробуем подключиться к нему сами
            if (_cfg.AutoConnect && !string.IsNullOrWhiteSpace(_cfg.Ip) && !IsSavedOnline())
            {
                await ReconnectSavedAsync();
                await RefreshDevicesAsync();
            }
        };
    }

    // ---------- навигация и журнал ----------
    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageConnect == null || PageShow == null || PageFiles == null || PageLog == null) return;
        PageConnect.Visibility = NavConnect.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageShow.Visibility = NavShow.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageFiles.Visibility = NavFiles.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageLog.Visibility = NavLog.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void Log(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Dispatcher.Invoke(() =>
        {
            TbLog.AppendText(text.TrimEnd() + Environment.NewLine);
            TbLog.ScrollToEnd();
            var last = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim();
            if (!string.IsNullOrEmpty(last)) TxtLast.Text = last;
        });
    }

    void BtnClearLog_Click(object sender, RoutedEventArgs e)
    {
        TbLog.Clear();
        TxtLast.Text = "";
    }

    enum Mood { Idle, Running, Warning }

    void SetStatus(string title, Mood mood = Mood.Idle)
    {
        Dispatcher.Invoke(() =>
        {
            TxtStatusTitle.Text = title;
            DotStatus.Fill = (Brush)FindResource(mood switch
            {
                Mood.Running => "GreenBrush",
                Mood.Warning => "AmberBrush",
                _ => "MutedBrush"
            });
        });
    }

    static string SerialOf(string item) =>
        item.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    static bool IsWifiSerial(string serial) => serial.Contains(':') || serial.StartsWith("adb-");

    string? Serial()
    {
        if (CbDevice.SelectedItem is not string s || string.IsNullOrWhiteSpace(s))
        {
            MessageBox.Show("Сначала подключи устройство и выбери его в списке.", "PhoneCast");
            return null;
        }
        return SerialOf(s);
    }

    static Task<(int Code, string Output)> Adb(params string[] args) =>
        Proc.RunAsync(Tools.Adb!, args, 60000);

    static Task<(int Code, string Output)> Adb(int timeoutMs, params string[] args) =>
        Proc.RunAsync(Tools.Adb!, args, timeoutMs);

    bool NeedTools()
    {
        if (Tools.Ok) return false;
        MessageBox.Show("Не найдены adb и scrcpy.", "PhoneCast");
        return true;
    }

    static bool IsConnectedReply(string text) =>
        text.Contains("connected", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("cannot", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("failed", StringComparison.OrdinalIgnoreCase);

    // ---------- запомненное устройство ----------
    bool IsSavedOnline()
    {
        if (string.IsNullOrEmpty(_cfg.DeviceSerial)) return false;
        return CbDevice.Items.OfType<string>().Any(i => SerialOf(i) == _cfg.DeviceSerial);
    }

    void UpdateDeviceCard()
    {
        var sel = CbDevice.SelectedItem as string;
        if (sel != null)
        {
            var serial = SerialOf(sel);
            var fallback = sel.Length > serial.Length ? sel.Substring(serial.Length).Trim() : "";
            DotDevice.Fill = (Brush)FindResource("GreenBrush");
            TxtDevState.Foreground = (Brush)FindResource("GreenBrush");
            TxtDevState.Text = IsWifiSerial(serial) ? "Подключено по Wi-Fi" : "Подключено по USB";
            TxtDevName.Text = !string.IsNullOrWhiteSpace(_cfg.DeviceName) && _cfg.DeviceSerial == serial
                ? _cfg.DeviceName
                : (fallback.Length > 0 ? fallback : serial);
            TxtDevAddr.Text = serial;
            BtnReconnect.Visibility = Visibility.Collapsed;
        }
        else if (!string.IsNullOrEmpty(_cfg.DeviceSerial))
        {
            DotDevice.Fill = (Brush)FindResource("MutedBrush");
            TxtDevState.Foreground = (Brush)FindResource("MutedBrush");
            TxtDevState.Text = "Не в сети";
            TxtDevName.Text = string.IsNullOrWhiteSpace(_cfg.DeviceName) ? "Запомненный телефон" : _cfg.DeviceName;
            TxtDevAddr.Text = string.IsNullOrWhiteSpace(_cfg.Ip) ? _cfg.DeviceSerial : _cfg.Ip;
            BtnReconnect.Visibility = IsWifiSerial(_cfg.DeviceSerial) || !string.IsNullOrWhiteSpace(_cfg.Ip)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        else
        {
            DotDevice.Fill = (Brush)FindResource("MutedBrush");
            TxtDevState.Foreground = (Brush)FindResource("MutedBrush");
            TxtDevState.Text = "Нет устройства";
            TxtDevName.Text = "Телефон не выбран";
            TxtDevAddr.Text = "Подключи его на вкладке «Подключение»";
            BtnReconnect.Visibility = Visibility.Collapsed;
        }
    }

    async void CbDevice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // пустой выбор (список обновляется) не должен стирать запомненный телефон
        if (CbDevice.SelectedItem is not string item) return;

        var serial = SerialOf(item);
        var model = item.Length > serial.Length ? item.Substring(serial.Length).Trim() : "";
        var changed = _cfg.DeviceSerial != serial;
        _cfg.DeviceSerial = serial;
        if (changed || string.IsNullOrWhiteSpace(_cfg.DeviceName)) _cfg.DeviceName = model;
        if (Regex.IsMatch(serial, @"^\d+\.\d+\.\d+\.\d+:\d+$"))
        {
            _cfg.Ip = serial;
            TbIp.Text = serial;
        }
        _cfg.Save();
        UpdateDeviceCard();

        if (Tools.Ok) await ResolveNameAsync(serial);
    }

    /// <summary>Узнаёт красивое название телефона (например, OnePlus Ace 2V) и запоминает его.</summary>
    async Task ResolveNameAsync(string serial)
    {
        var name = "";
        foreach (var prop in new[] { "ro.product.marketname", "ro.product.model" })
        {
            var (_, o) = await Adb(8000, "-s", serial, "shell", "getprop", prop);
            var v = o.Trim();
            if (v.Length > 0 && !v.Contains("error", StringComparison.OrdinalIgnoreCase)
                && !v.Contains("device", StringComparison.OrdinalIgnoreCase) && v.Length < 60)
            {
                name = v;
                break;
            }
        }
        if (name.Length == 0 || _cfg.DeviceSerial != serial || _cfg.DeviceName == name) return;
        _cfg.DeviceName = name;
        _cfg.Save();
        UpdateDeviceCard();
    }

    /// <summary>Подключается к последнему запомненному Wi-Fi адресу; если порт сменился, ищет телефон по mDNS.</summary>
    async Task<bool> ReconnectSavedAsync()
    {
        var addr = _cfg.Ip;
        if (string.IsNullOrWhiteSpace(addr) || !Tools.Ok) return false;

        Log($"Подключаюсь к запомненному телефону {addr}…");
        var (_, o) = await Adb(8000, "connect", addr);
        if (IsConnectedReply(o))
        {
            Log(o);
            return true;
        }

        // порт отладки по Wi-Fi меняется: ищем телефон в сети по его IP
        var host = addr.Split(':')[0];
        var (_, m) = await Adb(10000, "mdns", "services");
        foreach (var line in m.Split('\n'))
        {
            if (!line.Contains("_adb-tls-connect") || !line.Contains(host)) continue;
            var match = Regex.Match(line, @"(\d+\.\d+\.\d+\.\d+):(\d+)");
            if (!match.Success) continue;
            var (_, co) = await Adb(10000, "connect", match.Value);
            Log(co);
            if (IsConnectedReply(co))
            {
                _cfg.Ip = match.Value;
                _cfg.Save();
                Dispatcher.Invoke(() => TbIp.Text = match.Value);
                return true;
            }
        }

        Log("Запомненный телефон не отвечает. Проверь, что он в той же Wi-Fi сети, включена «Отладка по Wi-Fi» и выключен VPN.");
        return false;
    }

    async void BtnReconnect_Click(object sender, RoutedEventArgs e)
    {
        if (NeedTools()) return;
        BtnReconnect.IsEnabled = false;
        try
        {
            await ReconnectSavedAsync();
            await RefreshDevicesAsync();
        }
        finally
        {
            BtnReconnect.IsEnabled = true;
        }
    }

    void BtnChangeDevice_Click(object sender, RoutedEventArgs e) => NavConnect.IsChecked = true;

    // ---------- подключение ----------
    async Task RefreshDevicesAsync(string? prefer = null)
    {
        if (!Tools.Ok) return;
        var (_, output) = await Adb("devices", "-l");
        var devices = new List<string>();
        foreach (var line in output.Split('\n').Skip(1))
        {
            var parts = line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (parts[1] == "device")
            {
                var model = parts.FirstOrDefault(p => p.StartsWith("model:"))?.Substring(6) ?? "";
                devices.Add($"{parts[0]}  {model}".Trim());
            }
            else if (parts[1] == "unauthorized")
            {
                Log($"{parts[0]}: подтверди «Разрешить отладку» на телефоне.");
            }
        }

        var previous = CbDevice.SelectedItem as string;
        string? pick = null;
        if (prefer != null) pick = devices.FirstOrDefault(d => SerialOf(d) == prefer);
        pick ??= previous != null && devices.Contains(previous) ? previous : null;
        pick ??= devices.FirstOrDefault(d => SerialOf(d) == _cfg.DeviceSerial);
        pick ??= devices.FirstOrDefault();

        CbDevice.ItemsSource = devices;
        CbDevice.SelectedItem = pick;
        UpdateDeviceCard();
        Log($"Найдено устройств: {devices.Count}");
    }

    async void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (NeedTools()) return;
        await RefreshDevicesAsync();
    }

    async void BtnConnect_Click(object sender, RoutedEventArgs e)
    {
        if (NeedTools()) return;
        var addr = TbIp.Text.Trim();
        if (addr.Length == 0)
        {
            MessageBox.Show("Введи IP:порт, например 192.168.1.50:37215.", "PhoneCast");
            return;
        }
        if (!addr.Contains(':')) addr += ":5555";

        var (_, output) = await Adb(20000, "connect", addr);
        Log(output);
        if (IsConnectedReply(output))
        {
            _cfg.Ip = addr;
            _cfg.Save();
        }
        await RefreshDevicesAsync(addr);
    }

    async void BtnPair_Click(object sender, RoutedEventArgs e)
    {
        if (NeedTools()) return;
        var addr = TbPairIp.Text.Trim();
        var code = TbCode.Text.Trim();
        if (addr.Length == 0 || code.Length == 0)
        {
            MessageBox.Show(
                "На телефоне: Отладка по Wi-Fi → «Подключить устройство с помощью кода сопряжения». Впиши показанные IP:порт и код.",
                "PhoneCast");
            return;
        }
        var (_, output) = await Adb(30000, "pair", addr, code);
        Log(output);
        Log("После сопряжения впиши основной IP:порт с экрана «Отладка по Wi-Fi» и нажми «Подключиться».");
    }

    async void BtnUsb_Click(object sender, RoutedEventArgs e)
    {
        if (NeedTools()) return;
        var (_, output) = await Adb("devices");
        var usb = output.Split('\n').Skip(1)
            .Select(l => l.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length >= 2 && p[1] == "device" && !p[0].Contains(':') && !p[0].StartsWith("adb-"))
            .Select(p => p[0])
            .ToList();
        if (usb.Count == 0)
        {
            Log("USB-устройство не найдено. Подключи кабель и разреши отладку на телефоне.");
            return;
        }
        var s = usb[0];

        var (_, route) = await Adb("-s", s, "shell", "ip", "route");
        var lines = route.Split('\n');
        var src = new Regex(@"src (\d+\.\d+\.\d+\.\d+)");
        var m = lines.Where(l => l.Contains("wlan")).Select(l => src.Match(l)).FirstOrDefault(x => x.Success)
                ?? lines.Select(l => src.Match(l)).FirstOrDefault(x => x.Success);
        if (m == null)
        {
            Log("Не удалось определить IP телефона. Подключи его к Wi-Fi.");
            return;
        }
        var ip = m.Groups[1].Value;
        Log($"IP телефона: {ip}. Включаю режим TCP/IP…");
        var (_, o1) = await Adb("-s", s, "tcpip", "5555");
        Log(o1);
        await Task.Delay(2000);
        var (_, o2) = await Adb(20000, "connect", $"{ip}:5555");
        Log(o2);
        TbIp.Text = $"{ip}:5555";
        _cfg.Ip = TbIp.Text;
        _cfg.Save();
        Log("Готово, USB-кабель можно отключить.");
        await RefreshDevicesAsync($"{ip}:5555");
    }

    async void BtnDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (NeedTools()) return;
        var (_, output) = await Adb("disconnect");
        Log(string.IsNullOrWhiteSpace(output) ? "Отключено. Телефон остаётся запомненным." : output);
        await RefreshDevicesAsync();
    }

    // ---------- QR ----------
    static string RandomString(int n)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        var sb = new StringBuilder();
        for (var i = 0; i < n; i++) sb.Append(alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]);
        return sb.ToString();
    }

    static BitmapImage MakeQr(string payload)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(10);
        var bmp = new BitmapImage();
        using var ms = new MemoryStream(png);
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    static string? FindMdns(string output, string name, string service)
    {
        foreach (var line in output.Split('\n'))
        {
            if (!line.Contains(service) || !line.Contains(name)) continue;
            var m = Regex.Match(line, @"(\d+\.\d+\.\d+\.\d+):(\d+)");
            if (m.Success) return m.Value;
        }
        return null;
    }

    async void BtnQr_Click(object sender, RoutedEventArgs e)
    {
        if (NeedTools()) return;
        BtnQr.IsEnabled = false;
        try
        {
            var name = "PC-" + RandomString(8);
            var pwd = RandomString(12);
            var payload = $"WIFI:T:ADB;S:{name};P:{pwd};;";

            var win = new Window
            {
                Title = "Подключение по QR",
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                Background = (Brush)FindResource("BgBrush"),
                Foreground = (Brush)FindResource("TextBrush"),
                FontFamily = new FontFamily("Segoe UI")
            };
            var panel = new StackPanel { Margin = new Thickness(24) };
            panel.Children.Add(new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = new Image { Source = MakeQr(payload), Width = 320, Height = 320 }
            });
            panel.Children.Add(new TextBlock
            {
                Text = "На телефоне: Настройки → Для разработчиков → Отладка по Wi-Fi → «Подключить устройство с помощью QR-кода» и наведи камеру сюда.",
                Width = 330,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Foreground = (Brush)FindResource("MutedBrush"),
                Margin = new Thickness(0, 14, 0, 0)
            });

            win.Content = panel;

            var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var closedByUser = true;
            win.Closed += (_, _) =>
            {
                if (closedByUser) cts.Cancel();
            };
            win.Show();

            Log("QR: жду, пока телефон отсканирует код (до 2 минут)…");
            await Adb(20000, "start-server");

            string? addr = null;
            while (!cts.IsCancellationRequested)
            {
                var (_, o) = await Adb(10000, "mdns", "services");
                addr = FindMdns(o, name, "_adb-tls-pairing");
                if (addr != null) break;
                try { await Task.Delay(1500, cts.Token); }
                catch (OperationCanceledException) { break; }
            }

            if (addr == null)
            {
                if (!cts.IsCancellationRequested || closedByUser && win.IsVisible)
                {
                    Log("QR: телефон не найден. Проверь, что он в той же сети и выключен VPN, или используй сопряжение по коду.");
                }
                closedByUser = false;
                if (win.IsVisible) win.Close();
                return;
            }

            Log($"QR: телефон найден ({addr}), сопряжение…");
            var (_, pairOut) = await Adb(30000, "pair", addr, pwd);
            Log(pairOut);
            closedByUser = false;
            if (win.IsVisible) win.Close();
            if (!pairOut.Contains("success", StringComparison.OrdinalIgnoreCase)) return;

            var ip = addr.Split(':')[0];
            Log("Сопряжено. Подключаюсь…");
            string? connectedAddr = null;
            for (var i = 0; i < 15 && connectedAddr == null; i++)
            {
                var (_, o) = await Adb(10000, "mdns", "services");
                foreach (var line in o.Split('\n'))
                {
                    if (!line.Contains("_adb-tls-connect") || !line.Contains(ip)) continue;
                    var m = Regex.Match(line, @"(\d+\.\d+\.\d+\.\d+):(\d+)");
                    if (!m.Success) continue;
                    var (_, co) = await Adb(20000, "connect", m.Value);
                    Log(co);
                    if (IsConnectedReply(co))
                    {
                        connectedAddr = m.Value;
                        TbIp.Text = m.Value;
                        _cfg.Ip = m.Value;
                        _cfg.Save();
                    }
                    break;
                }
                if (connectedAddr == null) await Task.Delay(1000);
            }
            if (connectedAddr == null)
            {
                Log("Сопряжение прошло, но автоподключение не сработало. Впиши IP:порт с экрана «Отладка по Wi-Fi» и нажми «Подключиться».");
            }
            await RefreshDevicesAsync(connectedAddr);
        }
        finally
        {
            BtnQr.IsEnabled = true;
        }
    }

    // ---------- показ экрана ----------
    void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag }) return;
        var p = tag.Split('|');
        if (p.Length != 3) return;
        TbSize.Text = p[0];
        TbBitrate.Text = p[1];
        TbFps.Text = p[2];
        Log($"Пресет: размер {p[0]}, битрейт {p[1]} Мбит/с, {p[2]} кадров/с.");
    }

    void SyncPresetSelection()
    {
        var key = $"{TbSize.Text.Trim()}|{TbBitrate.Text.Trim()}|{TbFps.Text.Trim()}";
        foreach (var rb in new[] { PresetStable, PresetBalance, PresetQuality, PresetHz })
            rb.IsChecked = (string?)rb.Tag == key;
    }

    void SaveSettings()
    {
        _cfg.Ip = TbIp.Text.Trim();
        _cfg.AutoConnect = ChkAutoConnect.IsChecked == true;
        _cfg.Audio = ChkAudio.IsChecked == true;
        _cfg.Control = ChkControl.IsChecked == true;
        _cfg.Awake = ChkAwake.IsChecked == true;
        _cfg.ScreenOff = ChkScreenOff.IsChecked == true;
        _cfg.OnTop = ChkOnTop.IsChecked == true;
        _cfg.Reconnect = ChkReconnect.IsChecked == true;
        _cfg.Size = TbSize.Text.Trim();
        _cfg.Bitrate = TbBitrate.Text.Trim();
        _cfg.Fps = TbFps.Text.Trim();
        _cfg.Codec = CbCodec.SelectedIndex;
        _cfg.PullPath = TbPull.Text.Trim();
        _cfg.Save();
    }

    List<string> BuildScrcpyArgs(string serial)
    {
        var args = new List<string> { "-s", serial, "--window-title", MirrorTitle };

        if (int.TryParse(TbSize.Text.Trim(), out var size) && size > 0)
        {
            args.Add("--max-size");
            args.Add(size.ToString());
        }
        if (int.TryParse(TbFps.Text.Trim(), out var fps) && fps > 0)
        {
            args.Add("--max-fps");
            args.Add(fps.ToString());
        }
        if (int.TryParse(TbBitrate.Text.Trim(), out var br) && br > 0)
        {
            args.Add("--video-bit-rate");
            args.Add(br + "M");
        }
        args.Add("--video-codec=" + (CbCodec.SelectedIndex == 1 ? "h265" : "h264"));

        if (ChkAudio.IsChecked != true) args.Add("--no-audio");
        if (ChkControl.IsChecked != true) args.Add("--no-control");
        if (ChkAwake.IsChecked == true && ChkControl.IsChecked == true) args.Add("--stay-awake");
        if (ChkScreenOff.IsChecked == true) args.Add("--turn-screen-off");
        if (ChkOnTop.IsChecked == true) args.Add("--always-on-top");
        return args;
    }

    void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (NeedTools()) return;
        if (_proc is { HasExited: false })
        {
            MessageBox.Show("Показ уже запущен.", "PhoneCast");
            return;
        }
        var serial = Serial();
        if (serial == null) return;
        _reconnectTries = 0;
        SaveSettings();
        StartMirror(serial);
    }

    void StartMirror(string serial)
    {
        var args = BuildScrcpyArgs(serial);
        Log("Запуск scrcpy: " + string.Join(' ', args));
        _userStopped = false;
        _startedAt = DateTime.Now;

        _proc = Proc.Start(Tools.Scrcpy!, args, Log, code => OnMirrorExit(code, serial));
        if (_proc == null)
        {
            SetStatus("Не удалось запустить", Mood.Warning);
            return;
        }
        BtnStart.IsEnabled = false;
        BtnStop.IsEnabled = true;
        SetStatus("Показ идёт", Mood.Running);
    }

    void OnMirrorExit(int code, string serial)
    {
        Dispatcher.InvokeAsync(async () =>
        {
            BtnStart.IsEnabled = true;
            BtnStop.IsEnabled = false;
            _proc = null;

            if (_userStopped)
            {
                Log("Показ остановлен.");
                SetStatus("Готово к показу");
                return;
            }

            // если показ шёл долго, считаем, что прошлые обрывы уже не важны
            if ((DateTime.Now - _startedAt).TotalSeconds > 20) _reconnectTries = 0;

            if (code == 0)
            {
                Log("Окно показа закрыто.");
                SetStatus("Готово к показу");
                return;
            }

            Log($"Показ прервался (код {code}).");
            var canReconnect = ChkReconnect.IsChecked == true && IsWifiSerial(serial) && _reconnectTries < 5;
            if (!canReconnect)
            {
                SetStatus("Показ прервался", Mood.Warning);
                return;
            }

            _reconnectTries++;
            SetStatus($"Переподключение {_reconnectTries} из 5", Mood.Warning);
            Log($"Автопереподключение, попытка {_reconnectTries} из 5…");
            await Task.Delay(2000);
            if (serial.Contains(':'))
            {
                var (_, o) = await Adb(20000, "connect", serial);
                Log(o);
            }
            if (_userStopped) return;
            StartMirror(serial);
        });
    }

    void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _userStopped = true;
        KillMirror();
    }

    void KillMirror()
    {
        var p = _proc;
        if (p == null) return;
        try
        {
            if (p.HasExited) return;
            if (!p.CloseMainWindow()) p.Kill(true);
            else if (!p.WaitForExit(1500)) p.Kill(true);
        }
        catch
        {
            // процесс уже завершён
        }
    }

    // ---------- файлы ----------
    async void BtnPush_Click(object sender, RoutedEventArgs e)
    {
        if (NeedTools()) return;
        var s = Serial();
        if (s == null) return;

        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Что отправить на телефон?", Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;

        await Adb("-s", s, "shell", "mkdir", "-p", PhoneDir);
        foreach (var f in dlg.FileNames)
        {
            Log($"Отправка: {System.IO.Path.GetFileName(f)}…");
            var (_, o) = await Adb(3600000, "-s", s, "push", f, PhoneDir + "/");
            Log(o.Split('\n').LastOrDefault() ?? "");
        }
        Log($"Готово. Файлы в {PhoneDir}");
    }

    async void BtnList_Click(object sender, RoutedEventArgs e)
    {
        if (NeedTools()) return;
        var s = Serial();
        if (s == null) return;
        var path = TbPull.Text.Trim();
        if (path.Length == 0) path = "/sdcard";
        var (_, o) = await Adb("-s", s, "shell", "ls", "-la", $"'{path}'");
        Log(o);
        NavLog.IsChecked = true;
    }

    async void BtnPull_Click(object sender, RoutedEventArgs e)
    {
        if (NeedTools()) return;
        var s = Serial();
        if (s == null) return;
        var path = TbPull.Text.Trim();
        if (path.Length == 0) return;

        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Куда сохранить на ПК?" };
        if (dlg.ShowDialog(this) != true) return;

        _cfg.PullPath = path;
        _cfg.Save();
        Log($"Скачивание {path}…");
        var (_, o) = await Adb(3600000, "-s", s, "pull", path, dlg.FolderName);
        Log(o.Split('\n').LastOrDefault() ?? "");
    }
}
