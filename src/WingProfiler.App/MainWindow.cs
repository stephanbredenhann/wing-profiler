using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using WingProfiler.App.Pages;
using WingProfiler.Core;

namespace WingProfiler.App;

public sealed class MainWindow : Window
{
    public static readonly string[] Names = ["Airfoil", "Tunnel", "Wing", "Structure", "Simulate", "Cut"];
    readonly IPage[] _pages; readonly ContentControl _body = new(); readonly TextBlock _status = Ui.Text("", "mono dim"); readonly RadioButton[] _tabs; readonly TextBox _name = new() { MinWidth = 150, MaxWidth = 220, BorderThickness = new(0), Background = Brushes.Transparent, TextAlignment = TextAlignment.Right };
    readonly Button _undo, _redo; int _at; bool _closing;

    public MainWindow()
    {
        Title = "Wing Profiler"; Width = 1380; Height = 880; MinWidth = 860; MinHeight = 560; Icon = new(AssetLoader.Open(new("avares://wing-profiler/Assets/icon.png")));
        Files.Top = this; Files.Report = s => _status.Text = s;
        var foil = new AirfoilPage(); var tunnel = new TunnelPage(() => foil.Current); _pages = [foil, tunnel, new WingPage { OpenSection = (q, wind) => { foil.Show(q); tunnel.Show(q); Go(wind ? 1 : 0); } }, new StructurePage(), new SimPage(), new CutPage()];
        _tabs = Names.Select((n, i) => { var b = new RadioButton { Content = n, GroupName = "nav", Classes = { "nav" }, IsChecked = i == 0 }; b.IsCheckedChanged += (_, _) => { if (b.IsChecked == true) Go(i); }; ToolTip.SetTip(b, $"{Tips.For("nav/" + n)} Ctrl+{i + 1}"); return b; }).ToArray();
        _undo = Ui.Button("Undo", Doc.Undo, "ghost", "Take back the last change. Ctrl+Z"); _redo = Ui.Button("Redo", Doc.Redo, "ghost", "Repeat a change you took back. Ctrl+Shift+Z"); Avalonia.Automation.AutomationProperties.SetName(_name, "Project name"); ToolTip.SetTip(_name, "The project's name. It is used in file names and on parts sheets.");
        _name.LostFocus += (_, _) => { if (!string.IsNullOrWhiteSpace(_name.Text)) Doc.Project.Name = _name.Text.Trim(); Doc.Commit(); }; _name.KeyDown += (_, e) => { if (e.Key == Key.Enter) Settle(); };
        var units = Ui.Button(Doc.Settings.Inches ? "inch" : "mm", () => { }, "ghost", "Switch between millimetres and inches"); units.Click += (_, _) => { Doc.Settings.Inches = !Doc.Settings.Inches; Doc.Settings.Save(); units.Content = Doc.Settings.Inches ? "inch" : "mm"; _pages[_at].Rebuild(); };
        var mark = new Image { Source = new Bitmap(AssetLoader.Open(new("avares://wing-profiler/Assets/icon.png"))), Width = 22, Height = 22 };
        var left = Ui.Line(mark, new TextBlock { Text = "Wing Profiler", FontSize = 14, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center });
        var right = Ui.Line(_name, units, _undo, _redo, Ui.Button("New", New, "ghost", "Start a new wing from the default trainer. Ctrl+N"), Ui.Button("Open", Open, "", "Open a project, or an airfoil from a .dat, .cor or .dxf file. You can also drop a file on the window. Ctrl+O"), Ui.Button("Save", () => _ = Save(false), "primary", "Save the project. Ctrl+S, or Ctrl+Shift+S to save under a new name.")); right.Spacing = 4; right.VerticalAlignment = VerticalAlignment.Center;
        var nav = Ui.Line(_tabs); nav.Spacing = 0; nav.HorizontalAlignment = HorizontalAlignment.Left; nav.Margin = new(28, 0, 0, 0);
        var top = new Border { Height = 52, Padding = new(20, 0), BorderBrush = Look.Grid, BorderThickness = new(0, 0, 0, 1), Child = new Grid { ColumnDefinitions = new("Auto,*,Auto"), Children = { left, Ui.At(nav, 1), Ui.At(right, 2) } } };
        SizeChanged += (_, e) => { bool tight = e.NewSize.Width < 1100; left.Children[1].IsVisible = !tight; nav.Margin = new(tight ? 8 : 28, 0, 0, 0); _name.MaxWidth = tight ? 140 : 220; _name.MinWidth = tight ? 90 : 150; };
        var foot = new Border { Height = 26, Padding = new(20, 0), BorderBrush = Look.Grid, BorderThickness = new(0, 1, 0, 0), Child = _status }; _status.VerticalAlignment = VerticalAlignment.Center;
        Content = new DockPanel { Children = { top.Dock(Dock.Top), foot.Dock(Dock.Bottom), _body } }; _body.Content = foil.View; foil.Rebuild(); Header();

        Doc.Changed += rebuild => { Header(); if (rebuild) _pages[_at].Rebuild(); else if (_pages[_at] is WingPage w) w.Refresh(); else if (_pages[_at] is StructurePage s) s.Refresh(); else if (_pages[_at] is SimPage m) m.Refresh(); else if (_pages[_at] is CutPage c) c.Refresh(); };
        Keys(Key.S, () => _ = Save(false)); Keys(Key.S, () => _ = Save(true), true); Keys(Key.O, Open); Keys(Key.N, New); Keys(Key.Z, Doc.Undo); Keys(Key.Z, Doc.Redo, true); Keys(Key.Y, Doc.Redo);
        for (int i = 0; i < Names.Length; i++) { int k = i; KeyBindings.Add(new() { Gesture = new(Key.D1 + i, KeyModifiers.Control), Command = new Act(() => Go(k)) }); }
        DragDrop.SetAllowDrop(this, true); DragDrop.AddDropHandler(this, (_, e) => { if (e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.Path is { IsFile: true } u) OpenPath(u.LocalPath); });
        Closing += async (_, e) => { Settle(); if (_closing || !Doc.Dirty) return; e.Cancel = true; if (await MayDiscard()) { _closing = true; Close(); } };
        LoadLibrary(foil);
    }

