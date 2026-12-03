using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace PhoneCast;

/// <summary>Поиск adb и scrcpy: сначала вшитый в .exe архив, потом папка bin рядом, потом PATH.</summary>
public static class Tools
{
    public static string? Adb { get; private set; }
    public static string? Scrcpy { get; private set; }
    public static bool Ok => Adb != null && Scrcpy != null;

    public static void Init()
    {
        var dirs = new List<string>();
        var extracted = ExtractEmbedded();
        if (extracted != null) dirs.Add(extracted);
        dirs.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "bin"));
        dirs.Add(AppContext.BaseDirectory);

        Adb = Find("adb.exe", dirs);
        Scrcpy = Find("scrcpy.exe", dirs);
    }

    static string? Find(string exe, IEnumerable<string> dirs)
    {
        foreach (var d in dirs)
        {
            var p = System.IO.Path.Combine(d, exe);
            if (File.Exists(p)) return p;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var d in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = System.IO.Path.Combine(d.Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch
            {
                // некорректный путь в PATH
            }
        }
        return null;
    }

    static string? ExtractEmbedded()
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("scrcpy.zip");
            if (s == null) return null;

            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhoneCast", "tools");
            var marker = System.IO.Path.Combine(dir, ".version");
            var version = s.Length.ToString();

            var ready = File.Exists(marker) && File.ReadAllText(marker) == version
                        && File.Exists(System.IO.Path.Combine(dir, "scrcpy.exe"));
            if (ready) return dir;

            Directory.CreateDirectory(dir);
            ZipFile.ExtractToDirectory(s, dir, true);
            File.WriteAllText(marker, version);
            return dir;
        }
        catch
        {
            // если распаковка не удалась (например, файл занят), пробуем то, что уже лежит на диске
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhoneCast", "tools");
            return Directory.Exists(dir) ? dir : null;
        }
    }
}
