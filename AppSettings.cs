using System.IO;
using System.Text.Json;

namespace PhoneCast;

public class AppSettings
{
    // Запомненное устройство
    public string Ip { get; set; } = "";            // последний Wi-Fi адрес IP:порт
    public string DeviceSerial { get; set; } = "";  // идентификатор выбранного телефона в adb
    public string DeviceName { get; set; } = "";    // название телефона для карточки
    public bool AutoConnect { get; set; } = true;   // подключаться к нему при запуске

    // Показ
    public bool Audio { get; set; } = true;
    public bool Control { get; set; } = true;
    public bool Awake { get; set; } = true;
    public bool ScreenOff { get; set; }
    public bool OnTop { get; set; }
    public bool Reconnect { get; set; } = true;
    public string Size { get; set; } = "1600";
    public string Bitrate { get; set; } = "12";
    public string Fps { get; set; } = "60";
    public int Codec { get; set; }
    public string PullPath { get; set; } = "/sdcard/DCIM/Camera";

    static string ConfigPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PhoneCast", "config.json");

    public static AppSettings Load()
    {
        try
        {
            var opt = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(ConfigPath), opt) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // не критично
        }
    }
}
