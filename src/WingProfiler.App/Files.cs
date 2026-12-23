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

    /// <summary>Asks for a folder. Tests put their own in place of the system's dialog.</summary>
    internal static Func<Task<string?>> PickFolder = async () => Top == null ? null : (await Top.StorageProvider.OpenFolderPickerAsync(new() { Title = "Folder for the G-code files" })) is [var d, ..] ? d.TryGetLocalPath() : null;

    /// <summary>Asks for a line of text. Null when cancelled or left empty.</summary>
    public static async Task<string?> AskText(string question, string start, string button)
    {
        if (Top is not Window owner) return null;
        string? r = null; var box = new TextBox { Text = start }; Avalonia.Automation.AutomationProperties.SetName(box, question); var d = new Window { Title = "Wing Profiler", Width = 460, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        void Take() { r = box.Text?.Trim(); d.Close(); }
        d.Content = new StackPanel { Margin = new(24), Spacing = 16, Children = { Ui.Text(question, "h", Avalonia.Media.TextWrapping.Wrap), box, Ui.Line(Ui.Button(button, Take, "primary"), Ui.Button("Cancel", d.Close, "ghost")) } };
        d.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) d.Close(); else if (e.Key == Avalonia.Input.Key.Enter) Take(); }; d.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await d.ShowDialog(owner); return string.IsNullOrEmpty(r) ? null : r;
    }

    /// <summary>Saves several files in a folder the user picks. Says first what is not among them.</summary>
    public static async void SaveAll(List<(string Name, string Text)> files, IReadOnlyList<string> leftOut)
    {
        int done = 0;
        try
        {
            if (files.Count == 0) { Report("Nothing to save. " + string.Join(" ", leftOut)); return; }
            if (leftOut.Count > 0 && await Ask($"Not everything can be saved.\n\n{string.Join("\n", leftOut.Take(8))}{(leftOut.Count > 8 ? $"\nand {leftOut.Count - 8} more" : "")}", files.Count == 1 ? "Save the other file" : $"Save the other {files.Count} files") != 0) return;
            if (await PickFolder() is not { } dir) return;
            var paths = files.Select(f => Path.Combine(dir, Clean(f.Name))).ToList(); int old = paths.Count(File.Exists);
            if (old > 0 && await Ask($"{old} of these files {(old == 1 ? "is" : "are")} already in that folder. Replace {(old == 1 ? "it" : "them")}?", "Replace") != 0) return;
            for (; done < files.Count; done++) File.WriteAllText(paths[done], files[done].Text);
            Report($"Saved {done} {(done == 1 ? "file" : "files")} in {dir}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Report($"Saved {done} of {files.Count} files, then stopped: {e.Message}"); }
    }

    static string Clean(string name) => string.Concat(name.Split([.. Path.GetInvalidFileNameChars(), '/', '\\', ':', '*', '?', '"', '<', '>', '|']));

    public static async Task<string?> AskSave(string name, string kind, string ext)
    {
        if (Top == null) return null;
        name = Clean(name);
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
