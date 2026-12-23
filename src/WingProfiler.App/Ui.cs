using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace WingProfiler.App;

/// <summary>Colours used by custom drawing. They mirror App.axaml.</summary>
public static class Look
{
    static IBrush B(string c) => new SolidColorBrush(Color.Parse(c)).ToImmutable();
    public static readonly IBrush Parchment = B("#f7f7f4"), Bone = B("#f2f1ed"), Linen = B("#e6e5e0"), Stone = B("#cdcdc9"), Mist = B("#a1a19f"), Ash = B("#6b6a65"), Ink = B("#26251e"),
        Forest = B("#34785c"), Crimson = B("#cf2d56"), Amber = B("#c08532"), Grid = B("#1226251e"), Wood = B("#40c08532"), Foam = B("#30a1a19f");
    /// <summary>Chart series, in fixed order. Checked for colour-blind separation on the parchment background.</summary>
    public static readonly IBrush[] Series = [B("#f54e00"), B("#1f8a65"), B("#8a5a9e"), B("#b8791f"), B("#cf2d56")];
    public static readonly Typeface Sans = new("fonts:Inter#Inter, $Default"), Mono = new("avares://wing-profiler/Assets/Fonts#IBM Plex Mono"), Serif = new("avares://wing-profiler/Assets/Fonts#EB Garamond");
    public static IPen Pen(IBrush b, double w = 1, IDashStyle? dash = null) => new Pen(b, w, dash, PenLineCap.Round, PenLineJoin.Round);
    public static FormattedText Text(string s, double size = 11, IBrush? b = null, Typeface? f = null) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, f ?? Sans, size, b ?? Ash);
}

/// <summary>Feed is a speed: mm/min or in/min.</summary>
public enum Unit { None, Mm, SmallMm, Deg, Percent, Fraction, Feed }

/// <summary>Number entry: type a value, or use the arrow keys (Shift = ten steps). Lengths follow the mm / inch setting.</summary>
public sealed class NumberBox : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);
    readonly Func<double> _get; readonly Action<double> _set; readonly double _min, _max, _step, _k; readonly int _digits;

    public NumberBox(Func<double> get, Action<double> set, Unit unit, double min, double max, double step)
    {
        bool inch = Doc.Settings.Inches && unit is Unit.Mm or Unit.SmallMm or Unit.Feed && Doc.Settings.Inches;
        _k = inch ? 1 / 25.4 : unit == Unit.Fraction ? 100 : 1;
        (_get, _set, _min, _max) = (get, set, min, max);
        _step = inch ? (unit == Unit.Mm ? 0.125 : unit == Unit.Feed ? 0.5 : 1 / 64.0) : step;
        _digits = inch ? unit == Unit.Feed ? 2 : 4 : step >= 1 ? 1 : step >= 0.1 ? 2 : 3;
        Classes.Add("num"); Show();
        LostFocus += (_, _) => Take(); GotFocus += (_, _) => SelectAll();
    }

    public void Show() { Text = Math.Round(_get() * _k, _digits).ToString("0.####", CultureInfo.InvariantCulture); Classes.Remove("wrong"); }

    void Take()
    {
        var s = (Text ?? "").Trim().Replace(',', '.'); double v;
        // Inch users write 1 3/16.
        var parts = s.Split([' ', '/'], StringSplitOptions.RemoveEmptyEntries);
        bool ok = s.Contains('/') && parts.Length is 2 or 3 && s.Contains('/') && parts.All(q => double.TryParse(q, CultureInfo.InvariantCulture, out _))
            ? (v = Fraction(parts)) is var f && double.IsFinite(f) : double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
        if (!ok) { Classes.Add("wrong"); return; }
        if (Math.Abs(v - Math.Round(_get() * _k, _digits)) < 1e-9) { Show(); return; } // unchanged: keep full precision
        Put(v / _k);
    }

    static double Fraction(string[] p) { var n = p.Select(q => double.Parse(q, CultureInfo.InvariantCulture)).ToArray(); return n.Length == 3 ? (p[0].StartsWith('-') ? -1 : 1) * (Math.Abs(n[0]) + n[1] / n[2]) : n[0] / n[1]; }
    void Put(double v) { _set(Math.Clamp(v, _min, _max)); Show(); Doc.Commit(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down)
        {
            Take(); double d = _step * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1) * (e.Key == Key.Up ? 1 : -1);
            Put(Math.Round(_get() * _k + d, 6) / _k); e.Handled = true; return;
        }
        if (e.Key == Key.Enter) { Take(); SelectAll(); e.Handled = true; return; }
        if (e.Key == Key.Escape) { Show(); e.Handled = true; return; }
        base.OnKeyDown(e);
    }
}

