// TRT 3.6.4 (DEF-16): annotations drawn away from the UI thread (Copy, export and translation render on worker
// threads) are drawn on a short-lived STA thread. Drawing gave that thread a WPF Dispatcher that was never shut
// down, so 11 kernel handles stayed with the process each time, and no garbage collection gave them back. These
// checks hold the raster to no kept handles, and show the measurement still sees a thread left without its
// Dispatcher shut down.
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop;

internal static class Release364Checks
{
    // Kernel handles still held once the garbage collector has run. A thread that has ended keeps about 3 handles
    // until its Thread object is collected, which in a busy process with a large heap can be many rasters later;
    // a full collection here (measurement only, nothing in the product) separates that from handles that are kept.
    private static int Handles()
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        V363CaptureLifetime.Settle();
        using var p = Process.GetCurrentProcess(); p.Refresh(); return p.HandleCount;
    }

    // Growth in kept kernel handles over 'times' runs of 'work' after warm-up runs, each followed by the message loop.
    private static int Growth(int times, Action work, int warmUp = 3)
    {
        for (var i = 0; i < warmUp; i++) { work(); V363CaptureLifetime.Settle(); }
        var before = Handles();
        for (var i = 0; i < times; i++) { work(); V363CaptureLifetime.Settle(); }
        return Handles() - before;
    }

    public static void Run(string output, Action<bool, string> check)
    {
        const int W = 400, H = 300, Times = 20;
        var project = new RedactionProject { Media = new MediaReference(Path.Combine(output, "def16.png"), 1, new string('0', 64), W, H, 0, false) };
        project.Annotations.Add(new Annotation { Kind = AnnotationKind.Rectangle, Box = new(40, 30, 200, 120), Color = "#FF0000", Width = 4, Order = 1 });

        // The raster still draws from a worker thread (as Copy and export call it).
        var raster = Task.Run(() => AnnotationRaster.Create(project, W, H)).GetAwaiter().GetResult();
        check(raster != null && raster.Layers.Count == 1 && raster.Layers[0].Premultiplied.Any(b => b != 0),
            "3.6.4 DEF-16: annotations drawn from a worker thread still come back drawn");

        // Control: a drawing STA thread that ends without shutting its Dispatcher down keeps handles (about 11 each)
        // that a full collection does not give back.
        var leaky = Growth(Times, () =>
        {
            var t = new Thread(() =>
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen()) dc.DrawRectangle(Brushes.Red, null, new Rect(0, 0, 50, 50));
                new RenderTargetBitmap(50, 50, 96, 96, PixelFormats.Pbgra32).Render(visual);
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        });
        check(leaky >= Times * 5, $"3.6.4 DEF-16: the measurement sees a drawing thread's kept handles ({leaky} over {Times} threads)");

        // The fix: 120 rasters from worker threads keep no handles (the old code kept about 1320). The limit allows
        // a few handles of process-wide churn; a leak of one handle per raster is 120.
        var kept = Growth(Times * 6, () => Task.Run(() => AnnotationRaster.Create(project, W, H)).GetAwaiter().GetResult(), warmUp: Times);
        check(kept <= 20, $"3.6.4 DEF-16: annotations drawn from worker threads keep no kernel handles ({kept} over {Times * 6} rasters)");
    }
}
