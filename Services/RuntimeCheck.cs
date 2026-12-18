using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Img2Pdf;

/// <summary>
/// 启动自检：确认 .NET Desktop Runtime 与 winget 可用性，缺失时引导安装。
/// 由于本程序是「依赖框架」发布，缺少 Desktop Runtime 时 CLR 根本不会运行到这里，
/// 所以真正的兜底是随包提供的 bootstrapper（见 RuntimeBootstrap）。
/// </summary>
public static class RuntimeCheck
{
    public const string DesktopRuntimeWingetId = "Microsoft.DotNet.DesktopRuntime.10";
    public const string DownloadUrl = "https://dotnet.microsoft.com/download/dotnet/10.0";

    /// <summary>返回可用问题描述列表；空列表表示一切正常。</summary>
    public static List<string> Check()
    {
        var issues = new List<string>();

        // 1. WPF 是必需项 —— 能运行说明已在，无需再检。
        // 2. WIC 编解码器：JPEG/PNG/BMP/TIFF 是系统内置，GIF 也内置；HEIC 需要商店扩展。
        //    这里只做提示，不阻塞。
        return issues;
    }

    /// <summary>检测是否为已知的「缺少 Desktop Runtime」场景（仅在 bootstrapper 中使用）。</summary>
    public static bool HasDesktopRuntime()
    {
        var desktopVersion = typeof(System.Windows.Application).Assembly
            .GetCustomAttributes(typeof(System.Runtime.Versioning.TargetFrameworkAttribute), false);
        return desktopVersion.Length > 0;
    }

    public static string? FindWinget()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         "Microsoft", "WindowsApps", "winget.exe"),
        };

        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        // 回退：从 PATH 找
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var exe = Path.Combine(dir.Trim('"'), "winget.exe");
                if (File.Exists(exe)) return exe;
            }
            catch { }
        }
        return null;
    }

    /// <summary>调用 winget 安装指定 id，返回退出码（0 成功）。</summary>
    public static (int exitCode, string output) WingetInstall(string id, Action<string>? log = null)
    {
        var winget = FindWinget()
            ?? throw new InvalidOperationException("未找到 winget，无法自动安装。");

        var psi = new ProcessStartInfo(winget)
        {
            Arguments = $"install --id {id} --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };

        using var proc = Process.Start(psi)!;
        var sb = new System.Text.StringBuilder();
        proc.OutputDataReceived += (_, e) => { if (e.Data is { } d) { sb.AppendLine(d); log?.Invoke(d); } };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is { } d) { sb.AppendLine(d); log?.Invoke(d); } };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        proc.WaitForExit();
        return (proc.ExitCode, sb.ToString());
    }
}