/// <summary>Small builders that keep the pages short.</summary>
public static class Ui
{
    public static TextBlock Text(string s, string cls = "", TextWrapping wrap = TextWrapping.NoWrap)
    {
        var t = new TextBlock { Text = s, TextWrapping = wrap };
        foreach (var c in cls.Split(' ', StringSplitOptions.RemoveEmptyEntries)) t.Classes.Add(c);
        return t;
    }
    public static TextBlock Note(string s) => Text(s, "note", TextWrapping.Wrap);

    public static Button Button(string s, Action click, string cls = "", string? tip = null)
    {
        var b = new Button { Content = s };
        foreach (var c in cls.Split(' ', StringSplitOptions.RemoveEmptyEntries)) b.Classes.Add(c);
        b.Click += (_, _) => click(); ToolTip.SetTip(b, tip ?? Tips.For(s)); ToolTip.SetShowOnDisabled(b, true);
        return b;
    }

    static string Suffix(Unit u) => u switch { Unit.Mm or Unit.SmallMm => Doc.Settings.Inches ? "in" : "mm", Unit.Feed => Doc.Settings.Inches ? "in/min" : "mm/min", Unit.Deg => "°", Unit.Percent or Unit.Fraction => "%", _ => "" };

    public static Control Number(string label, Func<double> get, Action<double> set, Unit unit = Unit.None, double min = 0, double max = 1e6, double step = 1, string? tip = null, string? suffix = null)
    {
        var box = new NumberBox(get, set, unit, min, max, step);
        Avalonia.Automation.AutomationProperties.SetName(box, label);
        return Row(label, new Grid { ColumnDefinitions = new("*,48"), Children = { box, At(new TextBlock { Text = suffix ?? Suffix(unit), Margin = new(5, 0, 0, 0), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Ash }, 1) } }, tip);
    }

    public static Control Row(string label, Control c, string? tip = null)
    {
        var l = Text(label, "label", TextWrapping.Wrap); l.Margin = new(0, 0, 8, 0);
        var g = new Grid { ColumnDefinitions = new("*,146"), MinHeight = 30, Children = { l, At(c, 1) } };
        ToolTip.SetTip(g, tip ?? Tips.For(label));
        g.Background = Brushes.Transparent; // so the tooltip also shows between the label and the field
        return g;
    }

