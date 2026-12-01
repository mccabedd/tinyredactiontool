// TRT 3.6.1 Phase 1 (development only, never in the shipped program): app-level endurance, stress and cleanup bench.
// `--v361-appbench <picture> [--cycles N] [--repeats N] [--grabs N] [--source deu] [--offline-models <root>]`
// Meant to run under a disposable Windows account (see artifacts/v361-appbench/kit). It drives TRT's own controller and
// editor in this process exactly as the program does (open a file in a tab, Translate Picture, export, close the tab;
// a screen grab delivered to the editor), measuring the process after every cycle. Translation uses a local stand-in
// (or the installed offline models when given); nothing goes on the network. Production code is not changed.
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Translation;

internal static class V361AppBench
{
    [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint flags);

    private sealed class Stand(Func<TranslationRequest, TranslationResult>? answer = null, Exception? thrown = null) : ITranslationProvider
    {
        public int Calls;
        public string Id => ProviderIds.Offline;
        public string Name => "Bench Stand-In";
        public bool UsesNetwork => false;
        public Uri? Endpoint => null;
        public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken token)
        {
            Calls++;
            if (thrown != null) throw thrown;
            return Task.FromResult(answer?.Invoke(request) ?? new TranslationResult([.. request.Blocks.Select(b => new TranslatedBlock(b.Id, b.Text, "EN " + b.Text, BlockStatus.Translated))], null, Id));
        }
        public void Dispose() { }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
    private static void Wait(Func<Task> operation, int minutes = 5)
    {
        Task? task = null; var frame = new DispatcherFrame(); var deadline = DateTime.UtcNow.AddMinutes(minutes);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => { Program.Progress("v361 appbench step (own deadline " + minutes + " min)"); if (task?.IsCompleted == true || DateTime.UtcNow >= deadline) frame.Continue = false; };
        Dispatcher.CurrentDispatcher.BeginInvoke(() => { task = operation(); }); timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
        if (task?.IsCompleted != true) throw new TimeoutException("App bench step timed out.");
        task.GetAwaiter().GetResult();
    }
    private static void Settle() { for (var i = 0; i < 5; i++) Pump(); }

