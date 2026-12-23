using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace WingProfiler.App;

/// <summary>File dialogs. Failures are reported in the status line of the main window.</summary>
public static class Files
{
    public static TopLevel? Top;
    public static Action<string> Report = _ => { };

    public static async Task<string?> Open(string kind, params string[] ext)
    {
        if (Top == null) return null;
        var r = await Top.StorageProvider.OpenFilePickerAsync(new() { Title = "Open " + kind.ToLowerInvariant(), FileTypeFilter = [new(kind) { Patterns = ext.Select(e => "*." + e).ToList() }, FilePickerFileTypes.All] });
        return r.Count == 0 ? null : r[0].TryGetLocalPath();
    }

    /// <summary>Asks a question and returns the index of the button chosen, or -1.</summary>
    public static async Task<int> Ask(string question, params string[] buttons)
    {
        if (Top is not Window owner) return -1;
        int r = -1; var d = new Window { Title = "Wing Profiler", Width = 460, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        d.Content = new StackPanel { Margin = new(24), Spacing = 16, Children = { Ui.Text(question, "h", Avalonia.Media.TextWrapping.Wrap), Ui.Line(buttons.Select((b, i) => (Control)Ui.Button(b, () => { r = i; d.Close(); }, i == 0 ? "primary" : "")).Append(Ui.Button("Cancel", d.Close, "ghost"))) } };
        d.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) d.Close(); };
        await d.ShowDialog(owner); return r;
    }

    /// <summary>Saves several files beside the one the user names. The save dialog only asks about the first, so ask about the rest.</summary>
    public static async void SaveSet(string stem, string kind, string ext, List<(string Name, string Text)> files)
    {
        try
        {
            if (await AskSave($"{stem} {files[0].Name}.{ext}", kind, ext) is not { } first) return;
            var dir = Path.GetDirectoryName(first)!; var root = Path.GetFileNameWithoutExtension(first).Replace(" " + files[0].Name, "");
            var paths = files.Select((f, i) => i == 0 ? first : Path.Combine(dir, $"{root} {f.Name}.{ext}")).ToList(); int old = paths.Skip(1).Count(File.Exists);
            if (old > 0 && await Ask($"{old} more of these files already {(old == 1 ? "exists" : "exist")} in that folder. Replace {(old == 1 ? "it" : "them")}?", "Replace") != 0) return;
            for (int i = 0; i < files.Count; i++) File.WriteAllText(paths[i], files[i].Text);
            Report($"Saved {files.Count} files in {dir}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Report("Could not save: " + e.Message); }
    }

    public static async Task<string?> AskSave(string name, string kind, string ext)
    {
        if (Top == null) return null;
        name = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
        var r = await Top.StorageProvider.SaveFilePickerAsync(new() { Title = "Save " + kind, SuggestedFileName = name, DefaultExtension = ext, FileTypeChoices = [new(kind) { Patterns = ["*." + ext] }], ShowOverwritePrompt = true });
        return r?.TryGetLocalPath();
    }

    public static async void Save(string name, string kind, string ext, Action<string> write)
    {
        try { if (await AskSave(name, kind, ext) is { } p) { write(p); Report($"Saved {p}"); } }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Report("Could not save: " + e.Message); }
    }

    public static void Save(string name, string kind, string ext, string text) => Save(name, kind, ext, p => File.WriteAllText(p, text));
}
