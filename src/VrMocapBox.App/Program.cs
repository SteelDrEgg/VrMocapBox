using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;

namespace VrMocapBox.App;

public static class Program
{
    /// <summary>Set by <c>--smoke-test</c>: build the main window, run ~2 s, exit with code 0 (non-zero on any failure).</summary>
    public static bool SmokeTest { get; private set; }
    public static int SmokeExitCode { get; set; } = 1;
    /// <summary>Set by <c>--screenshots &lt;dir&gt;</c>: render the UI with fake data (headless, Skia) into PNG files and exit.</summary>
    public static string? ScreenshotDir { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // Elevated helper started by the firewall fix (UAC): change the firewall for this executable, exit with the result, no window.
        if (args is [VrMocapBox.Runtime.FirewallHelper.AllowArgument])
            return VrMocapBox.Runtime.FirewallHelper.RunAllow(VrMocapBox.Runtime.FirewallHelper.CurrentProgramPath());

        SmokeTest = args.Contains("--smoke-test");
        int si = Array.IndexOf(args, "--screenshots");
        if (si >= 0) ScreenshotDir = si + 1 < args.Length ? Path.GetFullPath(args[si + 1]) : Path.GetFullPath("screenshots");
        if (SmokeTest) System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.ConsoleTraceListener(true)); // binding errors etc. go to stderr
        try
        {
            int code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            if (SmokeTest)
            {
                Console.WriteLine(SmokeExitCode == 0 ? "SMOKE OK" : "SMOKE FAILED");
                return SmokeExitCode;
            }
            if (ScreenshotDir is not null) return SmokeExitCode;
            return code;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 2;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var b = AppBuilder.Configure<App>();
        b = ScreenshotDir is not null
            ? b.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            : b.UsePlatformDetect();
        return b
            .With(new FontManagerOptions
            {
                // Chinese UI: make sure CJK glyphs always resolve to a font that exists on Windows.
                DefaultFamilyName = "Microsoft YaHei UI",
                FontFallbacks =
                [
                    new FontFallback { FontFamily = new FontFamily("Microsoft YaHei UI") },
                    new FontFallback { FontFamily = new FontFamily("Microsoft YaHei") },
                    new FontFallback { FontFamily = new FontFamily("SimSun") },
                ],
            })
            .LogToTrace(Avalonia.Logging.LogEventLevel.Warning);
    }
}
