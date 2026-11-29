using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WinV;

// Where everything is kept: %APPDATA%\WinV (WINV_DATA points it somewhere else).
public static class Store
{
    public static readonly string Dir = Environment.GetEnvironmentVariable("WINV_DATA") is { Length: > 0 } other ? other : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinV");
}

// The look, read once at start from theme.json in the data folder. Every colour is #RRGGBB or #AARRGGBB.
// The file is written with the defaults the first time, so there is something to edit.
public sealed class Theme
{
    // "acrylic" (blurred glass), "mica" (a soft wash of your wallpaper) or "solid". Glass needs Windows 11.
    public string Backdrop { get; set; } = "acrylic";
    // over glass, the first two digits are how much of this colour covers it: 00 is clear, FF hides it
    public string Ground { get; set; } = "#B8141517";
    public string Bright { get; set; } = "#F4F6F2";
    public string Soft { get; set; } = "#CDD2CB";
    public string Quiet { get; set; } = "#8E948D";
    public string Off { get; set; } = "#5E645D";
    public string Rule { get; set; } = "#12FFFFFF";
    public string Hover { get; set; } = "#0AFFFFFF";
    public string Picked { get; set; } = "#14FFFFFF";
    public string Edge { get; set; } = "#393A3D";
    public string Font { get; set; } = "Segoe UI Variable Text, Segoe UI";
    public string CodeFont { get; set; } = "Cascadia Mono, Consolas";
    public double Width { get; set; } = 760;
    public double Height { get; set; } = 460;
    public bool Dark { get; set; } = true;
    public bool Square { get; set; }

    public static readonly string Path_ = Path.Combine(Store.Dir, "theme.json");
    public static readonly Theme Now = Load();

    static Theme Load()
    {
        try
        {
            if (File.Exists(Path_))
                return JsonSerializer.Deserialize<Theme>(File.ReadAllText(Path_), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) ?? new();
            if (Program.Rendering) return new();
            Directory.CreateDirectory(Store.Dir);
            File.WriteAllText(Path_, JsonSerializer.Serialize(new Theme(), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Note("theme.json could not be read, using the defaults: " + ex.Message); }
        return new();
    }

    public static Color Ink(string hex, string fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch (Exception) { return (Color)ColorConverter.ConvertFromString(fallback); }
    }

    // what to ask Windows for: 0 none, 2 mica, 3 acrylic
    public static int Glass => Now.Backdrop.Trim().ToLowerInvariant() switch { "acrylic" => 3, "mica" => 2, _ => 0 };

    // the window's hairline, the way Windows wants it (0x00BBGGRR)
    public static int EdgeRef { get { var c = Ink(Now.Edge, "#393A3D"); return c.B << 16 | c.G << 8 | c.R; } }
}

// One scale of gaps, three type sizes and four inks; the panel builds from these and nothing else.
public static class Kit
{
    public const double G1 = 4, G2 = 8, G3 = 12, G4 = 16, G6 = 24;
    public const double Small = 12, Body = 13, Big = 15;

    static readonly Theme d = new();
    public static readonly Brush
        Ground = Frozen(Theme.Now.Ground, d.Ground),
        Bright = Frozen(Theme.Now.Bright, d.Bright),
        Soft = Frozen(Theme.Now.Soft, d.Soft),
        Quiet = Frozen(Theme.Now.Quiet, d.Quiet),
        Off = Frozen(Theme.Now.Off, d.Off),
        Rule = Frozen(Theme.Now.Rule, d.Rule),
        Hover = Frozen(Theme.Now.Hover, d.Hover),
        Picked = Frozen(Theme.Now.Picked, d.Picked);

    static Brush Frozen(string hex, string fallback)
    {
        var b = new SolidColorBrush(Theme.Ink(hex, fallback));
        b.Freeze();
        return b;
    }

    public static Brush Frozen(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    public static TextBlock Text(string text, double size = Body, Brush? ink = null, bool strong = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = ink ?? Soft,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };
}

public static class Log
{
    static readonly object gate = new();

    public static void Note(string text)
    {
        if (Program.Rendering) return;
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Store.Dir);
                var f = new FileInfo(Path.Combine(Store.Dir, "log.txt"));
                // past 1 MB the log starts over, keeping the last one as log.old.txt
                if (f.Exists && f.Length > 1_000_000) File.Move(f.FullName, Path.Combine(Store.Dir, "log.old.txt"), true);
                File.AppendAllText(f.FullName, $"{DateTime.Now:s} {text}\n");
            }
        }
        catch { }
    }

    public static void Error(Exception? ex) => Note(ex?.ToString() ?? "unknown error");
}