    /// <summary>Last resort: keep the program and the work alive, and say what happened.</summary>
    public static void Crashed(Exception e)
    {
        var copy = Path.Combine(Path.GetTempPath(), $"wing-profiler-recovery-{DateTime.Now:yyyyMMdd-HHmmss}.wing");
        try { File.WriteAllText(copy, Doc.Project.ToJson()); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { copy = "nowhere, the disk refused it"; }
        Files.Report($"Something went wrong: {e.Message} A copy of your project is in {copy}"); Console.Error.WriteLine(e);
    }

    sealed class Act(Action a) : System.Windows.Input.ICommand { public event EventHandler? CanExecuteChanged { add { } remove { } } public bool CanExecute(object? p) => true; public void Execute(object? p) => a(); }
    void Keys(Key k, Action a, bool shift = false) => KeyBindings.Add(new() { Gesture = new(k, KeyModifiers.Control | (shift ? KeyModifiers.Shift : 0)), Command = new Act(a) });

    async void LoadLibrary(AirfoilPage page)
    {
        var own = await Task.Run(() => { try { return Library.LoadFolder(Settings.AirfoilDir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } });
        Doc.Library = [.. own, .. await Task.Run(Library.LoadBundled)]; page.LibraryLoaded();
    }

    void Header() { _undo.IsEnabled = Doc.CanUndo; _redo.IsEnabled = Doc.CanRedo; if (!_name.IsFocused) _name.Text = Doc.Project.Name; Title = $"{(Doc.Dirty ? "• " : "")}{Doc.Project.Name} - Wing Profiler"; }

    /// <summary>Leaves the field being typed in, so its value is taken before saving, closing or changing page.</summary>
    void Settle() => FocusManager?.Focus(null);

    public void Go(int i) { Settle(); _tabs[i].IsChecked = true; if (_at == i) return; _at = i; _body.Content = _pages[i].View; _pages[i].Rebuild(); }

    async void New() { if (await MayDiscard()) { Doc.Replace(Project.New(), null); _status.Text = "New project"; } }
    async void Open() { if (await Files.Open("Project or airfoil", "wing", "dat", "cor", "dxf") is { } p) OpenPath(p); }

    public async void OpenPath(string path)
    {
        try
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".wing" or ".json": if (!await MayDiscard()) return; Doc.Open(path); Remember(path); break;
                case ".dxf": Doc.SetFoil(Export.AirfoilFromDxf(path)); Go(0); break;
                default: Doc.SetFoil(Airfoil.Parse(await File.ReadAllTextAsync(path), Path.GetFileNameWithoutExtension(path))); Go(0); break;
            }
            _status.Text = "Opened " + path;
        }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException or System.Text.Json.JsonException or netDxf.IO.DxfVersionNotSupportedException) { _status.Text = $"Could not open {Path.GetFileName(path)}: {e.Message}"; }
    }

    async Task<bool> Save(bool ask)
    {
        Settle();
        var path = !ask && Doc.File != null ? Doc.File : await Files.AskSave(Doc.Project.Name, "Wing Profiler project", "wing"); if (path == null) return false;
        try { Doc.Save(path); Remember(path); _status.Text = "Saved " + path; return true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status.Text = "Could not save: " + e.Message; return false; }
    }

    static void Remember(string path) { Doc.Settings.LastProject = path; Doc.Settings.Save(); }

    async Task<bool> MayDiscard()
    {
        Settle(); if (!Doc.Dirty) return true;
        int r = await Files.Ask($"Save changes to {Doc.Project.Name}?", "Save", "Discard changes"); return r == 1 || r == 0 && await Save(false);
    }
}
