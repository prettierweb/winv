using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace WinV;

public static class Program
{
    // true while drawing the sample picture: nothing is hooked, kept or written to the data folder
    public static bool Rendering;

    [STAThread]
    public static void Main(string[] args)
    {
        // WinV.exe --render out.png : the panel with made-up clips, drawn to a picture.
        if (args.Length >= 2 && args[0] == "--render") { Rendering = true; Render(args[1]); return; }

        // WinV.exe --peek [out.png] : the real panel on screen for a few seconds with made-up clips, to look at the glass.
        if (args.Length >= 1 && args[0] == "--peek") { Rendering = true; Peek(args.Length > 1 ? Path.GetFullPath(args[1]) : null); return; }

        using var one = new Mutex(true, "WinV.single", out bool first);
        if (!first) return;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Log.Error(e.Exception); e.Handled = true; };
        ClipboardHistory.Start(true);

        using var hook = new KeyHook();
        hook.Pressed += () => app.Dispatcher.BeginInvoke(ClipPanel.Toggle);

        // the tray: the one place to open the data folder, the theme, or quit
        using var appIcon = Environment.ProcessPath is { } exe ? System.Drawing.Icon.ExtractAssociatedIcon(exe) : null;
        using var tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = appIcon ?? System.Drawing.SystemIcons.Application,
            Text = "WinV: Win+V opens your clipboard",
            Visible = true,
            ContextMenuStrip = new System.Windows.Forms.ContextMenuStrip(),
        };
        tray.ContextMenuStrip.Items.Add("Open clipboard", null, (_, _) => ClipPanel.Toggle());
        tray.ContextMenuStrip.Items.Add("Edit theme", null, (_, _) => Open(Theme.Path_));
        tray.ContextMenuStrip.Items.Add("Open data folder", null, (_, _) => Open(Store.Dir));
        tray.ContextMenuStrip.Items.Add("Clear history (pins stay)", null, (_, _) => ClipboardHistory.Clear());
        tray.ContextMenuStrip.Items.Add("Quit", null, (_, _) => app.Shutdown());
        tray.MouseClick += (_, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) ClipPanel.Toggle(); };

        app.Dispatcher.BeginInvoke(ClipPanel.Warm, DispatcherPriority.ApplicationIdle);
        app.Exit += (_, _) => ClipboardHistory.Flush();
        app.Run();
    }

    static void Open(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error(ex); }
    }

    static void Peek(string? shot)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Samples();
        app.Dispatcher.BeginInvoke(() => ClipPanel.Peek(TimeSpan.FromSeconds(shot == null ? 6 : 0.3), shot, app.Shutdown));
        app.Run();
    }

    static void Render(string file)
    {
        _ = new Application();
        Samples();
        ClipPanel.Render(Path.GetFullPath(file), pick: 2);
    }

    static void Samples()
    {
        var now = DateTime.Now;
        ClipboardHistory.Sample(new List<ClipItem>
        {
            new() { Kind = ClipKind.Text, Text = "alex.morgan@example.com", Pinned = true, App = "Notepad", When = now.AddDays(-3) },
            new() { Kind = ClipKind.Text, Text = "14 Harbor Street, Apt 3", Pinned = true, App = "Notepad", When = now.AddDays(-2) },
            new() { Kind = ClipKind.Text, Text = "Meet at 7:30, the place on Harbor St. I'll bring the charts and the spare cable.", App = "Notepad", When = now.AddMinutes(-1) },
            new() { Kind = ClipKind.Text, Text = "https://example.com/docs/getting-started", App = "Browser", When = now.AddMinutes(-4) },
            new() { Kind = ClipKind.Text, Text = "git commit -m \"trail page\"", App = "Terminal", When = now.AddMinutes(-9) },
            new() { Kind = ClipKind.Text, Text = "password: not-a-real-one-42", App = "Notepad", When = now.AddMinutes(-20) },
            new() { Kind = ClipKind.Files, Files = new() { @"C:\Users\alex\Documents\budget 2026.xlsx", @"C:\Users\alex\Documents\notes.txt" }, Text = "budget 2026.xlsx", App = "Explorer", When = now.AddHours(-2) },
            new() { Kind = ClipKind.Text, Text = "for (int i = 0; i < rows.Count; i++)\n{\n    rows[i].Height = 40;\n}", App = "Editor", When = now.AddDays(-1) },
        });
    }
}
