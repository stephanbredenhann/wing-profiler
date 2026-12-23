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
