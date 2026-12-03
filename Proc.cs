using System.Diagnostics;
using System.Text;

namespace PhoneCast;

/// <summary>Запуск внешних программ (adb, scrcpy) без чёрных окон.</summary>
public static class Proc
{
    static ProcessStartInfo Psi(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (Tools.Adb != null) psi.Environment["ADB"] = Tools.Adb;
        return psi;
    }

    /// <summary>Запускает программу и ждёт завершения. Возвращает код и весь вывод.</summary>
    public static async Task<(int Code, string Output)> RunAsync(string exe, IEnumerable<string> args, int timeoutMs = 60000)
    {
        try
        {
            using var p = new Process { StartInfo = Psi(exe, args) };
            var sb = new StringBuilder();
            var gate = new object();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (gate) sb.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (gate) sb.AppendLine(e.Data); };

            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return (1, "Превышено время ожидания");
            }

            p.WaitForExit(); // дочитать вывод
            string text;
            lock (gate) text = sb.ToString().Trim();
            return (p.ExitCode, text);
        }
        catch (Exception ex)
        {
            return (1, ex.Message);
        }
    }

    /// <summary>Запускает долгий процесс (scrcpy) и сообщает о каждой строке вывода и о завершении.</summary>
    public static Process? Start(string exe, IEnumerable<string> args, Action<string> onLine, Action<int> onExit)
    {
        try
        {
            var p = new Process { StartInfo = Psi(exe, args), EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
            p.Exited += (_, _) =>
            {
                var code = 0;
                try { code = p.ExitCode; } catch { }
                onExit(code);
            };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return p;
        }
        catch (Exception ex)
        {
            onLine("Не удалось запустить: " + ex.Message);
            return null;
        }
    }
}
