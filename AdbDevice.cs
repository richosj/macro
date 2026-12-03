using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal sealed class AdbDevice
{
    private readonly string executable;
    public readonly int Index;
    public string Serial { get; private set; }
    public string Caption { get { return "LD " + Index; } }
    public int DefaultIndex
    {
        get
        {
            int port = Port(Serial);
            return port < 5554 ? 0 : Math.Min(499, (port - 5554) / 2);
        }
    }

    public AdbDevice(string executable, int index, string serial)
    {
        if (!File.Exists(executable)) throw new FileNotFoundException("LD플레이어 폴더의 adb.exe를 선택하세요.", executable);
        if (index < 0 || Port(serial) == 0) throw new ArgumentException("목록에서 실행 중인 LD ADB 기기를 선택하세요.");
        this.executable = Path.GetFullPath(executable);
        Index = index;
        Serial = serial;
    }

    private static int Port(string serial)
    {
        if (serial == null) return 0;
        var match = Regex.Match(serial, @"\A(?:emulator-|127\.0\.0\.1:|localhost:)([0-9]{1,5})\z");
        int port;
        return match.Success && Int32.TryParse(match.Groups[1].Value, out port) && port <= 65535 ? port : 0;
    }

    public static async Task<List<string>> List(string executable, CancellationToken token)
    {
        if (!File.Exists(executable)) throw new FileNotFoundException("LD플레이어 폴더의 adb.exe를 선택하세요.", executable);
        using (var output = await Run(Path.GetFullPath(executable), "devices", token, "기기 목록"))
        {
            var serials = new List<string>();
            using (var reader = new StreamReader(output, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var fields = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length >= 2 && fields[1] == "device" && Port(fields[0]) > 0 && !serials.Contains(fields[0]))
                        serials.Add(fields[0]);
                }
            }
            // Prefer the emulator transport if adb also lists its corresponding TCP alias.
            serials.RemoveAll(serial => !serial.StartsWith("emulator-", StringComparison.Ordinal)
                && serials.Contains("emulator-" + (Port(serial) - 1)));
            return serials;
        }
    }

    public async Task<Bitmap> Capture(CancellationToken token)
    {
        using (var bytes = await Run(executable, "-s " + Serial + " exec-out screencap -p", token, Caption + " (" + Serial + ")"))
        {
            try
            {
                using (var image = new Bitmap(bytes)) return new Bitmap(image);
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException(Caption + " (" + Serial + ")에서 PNG 화면을 받지 못했습니다. ADB 연결과 Android 화면 상태를 확인하세요.");
            }
        }
    }

    public Task Tap(int x, int y, CancellationToken token)
    {
        return Input(String.Format(System.Globalization.CultureInfo.InvariantCulture, "tap {0} {1}", x, y), token);
    }

    public Task Swipe(int x, int y, int toX, int toY, int milliseconds, CancellationToken token)
    {
        return Input(String.Format(System.Globalization.CultureInfo.InvariantCulture, "swipe {0} {1} {2} {3} {4}", x, y, toX, toY, milliseconds),
            token, Math.Max(10000, milliseconds + 5000));
    }

    public Task Key(int key, CancellationToken token)
    {
        return Input("keyevent " + key.ToString(System.Globalization.CultureInfo.InvariantCulture), token);
    }

    private async Task Input(string command, CancellationToken token, int timeout = 10000)
    {
        using (await Run(executable, "-s " + Serial + " shell input " + command, token, Caption + " (" + Serial + ")", timeout)) { }
    }

    private static async Task<MemoryStream> Run(string executable, string args, CancellationToken token, string target, int timeout = 10000)
    {
        token.ThrowIfCancellationRequested();
        var settings = new ProcessStartInfo(executable, args) {
            WorkingDirectory = Path.GetDirectoryName(executable), UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using (var process = new Process { StartInfo = settings })
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            process.Start();
            limit.CancelAfter(timeout);
            using (limit.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }))
            {
                var output = new MemoryStream();
                try
                {
                    var errors = process.StandardError.ReadToEndAsync();
                    await process.StandardOutput.BaseStream.CopyToAsync(output, 81920, limit.Token).ConfigureAwait(false);
                    await Task.Run(() => process.WaitForExit(), limit.Token).ConfigureAwait(false);
                    string error = await errors.ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (limit.IsCancellationRequested)
                        throw new InvalidOperationException(target + " ADB 응답 시간이 초과됐습니다.");
                    if (process.ExitCode != 0)
                        throw new InvalidOperationException(target + " ADB 오류: " + error.Trim());
                    output.Position = 0;
                    return output;
                }
                catch (OperationCanceledException)
                {
                    output.Dispose();
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException(target + " ADB 응답 시간이 초과됐습니다.");
                }
                catch { output.Dispose(); throw; }
            }
        }
    }
}
