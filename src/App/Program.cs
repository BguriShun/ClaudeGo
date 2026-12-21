using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace RegionSwitcher;

internal static class Program
{
    internal static string DataDirectory => AppPaths.DataDirectory;
    private static readonly string InstanceName = "ClaudeGo-" + WindowsIdentity.GetCurrent().User?.Value;

    [STAThread]
    private static void Main(string[] args)
    {
        // Format helper started by this program after a switch (see NativeLocale); no window.
        if (args.Length >= 3 && args[0] == NativeLocale.HelperArgument)
        {
            Environment.ExitCode = NativeLocale.RunHelper(args[1], args[2]);
            return;
        }
        // Claude launcher checks without any window (scripts and tests).
        if (args.Length == 2 && args[0] == "--claude-diagnose") { Environment.ExitCode = ClaudeLaunch.Diagnose(args[1], false); return; }
        if (args.Length == 2 && args[0] == "--claude-diagnose-terminal") { Environment.ExitCode = ClaudeLaunch.Diagnose(args[1], true); return; }
        try { Directory.CreateDirectory(DataDirectory); } catch { }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length >= 2 && args[0] == "--net-check")
        {
            RunReport(args[1], () =>
            {
                var rows = new List<NetResult>();
                var summary = NetCheck.RunAsync(null, r => { lock (rows) rows.Add(r); }, CancellationToken.None).GetAwaiter().GetResult();
                return new { summary.Ip, summary.Country, summary.City, summary.IanaZone, Suggested = summary.Suggested?.ToString(), Rows = rows.Where(r => r.Level != StatusTag.Level.Busy) };
            });
            return;
        }
        // Desktop shortcut "启动 Claude": launch without the main window.
        bool shortcutLaunch = args.Contains("--claude"), shortcutSettings = args.Contains("--claude-settings");
        if (shortcutLaunch || shortcutSettings)
        {
            RunLaunchOnly(shortcutSettings || (Control.ModifierKeys & Keys.Shift) != 0);
            return;
        }
        if (args.Length >= 2 && args[0] == "--diagnose")
        {
            RunReport(args[1], () => new LocaleService().ReadAsync().GetAwaiter().GetResult());
            return;
        }
        if (args.Length >= 2 && args[0] == "--self-test")
        {
            RunReport(args[1], () => new { Passed = true, Tests = BackendTests.Run() });
            return;
        }
#if INTERNAL_TESTING
        if (args.Length >= 2 && args[0] == "--layout-report")
        {
            using var diagnostic = new MainForm(false);
            diagnostic.Shown += (_, _) => diagnostic.BeginInvoke(() =>
            {
                static object Describe(Control c) => new { Type = c.GetType().Name, c.Text, c.Bounds, c.ClientSize, c.DeviceDpi, FontSize = c.Font.Size, c.PreferredSize, Children = c.Controls.Cast<Control>().Select(Describe).ToArray() };
                RunReport(args[1], () => new { diagnostic.AutoScaleDimensions, diagnostic.CurrentAutoScaleDimensions, diagnostic.AutoScaleMode, diagnostic.MinimumSize, Screen = Screen.FromControl(diagnostic).WorkingArea, Form = Describe(diagnostic) });
                Application.Exit();
            });
            Application.Run(diagnostic);
            return;
        }
        if (args.Length >= 2 && args[0] == "--roundtrip-us")
        {
            RunReport(args[1], () => RunRoundTripAsync().GetAwaiter().GetResult());
            return;
        }
        if (args.Length >= 2 && args[0] == "--apply-china")
        {
            RunReport(args[1], () => new LocaleService().ApplyAsync(Preset.China, false).GetAwaiter().GetResult());
            return;
        }
#endif
        using var singleton = new Mutex(true, @"Local\" + InstanceName, out bool first);
        if (!first)
        {
            if (!args.Contains("--tray"))
            {
                try
                {
                    using var pipe = new NamedPipeClientStream(".", InstanceName, PipeDirection.Out);
                    pipe.Connect(1500);
                    using var writer = new StreamWriter(pipe) { AutoFlush = true };
                    writer.WriteLine("SHOW");
                }
                catch { /* Startup can briefly precede the pipe server; never start a second controller. */ }
            }
            return;
        }

        Application.ThreadException += (_, e) => ShowError(e.Exception);
        var page = args.Contains("--region") ? MainForm.Page.Region : MainForm.Page.Claude;
        using var form = new MainForm(args.Contains("--tray"), page, args.Contains("--network"));
        using var cancellation = new CancellationTokenSource();
        _ = ListenAsync(form, cancellation.Token);
        Application.Run(form);
        cancellation.Cancel();
        singleton.ReleaseMutex();
    }

