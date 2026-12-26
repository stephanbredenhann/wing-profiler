using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using WingProfiler.Core;

namespace WingProfiler.App;

/// <summary>Named settings of a machine or a material, kept on this computer for every project.</summary>
public sealed record Preset(string Group, string Name, JsonObject Values)
{
    /// <summary>Which settings belong to each kind of preset. A material for the laser is no use on the router, so those are kept apart.</summary>
    static readonly Dictionary<string, string[]> Keys = new()
    {
        ["Cutter"] = ["Kind", "Controller", "MaxS", "BedW", "BedH", "SafeZ", "Header", "Footer"], ["Wire cutter"] = ["Towers", "TravelX", "TravelY", "Controller", "Axes", "FeedMode", "TravelFeed", "MaxFeed", "Header", "Footer"],
        ["Laser"] = ["Tool", "Feed", "Power", "Passes", "EngraveFeed", "EngravePower", "SheetW", "SheetH", "Gap", "Margin"],
        ["Router"] = ["Tool", "Feed", "Power", "Plunge", "PassDepth", "Overcut", "HoldTabs", "HoldTabWidth", "HoldTabHeight", "Dogbones", "SheetW", "SheetH", "Gap", "Margin"],
        ["Foam"] = ["Feed", "Kerf", "KerfFeed", "KerfPower", "Heat", "WarmUp", "BlockThickness"],
    };
    public static Preset Of<T>(string group, string name, T from)
    {
        var all = JsonSerializer.SerializeToNode(from)!.AsObject(); return new(group, name, new(Keys[group].Select(k => KeyValuePair.Create(k, all[k]?.DeepClone()))));
    }
    /// <summary>Whether these settings are the preset's. A setting that is newer than the preset does not count.</summary>
    public bool Fits<T>(T now) { var all = JsonSerializer.SerializeToNode(now)!.AsObject(); return Values.All(q => JsonNode.DeepEquals(q.Value, all[q.Key])); }
    /// <summary>The settings with this preset's values put in. Throws JsonException if the stored values make no sense.</summary>
    public T On<T>(T to)
    {
        var all = JsonSerializer.SerializeToNode(to)!.AsObject(); foreach (var k in Keys[Group]) if (Values[k] is { } v) all[k] = v.DeepClone();
        return all.Deserialize<T>()!;
    }
}

public sealed class Settings
{
    public bool Inches { get; set; }
    public string XfoilPath { get; set; } = "";
    public string LastProject { get; set; } = "";
    public List<Preset> Presets { get; set; } = [];
    /// <summary>Tool, speed, power and gap last used with each cutter.</summary>
    public Dictionary<CutterKind, double[]> Cutters { get; set; } = [];

    /// <summary>Tests use a folder of their own, never the user's.</summary>
    internal static string? TestDir;
    static string Dir => TestDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "wing-profiler");
    public static string AirfoilDir => Path.Combine(Dir, "airfoils");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) is { Presets: not null, Cutters: not null } s ? s : new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public bool Save()
    {
        try { Directory.CreateDirectory(Dir); File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } // settings are a convenience; the app works without them
    }
}

/// <summary>The open project, its undo history, and the airfoil being worked on. One per process.</summary>
public static class Doc
{
    public static Settings Settings { get; set; } = Settings.Load();
    public static Project Project { get; private set; } = Project.New();
    public static string? File { get; set; }
    public static Airfoil Foil { get; private set; } = Project.Foil(Project.Sections[0].Airfoil);
    public static List<(string Id, Airfoil Foil)> Library { get; set; } = [];

    /// <summary>Raised after any edit. True means the project was replaced, so forms must be rebuilt.</summary>
    public static event Action<bool>? Changed;
    public static event Action? FoilChanged;
    /// <summary>The program has one window for its whole life. Tests open several, and an old one must not answer.</summary>
    internal static void ForgetWindows() { Changed = null; FoilChanged = null; }

    static readonly Stack<string> Undone = new();
    static readonly List<string> History = [];
    static string _now = Project.ToJson(), _saved = _now;

    public static bool Dirty => _now != _saved;
    public static bool CanUndo => History.Count > 0;
    public static bool CanRedo => Undone.Count > 0;

    /// <summary>Call after changing the project.</summary>
    public static void Commit(bool rebuild = false)
    {
        var next = Project.ToJson();
        if (next == _now) return;
        History.Add(_now); if (History.Count > 200) History.RemoveAt(0);
        Undone.Clear(); _now = next; Changed?.Invoke(rebuild);
    }

    public static void Undo() { if (!CanUndo) return; Undone.Push(_now); _now = History[^1]; History.RemoveAt(History.Count - 1); Restore(); }
    public static void Redo() { if (!CanRedo) return; History.Add(_now); _now = Undone.Pop(); Restore(); }
    static void Restore() { Project = Project.FromJson(_now); Changed?.Invoke(true); }

    public static void Replace(Project p, string? file)
    {
        Project = p; File = file; _now = _saved = p.ToJson(); History.Clear(); Undone.Clear();
        Foil = p.Foil(p.Sections[0].Airfoil); Changed?.Invoke(true); FoilChanged?.Invoke();
    }

    public static void Open(string path) => Replace(Project.FromJson(System.IO.File.ReadAllText(path)), path);

    public static void Save(string path)
    {
        // Write beside the target and swap, so a crash or a full disk cannot destroy the old file.
        var tmp = path + ".tmp"; System.IO.File.WriteAllText(tmp, _now); System.IO.File.Move(tmp, path, true);
        File = path; _saved = _now; Changed?.Invoke(false);
    }

    public static void SetFoil(Airfoil f) { Foil = f; FoilChanged?.Invoke(); }

    /// <summary>A copy that background work can read while the user keeps editing.</summary>
    public static Project Snapshot() => Project.FromJson(_now);
}

/// <summary>Runs work off the UI thread and delivers only the newest result.</summary>
public sealed class Latest
{
    int _ticket; int _running;
    public static int Busy;

    public async void Run<T>(Func<T> work, Action<T> done, Action<Exception>? failed = null)
    {
        int mine = ++_ticket;
        await Task.Delay(15); // let a burst of edits settle
        if (mine != _ticket) return;
        while (_running > 0) { await Task.Delay(10); if (mine != _ticket) return; }
        _running++; Interlocked.Increment(ref Busy);
        try
        {
            var r = await Task.Run(work);
            if (mine == _ticket) done(r);
        }
        catch (Exception e) { if (mine == _ticket) (failed ?? (x => Files.Report(x.Message)))(e); }
        finally { _running--; Interlocked.Decrement(ref Busy); }
    }

    /// <summary>Drops the result of work in progress, for when it no longer applies.</summary>
    public void Cancel() => _ticket++;

    public static void Post(Action a) => Dispatcher.UIThread.Post(a);
}