    private static string Sample()
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        using var p = Process.GetCurrentProcess(); p.Refresh();
        var c = CultureInfo.InvariantCulture;
        return string.Join(",", p.PrivateMemorySize64.ToString(c), p.WorkingSet64.ToString(c), p.HandleCount.ToString(c),
            GetGuiResources(p.Handle, 0).ToString(c), GetGuiResources(p.Handle, 1).ToString(c), p.Threads.Count.ToString(c),
            GC.GetTotalMemory(false).ToString(c), p.TotalProcessorTime.TotalMilliseconds.ToString("F0", c));
    }
    private const string SampleHeader = "private_bytes,working_set,handles,gdi_objects,user_objects,threads,managed_bytes,cpu_ms";

    public static void Run(string output, string picture, int cycles, int repeats, int grabs, string source, string? offlineModels)
    {
        var c = CultureInfo.InvariantCulture;
        Directory.CreateDirectory(output);
        var log = new StreamWriter(Path.Combine(output, "appbench.log"), false, Encoding.UTF8) { AutoFlush = true };
        void Say(string s) { var line = $"{DateTime.UtcNow:O} {s}"; Console.WriteLine(line); log.WriteLine(line); Program.Progress(s); }
        Say($"user {Environment.UserName}, machine {Environment.MachineName}, os {Environment.OSVersion}, cpus {Environment.ProcessorCount}, picture {picture}");

        AppSettings.Path = Path.Combine(output, "bench-settings.json"); if (File.Exists(AppSettings.Path)) File.Delete(AppSettings.Path);
        var temp = Path.Combine(output, "bench-temp"); if (Directory.Exists(temp)) Directory.Delete(temp, true); Directory.CreateDirectory(temp);
        var exports = Path.Combine(output, "bench-exports"); Directory.CreateDirectory(exports);
        string? clipboard = null; try { if (Clipboard.ContainsText()) clipboard = Clipboard.GetText(); } catch (COMException) { }

        var controller = new CaptureController(new ManagedPolicy(), false, temp);
        controller.EditorFactory = () => new MainWindow(controller.Policy) { WindowState = WindowState.Normal, Width = 1240, Height = 800, Left = -20000, Top = 0, ShowInTaskbar = false, ConfirmKeepQuestion = (_, _, _) => true };
        controller.Ask = (_, _, _) => true;
        var errors = new List<string>(); controller.ErrorShown = (_, text) => errors.Add(text);
        // A message box would wait for a click and stall an unattended run: record it as a message and answer OK/Yes.
        ThemedMessage.Answer = (text, caption, buttons) => { errors.Add("[box] " + caption + ": " + text); return buttons == MessageBoxButton.OK ? MessageBoxResult.OK : MessageBoxResult.Yes; };
        controller.AnswerTranslationReview = _ => true;
        ITranslationProvider provider = new Stand();
        var providerLabel = "stand-in";
        if (offlineModels != null) { providerLabel = "offline"; }
        controller.TranslationProviderOverride = () => offlineModels != null ? new OfflineProvider(offlineModels) : provider;

        var pixels = BitmapFrame.Create(new Uri(Path.GetFullPath(picture)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); pixels.Freeze();
        using var soak = new StreamWriter(Path.Combine(output, "soak-cycles.csv"), false, Encoding.UTF8) { AutoFlush = true };
        soak.WriteLine("repeat,kind,cycle,provider,ok,open_ms,translate_ms,export_ms,close_ms,tabs_after,temp_files_after,errors," + SampleHeader);
        using var stress = new StreamWriter(Path.Combine(output, "stress.csv"), false, Encoding.UTF8) { AutoFlush = true };
        stress.WriteLine("case,outcome,elapsed_ms,tabs_after,errors,detail," + SampleHeader);
        int TempFiles() => Directory.Exists(temp) ? Directory.GetFiles(temp, "*", SearchOption.AllDirectories).Length : 0;

        try
        {
            controller.Start();
            controller.Settings.TranslationReviewBeforeSend = false;
            controller.Settings.Output = CaptureOutput.Editor;
            if (controller.Bar is { } bar) { bar.Left = -20000; bar.UpdateLayout(); }
            Settle();
            File.WriteAllText(Path.Combine(output, "baseline-sample.csv"), SampleHeader + "\n" + Sample() + "\n");
            Say("started; baseline sampled");

            for (var repeat = 1; repeat <= repeats; repeat++)
            {
                // Open -> Translate Picture -> export -> close, the user's everyday round trip.
                for (var cycle = 1; cycle <= cycles; cycle++)
                {
                    errors.Clear(); var w = Stopwatch.StartNew(); var ok = false;
                    Wait(() => controller.OpenPathInEditorAsync(Path.GetFullPath(picture))); Settle();
                    var openMs = w.Elapsed.TotalMilliseconds; var sourceTab = controller.Editor!;
                    w.Restart(); Wait(async () => ok = await controller.TranslateTextAsync(sourceTab, pixels, null, source, "en")); Settle();
                    var translateMs = w.Elapsed.TotalMilliseconds; var resultTab = controller.Editor!;
                    var dest = Path.Combine(exports, $"r{repeat}-c{cycle}.png");
                    w.Restart(); var exported = false; Wait(async () => exported = await resultTab.ExportToAsync(dest, null)); Settle();
                    var exportMs = w.Elapsed.TotalMilliseconds;
                    w.Restart(); foreach (var t in controller.Tabs.ToList()) controller.CloseTab(t); Settle();
                    var closeMs = w.Elapsed.TotalMilliseconds;
                    if (File.Exists(dest)) File.Delete(dest);
                    soak.WriteLine(string.Join(",", repeat, "translate", cycle, providerLabel, ok && exported && resultTab != sourceTab ? "yes" : "no",
                        openMs.ToString("F1", c), translateMs.ToString("F1", c), exportMs.ToString("F1", c), closeMs.ToString("F1", c),
                        controller.Tabs.Count, TempFiles(), errors.Count, Sample()));
                    Say($"repeat {repeat} translate cycle {cycle}: ok {ok}, exported {exported}, tabs {controller.Tabs.Count}");
                }
                // A real screen grab delivered to the editor (the picture stays in this account; the export is deleted).
                for (var cycle = 1; cycle <= grabs; cycle++)
                {
                    errors.Clear(); var w = Stopwatch.StartNew();
                    BitmapSource grabbed;
                    using (var bitmap = ScreenCapture.Grab(new System.Drawing.Rectangle(0, 0, 800, 600), false)) grabbed = ScreenCapture.ToBitmapSource(bitmap);
                    Wait(() => controller.DeliverAsync(grabbed)); Settle();
                    var openMs = w.Elapsed.TotalMilliseconds; var tab = controller.Editor;
                    var dest = Path.Combine(exports, $"grab-r{repeat}-c{cycle}.png");
                    w.Restart(); var exported = false; if (tab != null) Wait(async () => exported = await tab.ExportToAsync(dest, null)); Settle();
                    var exportMs = w.Elapsed.TotalMilliseconds;
                    w.Restart(); foreach (var t in controller.Tabs.ToList()) controller.CloseTab(t); Settle();
                    var closeMs = w.Elapsed.TotalMilliseconds;
                    if (File.Exists(dest)) File.Delete(dest);
                    soak.WriteLine(string.Join(",", repeat, "grab", cycle, "none", tab != null && exported ? "yes" : "no",
                        openMs.ToString("F1", c), "", exportMs.ToString("F1", c), closeMs.ToString("F1", c), controller.Tabs.Count, TempFiles(), errors.Count, Sample()));
                    Say($"repeat {repeat} grab cycle {cycle}: exported {exported}, tabs {controller.Tabs.Count}");
                }
            }

            // ---- Stress ----
            void Case(string name, Func<string> body)
            {
                errors.Clear(); var w = Stopwatch.StartNew(); string outcome, detail = "";
                try { outcome = body(); }
                catch (Exception ex) { outcome = "exception"; detail = ex.GetType().Name + ": " + ex.Message; }
                Settle(); var ms = w.Elapsed.TotalMilliseconds;
                var row = string.Join(",", name, outcome, ms.ToString("F1", c), controller.Tabs.Count, errors.Count,
                    '"' + (detail + (errors.Count > 0 ? " | " + errors[0] : "")).Replace("\"", "'").Replace("\n", " ") + '"', Sample());
                foreach (var t in controller.Tabs.ToList()) controller.CloseTab(t); Settle();
                stress.WriteLine(row); Say($"stress {name}: {outcome}");
            }
            Case("many-tabs-20", () =>
            {
                for (var i = 0; i < 20; i++) { Wait(() => controller.OpenPathInEditorAsync(Path.GetFullPath(picture))); Settle(); }
                return controller.Tabs.Count == 20 ? "20 tabs open" : $"{controller.Tabs.Count} tabs open";
            });
            var large = Path.Combine(output, "large-7680x4320.png");
            if (!File.Exists(large)) WriteTiled(pixels, large, 7680, 4320);
            Case("large-picture-open-export", () =>
            {
                Wait(() => controller.OpenPathInEditorAsync(large)); Settle();
                var dest = Path.Combine(exports, "large.png"); var exported = false;
                Wait(async () => exported = await controller.Editor!.ExportToAsync(dest, null)); Settle();
                var size = File.Exists(dest) ? new FileInfo(dest).Length : 0; if (File.Exists(dest)) File.Delete(dest);
                return exported ? $"exported {size} bytes" : "not exported";
            });
            var screen4k = Path.Combine(output, "large-3840x2160.png");
            if (!File.Exists(screen4k)) WriteTiled(pixels, screen4k, 3840, 2160);
            Case("large-picture-translate-3840x2160", () =>
            {
                var big = BitmapFrame.Create(new Uri(screen4k), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); big.Freeze();
                Wait(() => controller.OpenPathInEditorAsync(screen4k)); Settle();
                var ok = false; Wait(async () => ok = await controller.TranslateTextAsync(controller.Editor!, big, null, source, "en"), 10);
                return ok ? $"translated; tabs {controller.Tabs.Count}" : "not translated";
            });
            ITranslationProvider? swap = null;
            controller.TranslationProviderOverride = () => swap ?? provider;
            void WithProvider(ITranslationProvider p) => swap = p;
            string TranslateOnce()
            {
                Wait(() => controller.OpenPathInEditorAsync(Path.GetFullPath(picture))); Settle();
                var before = controller.Tabs.Count; var ok = false;
                Wait(async () => ok = await controller.TranslateTextAsync(controller.Editor!, pixels, null, source, "en"));
                return (ok ? "translated" : "refused") + $"; new tabs {controller.Tabs.Count - before}";
            }
            WithProvider(new Stand(thrown: new OperationCanceledException()));
            Case("cancel-during-translation (provider cancels)", TranslateOnce);
            WithProvider(new OfflineProvider(Path.Combine(output, "no-models-here")));
            Case("missing-offline-model", TranslateOnce);
            WithProvider(new Stand(r => new TranslationResult([.. r.Blocks.Select(b => new TranslatedBlock("x" + b.Id, b.Text, "EN", BlockStatus.Translated))], null, ProviderIds.Offline)));
            Case("invalid-response-wrong-ids", TranslateOnce);
            WithProvider(new Stand(r => new TranslationResult([], null, ProviderIds.Offline)));
            Case("invalid-response-empty", TranslateOnce);
            WithProvider(new Stand(thrown: new InvalidDataException("malformed reply")));
            Case("provider-throws", TranslateOnce);
            swap = null;
            Case("blocked-policy", () =>
            {
                using var strict = new CaptureController(new ManagedPolicy(DisableTranslation: true), false, Path.Combine(output, "bench-temp-policy"));
                strict.EditorFactory = controller.EditorFactory; strict.Ask = (_, _, _) => true;
                var strictErrors = new List<string>(); strict.ErrorShown = (_, t) => strictErrors.Add(t);
                var called = new Stand(); strict.TranslationProviderOverride = () => called;
                var host = controller.EditorFactory!(); var ok = false;
                Wait(async () => ok = await strict.TranslateTextAsync(host, pixels, null, source, "en"));
                host.Close();
                return $"{(ok ? "translated" : "refused")}; provider calls {called.Calls}; messages {strictErrors.Count}";
            });

            // ---- Cleanup: everything closed, the controller disposed, what is left behind ----
            foreach (var t in controller.Tabs.ToList()) controller.CloseTab(t); Settle();
            var beforeDispose = Sample(); var tempBefore = TempFiles();
            controller.Dispose(); Settle();
            var afterDispose = Sample();
            var leftover = Directory.Exists(temp) ? Directory.GetFiles(temp, "*", SearchOption.AllDirectories) : [];
            File.WriteAllText(Path.Combine(output, "cleanup.csv"),
                "point," + SampleHeader + ",temp_files\n" + "all-tabs-closed," + beforeDispose + "," + tempBefore + "\n" + "controller-disposed," + afterDispose + "," + leftover.Length + "\n");
            File.WriteAllLines(Path.Combine(output, "cleanup-leftover-files.txt"), leftover.Select(f => Path.GetRelativePath(temp, f)));
            Say($"cleanup: temp files before dispose {tempBefore}, after {leftover.Length}");
        }
        finally
        {
            try { if (clipboard != null) Clipboard.SetText(clipboard); } catch (COMException) { }
            log.Dispose();
        }
    }

    /// <summary>A big test picture: the fixture tiled to the size asked for (no other content).</summary>
    private static void WriteTiled(BitmapSource tile, string path, int width, int height)
    {
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
            for (var y = 0; y < height; y += tile.PixelHeight)
                for (var x = 0; x < width; x += tile.PixelWidth)
                    dc.DrawImage(tile, new Rect(x, y, tile.PixelWidth, tile.PixelHeight));
        var bmp = new RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render(visual);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path); enc.Save(f);
    }
}