    /// <summary>Runs the Claude launch on its own, with dialogs but no main window, then exits.</summary>
    private static void RunLaunchOnly(bool settingsFirst)
    {
        var context = new ApplicationContext();
        void Start(object? sender, EventArgs e)
        {
            Application.Idle -= Start;
            _ = Run();
        }
        async Task Run()
        {
            try
            {
                var service = new LocaleService();
                await ClaudeLaunch.RunAsync(null, settingsFirst, s => RegionStep.MatchIpAsync(null, service, null, null), null);
            }
            catch (Exception ex) { ShowError(ex); }
            finally { context.ExitThread(); }
        }
        Application.Idle += Start;
        Application.Run(context);
    }

    private static void RunReport(string path, Func<object> action)
    {
        try
        {
            var result = action();
            File.WriteAllText(Path.GetFullPath(path), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            if (result is ApplyResult applied && !applied.Success) Environment.ExitCode = 1;
        }
        catch (Exception ex)
        {
            Environment.ExitCode = 1;
            File.WriteAllText(Path.GetFullPath(path), JsonSerializer.Serialize(new { Passed = false, Error = ex.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

#if INTERNAL_TESTING
    private static async Task<object> RunRoundTripAsync()
    {
        var service = new LocaleService();
        var before = await service.ReadAsync();
        if (!before.Matches(Preset.China, false)) throw new InvalidOperationException("Round-trip requires the current China preset.");
        ApplyResult? unitedStates = null;
        ApplyResult? restored = null;
        try { unitedStates = await service.ApplyAsync(Preset.UnitedStates, false); }
        finally { restored = await service.ApplyAsync(Preset.China, false); }
        var after = await service.ReadAsync();
        bool languagesPreserved = before.Languages.OrderBy(x => x).SequenceEqual(after.Languages.OrderBy(x => x));
        bool codePagePreserved = before.ActiveCodePage == after.ActiveCodePage && before.ConfiguredCodePage == after.ConfiguredCodePage;
        bool passed = unitedStates?.Success == true && restored?.Success == true && after.Matches(Preset.China, false) && languagesPreserved && codePagePreserved;
        if (!passed) Environment.ExitCode = 1;
        return new { Passed = passed, UnitedStates = unitedStates, Restored = restored, LanguagesPreserved = languagesPreserved, CodePagePreserved = codePagePreserved, Final = after };
    }
#endif

    private static async Task ListenAsync(MainForm form, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(InstanceName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancellation);
                using var reader = new StreamReader(pipe);
                var line = await reader.ReadLineAsync(cancellation);
                if (line == "SHOW" && form.IsHandleCreated && !form.IsDisposed)
                    form.BeginInvoke(form.ShowWindow);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (IOException) { await Task.Delay(200, cancellation).ConfigureAwait(false); }
        }
    }

    private static void ShowError(Exception ex)
    {
        try { File.AppendAllText(Path.Combine(DataDirectory, "ui-errors.log"), DateTimeOffset.Now + " " + ex + Environment.NewLine); } catch { }
        MessageBox.Show("操作未完成：" + ex.Message, MainForm.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