    public static Control Choice<T>(string label, Func<T> get, Action<T> set, (T Value, string Name)[] items, string? tip = null, bool rebuild = false) where T : notnull
    {
        var c = new ComboBox { ItemsSource = items.Select(i => i.Name).ToList(), SelectedIndex = Array.FindIndex(items, i => i.Value.Equals(get())) };
        Avalonia.Automation.AutomationProperties.SetName(c, label);
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0 && !items[c.SelectedIndex].Value.Equals(get())) { set(items[c.SelectedIndex].Value); Doc.Commit(rebuild); } };
        return Row(label, c, tip);
    }

    public static Control Toggle(string label, Func<bool> get, Action<bool> set, string? tip = null, bool rebuild = false)
    {
        var c = new CheckBox { Content = label, IsChecked = get() };
        c.IsCheckedChanged += (_, _) => { set(c.IsChecked == true); Doc.Commit(rebuild); };
        ToolTip.SetTip(c, tip ?? Tips.For(label));
        return c;
    }

    public static Control TextField(string label, Func<string> get, Action<string> set, string? tip = null, bool multiline = false)
    {
        var b = new TextBox { Text = get(), AcceptsReturn = multiline, MinWidth = 0, FontFamily = Look.Mono.FontFamily, FontSize = 12 };
        Avalonia.Automation.AutomationProperties.SetName(b, label);
        b.LostFocus += (_, _) => { if (b.Text != get()) { set(b.Text ?? ""); Doc.Commit(); } };
        if (!multiline) { b.KeyDown += (_, e) => { if (e.Key == Key.Enter && b.Text != get()) { set(b.Text ?? ""); Doc.Commit(); } }; return Row(label, b, tip); }
        b.MinHeight = 52; ToolTip.SetTip(b, tip ?? Tips.For(label));
        return new StackPanel { Spacing = 4, Margin = new(0, 4, 0, 0), Children = { Text(label, "label"), b } };
    }

    public static StackPanel Stack(params IEnumerable<Control> c) { var s = new StackPanel { Spacing = 4 }; s.Children.AddRange(c); return s; }
    public static StackPanel Line(params IEnumerable<Control> c) { var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; s.Children.AddRange(c); return s; }
    public static WrapPanel Wrap(params IEnumerable<Control> c) { var s = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 }; s.Children.AddRange(c); return s; }

    /// <summary>A titled group of controls.</summary>
    public static Control Group(string title, params IEnumerable<Control> c)
    {
        var s = Stack(c); s.Children.Insert(0, Text(title, "sub")); return new Border { Classes = { "card" }, Child = s };
    }

    /// <summary>Takes a long-lived control out of the page it was on, so a rebuilt page can hold it.</summary>
    public static T Free<T>(this T c) where T : Control
    {
        if (c.Parent is Panel p) p.Children.Remove(c); else if (c.Parent is Decorator d) d.Child = null; else if (c.Parent is ContentControl k) k.Content = null;
        return c;
    }

    public static Control Sheet(Control c) => new Border { Classes = { "sheet" }, Child = c };

    public static ScrollViewer Scroll(Control c) { c.Margin = new(0, 0, 12, 12); return new ScrollViewer { Content = c, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, AllowAutoHide = true }; }

    public static T At<T>(T c, int col = 0, int row = 0) where T : Control { Grid.SetColumn(c, col); Grid.SetRow(c, row); return c; }

    /// <summary>The page frame: inputs, drawing, results. Half a screen is too narrow for three columns, so there the results go under the drawing.</summary>
    public static Grid Page(Control? left, Control centre, Control right)
    {
        centre.Margin = new(0, 0, 12, 12); var g = new Grid { Margin = new(16, 12, 4, 0), Children = { centre, right } }; if (left != null) g.Children.Insert(0, left); // first, so Tab starts there
        bool? was = null;
        g.SizeChanged += (_, e) => Arrange(e.NewSize.Width < 1060); Arrange(false);
        return g;
        void Arrange(bool narrow)
        {
            if (narrow == was) return; was = narrow; double l = left == null ? 0 : narrow ? 300 : 312;
            g.ColumnDefinitions = [new(l, GridUnitType.Pixel), new(1, GridUnitType.Star), new(narrow ? 0 : 300, GridUnitType.Pixel)]; g.RowDefinitions = narrow ? [new(3, GridUnitType.Star), new(2, GridUnitType.Star)] : [new(1, GridUnitType.Star)];
            At(centre, 1); if (narrow) At(right, 1, 1); else At(right, 2); if (left != null) Grid.SetRowSpan(left, narrow ? 2 : 1);
        }
    }

    /// <summary>One-of-many choice shown as text tabs.</summary>
    public static StackPanel Segments(string group, int selected, Action<int> pick, params string[] names) => Line(names.Select((n, i) =>
    {
        var b = new RadioButton { Content = n, GroupName = group, IsChecked = i == selected, Classes = { "seg" } };
        b.IsCheckedChanged += (_, _) => { if (b.IsChecked == true) pick(i); }; ToolTip.SetTip(b, Tips.For($"{group}/{n}"));
        return (Control)b;
    })).Tight();
    static StackPanel Tight(this StackPanel s) { s.Spacing = 0; return s; }

    /// <summary>Label and value pairs for results.</summary>
    public static Control Facts(params IEnumerable<(string Label, string Value)> rows) => Stack(rows.Select(r =>
    {
        var v = Text(r.Value, "mono"); v.HorizontalAlignment = HorizontalAlignment.Right; v.VerticalAlignment = VerticalAlignment.Center;
        var g = new Grid { ColumnDefinitions = new("*,Auto"), MinHeight = 22, Background = Brushes.Transparent, Classes = { "fact" }, Children = { Text(r.Label, "label"), At(v, 1) } }; ToolTip.SetTip(g, Tips.For(r.Label));
        return (Control)g;
    }));

    /// <summary>Shows a tip only over the title strip of a chart or drawing, so it never covers the picture.</summary>
    public static void TitleTip(Control c, string tip) { ToolTip.SetTip(c, tip); ToolTip.SetServiceEnabled(c, false); c.PointerMoved += (_, e) => ToolTip.SetServiceEnabled(c, e.GetPosition(c).Y < 30); }

    public static string Len(double mm, int digits = 1) => Doc.Settings.Inches ? $"{mm / 25.4:0.##} in" : $"{Math.Round(mm, digits).ToString("0.##", CultureInfo.InvariantCulture)} mm";
    public static string Re(double re) => re >= 1e6 ? $"{re / 1e6:0.00} M" : $"{re / 1000:0} k";
}
