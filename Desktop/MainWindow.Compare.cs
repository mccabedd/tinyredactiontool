using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;

namespace TinyRedaction.Desktop;

// 3.6.0 candidate 5 (owner, 30 Nov 2026): Compare. A Grab and Translate tab keeps the untouched original it was made from
// (RedactionProject.TranslationOriginal, a picture beside the translation; a saved project keeps a copy beside it). Compare
// shows it on the left, read-only, with the same zoom and pan as the translation on the right, which stays editable.
// The toolbar button and the View menu item show only on such tabs; off shows the translation alone.
// Candidate 6 (owner, 30 Nov 2026): each click goes on to the next view: side by side, the original above the
// translation, then the translation alone again.
internal enum CompareMode { Off, SideBySide, Stacked }
public partial class MainWindow
{
    private CompareMode compareMode;
    private bool compareOn => compareMode != CompareMode.Off;
    internal CompareMode CompareView => CompareAvailable ? compareMode : CompareMode.Off; // Checks.
    private string? compareLoaded; // The original's path and hash when its picture was read (null: none).
    internal bool CompareAvailable => compareOriginal != null;
    internal bool CompareShown => compareOn && compareOriginal != null; // Checks.
    private BitmapSource? compareOriginal;
    private string? translationOriginalFile; // In TRT's temporary folder: wiped when the tab closes or is cleared.

    internal void KeepTranslationOriginal(MediaReference original)
    {
        ReleaseTranslationOriginal();
        // Keeping the original is not an edit: a tab that had nothing unsaved still has nothing unsaved.
        var before = ProjectStore.Serialize(Project);
        Project.TranslationOriginal = original; translationOriginalFile = original.Path;
        var after = ProjectStore.Serialize(Project);
        if (savedSnapshot == before) savedSnapshot = after;
        if (savedRender == before) savedRender = after;
    }
    private void ReleaseTranslationOriginal()
    {
        if (translationOriginalFile is { } file && captures is { } c && c.Store.Owns(file))
            try { c.Store.Wipe(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        translationOriginalFile = null; compareMode = CompareMode.Off;
    }

    private void UpdateCompare()
    {
        if (CompareButton == null) return;
        var wanted = Project.TranslationOriginal is { } o ? o.Path + "|" + o.Sha256 : null;
        if (wanted != compareLoaded) { compareLoaded = wanted; compareOriginal = wanted == null ? null : ReadOriginal(Project.TranslationOriginal!); }
        var available = compareOriginal != null;
        CompareButton.Visibility = CompareMenuItem.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        var shown = available && compareOn;
        CompareMenuItem.IsChecked = shown;
        CompareButton.SetResourceReference(BackgroundProperty, shown ? "ToolSelected" : "Surface");
        CompareButton.SetResourceReference(ForegroundProperty, shown ? "ToolSelectedText" : "Foreground");
        ComparePane.Preview = Preview;
        ComparePane.Original = shown ? compareOriginal : null;
        ComparePane.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        var stacked = shown && compareMode == CompareMode.Stacked;
        CompareColumn.Width = shown && !stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        CompareRow.Height = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        System.Windows.Controls.Grid.SetRow(ComparePane, stacked ? 0 : 1);
        System.Windows.Controls.Grid.SetColumn(ComparePane, stacked ? 1 : 0);
        ComparePane.Margin = stacked ? new Thickness(0, 0, 0, 3) : new Thickness(0, 0, 3, 0);
    }

    // The original, only if it is still the picture the project names (same length and SHA-256); otherwise no Compare.
    private static BitmapSource? ReadOriginal(MediaReference original)
    {
        try
        {
            var bytes = File.ReadAllBytes(original.Path);
            if (bytes.Length != original.Length || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(original.Sha256, StringComparison.OrdinalIgnoreCase)) return null;
            var image = new BitmapImage();
            image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = new MemoryStream(bytes); image.EndInit(); image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException) { return null; }
    }

    private void ToggleCompare(object sender, RoutedEventArgs e) => SetCompare(compareMode switch
    {
        CompareMode.Off => CompareMode.SideBySide,
        CompareMode.SideBySide => CompareMode.Stacked,
        _ => CompareMode.Off,
    });
    internal void SetCompare(bool on) => SetCompare(on ? CompareMode.SideBySide : CompareMode.Off);
    internal void SetCompare(CompareMode mode)
    {
        if (mode != CompareMode.Off && !CompareAvailable) { Status.Text = "Compare is for Grab and Translate tabs: it shows the original beside the translation."; return; }
        compareMode = mode;
        UpdateCompare();
        Status.Text = mode switch
        {
            CompareMode.SideBySide => "Compare: the original (left, read only) beside the translation (right). They zoom and pan together. Click Compare again for the original above.",
            CompareMode.Stacked => "Compare: the original (top, read only) above the translation (bottom). They zoom and pan together. Click Compare again for the translation alone.",
            _ => "Compare off: the translation alone.",
        };
    }
}
