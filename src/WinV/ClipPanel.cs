using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using static WinV.Kit;

namespace WinV;

// Win+V: the clipboard history as a list on the left (1 to 9 paste) and the picked clip large on the right.
// Opens on the screen the mouse is on, pastes back into the window you were in.
public sealed class ClipPanel : Window
{
    static ClipPanel? open;
    static readonly string PrefsFile = Path.Combine(Store.Dir, "clip-panel.json");
    sealed class PanelPrefs { public bool HideSecrets { get; set; } public string Kind { get; set; } = "All"; }
    static PanelPrefs prefs = LoadPrefs();

    enum Kinds { All, Text, Links, Pictures, Files }
    Kinds kind = Kinds.All;
    static readonly int KindCount = Enum.GetValues<Kinds>().Length;
    IntPtr previous, hwnd;
    List<ClipItem> shown = new();
    int index;

    readonly TextBox box = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Bright, CaretBrush = Bright, FontSize = Big, VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBlock hint = Text("", Big, Quiet);
    readonly StackPanel kinds = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock secrets = Text("", Small, Quiet);
    readonly StackPanel list = new();
    readonly ScrollViewer listScroll;
    readonly Border preview = new() { Padding = new Thickness(G6) };
    readonly Border root;

    public static void Toggle()
    {
        if (open is { IsVisible: true }) { open.Hide(); return; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        open ??= new ClipPanel();
        open.ShowAt(GetForegroundWindow());
        Log.Note($"clip panel open in {clock.ElapsedMilliseconds} ms");
    }

    // Built and laid out once while nothing is happening, so the first Win+V is as quick as the rest.
    public static void Warm()
    {
        if (open != null) return;
        open = new ClipPanel();
        new WindowInteropHelper(open).EnsureHandle();
        open.Fill();
        var root = (FrameworkElement)open.Content;
        root.Measure(new Size(open.Width, open.Height));
        root.Arrange(new Rect(0, 0, open.Width, open.Height));
    }

    ClipPanel()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = Theme.Now.Width;
        Height = Theme.Now.Height;
        Background = Theme.Glass == 0 ? Ground : Brushes.Transparent;
        FontFamily = new FontFamily(Theme.Now.Font);
        Title = "Clipboard";

        var search = new Grid { Height = 52, Margin = new Thickness(G4, 0, G4, 0) };
        search.ColumnDefinitions.Add(new ColumnDefinition());
        search.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.Margin = new Thickness(2, 0, 0, 0);
        hint.IsHitTestVisible = false;
        search.Children.Add(hint);
        search.Children.Add(box);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(kinds);
        secrets.Margin = new Thickness(G6, 0, 0, 0);
        secrets.Cursor = Cursors.Hand;
        secrets.MouseLeftButtonUp += (_, _) => ToggleSecrets();
        right.Children.Add(secrets);
        Grid.SetColumn(right, 1);
        search.Children.Add(right);

        listScroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Padding = new Thickness(G2) };
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.Children.Add(new Border { Child = listScroll, BorderBrush = Kit.Rule, BorderThickness = new Thickness(0, 0, 1, 0) });
        Grid.SetColumn(preview, 1);
        body.Children.Add(preview);

        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(G4, G2, G4, G3) };
        foreach (var (k, what) in new[] { ("1-9", "paste"), ("Shift Enter", "plain text"), ("Ctrl P", "pin"), ("Shift Del", "forget"), ("Tab", "kinds"), ("Ctrl H", "secrets") })
        {
            foot.Children.Add(KeyCap(k));
            foot.Children.Add(new TextBlock { Text = what, FontSize = Small, Foreground = Soft, Margin = new Thickness(G1 + 2, 0, G4, 0), VerticalAlignment = VerticalAlignment.Center });
        }

        var stack = new DockPanel();
        DockPanel.SetDock(search, Dock.Top);
        stack.Children.Add(new Border { Child = search, BorderBrush = Kit.Rule, BorderThickness = new Thickness(0, 0, 0, 1) });
        DockPanel.SetDock(stack.Children[0], Dock.Top);
        var footBox = new Border { Child = foot, BorderBrush = Kit.Rule, BorderThickness = new Thickness(0, 1, 0, 0) };
        DockPanel.SetDock(footBox, Dock.Bottom);
        stack.Children.Add(footBox);
        stack.Children.Add(body);
        root = new Border { Child = stack, Background = Ground };
        Content = root;

        box.TextChanged += (_, _) => { if (quiet) return; index = box.Text.Length == 0 ? -1 : 0; Fill(); };
        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => { if (!peeking) Hide(); };
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            int on = Theme.Now.Dark ? 1 : 0, round = Theme.Now.Square ? 1 : 2, edge = Theme.EdgeRef; // one hairline
            DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));        // dark
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));     // rounded corners
            DwmSetWindowAttribute(hwnd, 34, ref edge, sizeof(int));      // quiet edge
            if (Theme.Glass is var glass and not 0)
            {
                // Windows draws the glass behind the whole window; Ground's own alpha is the tint over it
                DwmSetWindowAttribute(hwnd, 38, ref glass, sizeof(int));
                var m = new MARGINS { L = -1, R = -1, T = -1, B = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref m);
                if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target) target.BackgroundColor = Colors.Transparent;
            }
            SetWindowLongPtr(hwnd, -20, (IntPtr)((long)GetWindowLongPtr(hwnd, -20) | 0x80)); // a tool window: not in Alt+Tab
            Cloak(true);
        };
        // hidden means cloaked, so the next open never shows an empty frame before its first paint
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            Cloak(true);
            if (prefs.Kind != kind.ToString()) { prefs.Kind = kind.ToString(); SavePrefs(); }
        };
    }

    void Cloak(bool on)
    {
        if (hwnd == IntPtr.Zero) return;
        int v = on ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 13, ref v, sizeof(int)); // DWMWA_CLOAK
    }

    bool quiet; // set while ShowAt clears the box, so that does not rebuild the list again

    void ShowAt(IntPtr from)
    {
        previous = from;
        quiet = true;
        box.Text = "";
        quiet = false;
        kind = Enum.TryParse<Kinds>(prefs.Kind, out var last) ? last : Kinds.All; // the kind you were in last time
        index = -1; // Enter right away pastes the newest copy, not a pin
        Fill();
        // back at the top: the list keeps its place while hidden, and a list still scrolled from last time put
        // older clips under the pointer where the newest should be
        listScroll.ScrollToTop();
        // at the mouse: just below and to the right of the pointer, kept inside that screen's work area
        var (cx, cy, mon) = Screens.AtCursor();
        double s = mon.Scale;
        int w = (int)(Width * s), h = (int)(Height * s), gap = (int)(10 * s);
        int x = Math.Clamp(cx - w / 2, mon.Work.L + gap, mon.Work.R - w - gap);
        int y = cy + gap + h <= mon.Work.B ? cy + gap : Math.Max(mon.Work.T + gap, cy - gap - h);
        SetWindowPos(hwnd, new IntPtr(-1), x, y, w, h, 0x0010); // place it before it shows, no move after
        // content starts clear and a touch small; it is uncloaked only once WPF has painted it
        var grow = new ScaleTransform(0.97, 0.97, Width / 2, 0);
        var stack = (FrameworkElement)root.Child;
        stack.RenderTransform = grow;
        stack.Opacity = 0;
        Show();
        SetWindowPos(hwnd, new IntPtr(-1), x, y, w, h, 0x0040 | 0x0010);
        Activate();
        if (!peeking) box.Focus();
        int frames = 0;
        void Painted(object? _, EventArgs __)
        {
            if (++frames < 2) return;
            System.Windows.Media.CompositionTarget.Rendering -= Painted;
            Cloak(false);
            // the one motion: the clips settle in as the glass appears
            var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
            var time = TimeSpan.FromMilliseconds(170);
            stack.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1, time) { EasingFunction = ease });
            grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1, time) { EasingFunction = ease });
        }
        System.Windows.Media.CompositionTarget.Rendering += Painted;
    }

    // ---- what shows

    void Fill()
    {
        var q = box.Text.Trim();
        hint.Text = q.Length > 0 ? "" : $"Search {ClipboardHistory.Items.Count} clips";
        IEnumerable<ClipItem> all = ClipboardHistory.Items;
        all = kind switch
        {
            Kinds.Text => all.Where(c => c.Kind == ClipKind.Text),
            Kinds.Links => all.Where(IsLink),
            Kinds.Pictures => all.Where(c => c.Kind == ClipKind.Image),
            Kinds.Files => all.Where(c => c.Kind == ClipKind.Files),
            _ => all,
        };
        if (q.Length > 0)
            all = all.Where(c => (prefs.HideSecrets && LooksSecret(c) ? "" : c.Text + " " + c.Title + " " + c.App).Contains(q, StringComparison.OrdinalIgnoreCase));
        // pins first, then newest
        shown = all.Where(c => c.Pinned).Concat(all.Where(c => !c.Pinned)).Take(200).ToList();
        if (index < 0) index = Math.Max(0, shown.FindIndex(c => !c.Pinned));
        index = Math.Clamp(index, 0, Math.Max(0, shown.Count - 1));

        kinds.Children.Clear();
        foreach (var k in Enum.GetValues<Kinds>())
        {
            var word = Text(k.ToString(), Small, k == kind ? Bright : Quiet, strong: k == kind);
            word.Margin = new Thickness(G3, 0, 0, 0);
            word.Cursor = Cursors.Hand;
            var pick = k;
            word.MouseLeftButtonUp += (_, _) => { kind = pick; index = 0; Fill(); box.Focus(); };
            kinds.Children.Add(word);
        }
        secrets.Text = prefs.HideSecrets ? "Secrets hidden" : "Secrets shown";
        secrets.Foreground = prefs.HideSecrets ? Bright : Quiet;
        secrets.FontWeight = prefs.HideSecrets ? FontWeights.SemiBold : FontWeights.Normal;

        list.Children.Clear();
        string? group = null;
        int number = 0;
        // only the rows you can reach soon are built; arrowing further builds more
        int build = Math.Min(shown.Count, Math.Max(40, index + 20));
        for (int i = 0; i < build; i++)
        {
            var c = shown[i];
            var g = c.Pinned ? "Pinned" : c.When.Date == DateTime.Today ? "Today" : c.When.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : "Earlier";
            if (g != group)
            {
                group = g;
                list.Children.Add(new TextBlock { Text = g, FontSize = Small, Foreground = Quiet, Margin = new Thickness(G3, list.Children.Count == 0 ? G1 : G3, 0, G1) });
            }
            list.Children.Add(Row(c, i, !c.Pinned && number < 9 ? ++number : 0));
        }
        if (shown.Count == 0)
            list.Children.Add(new TextBlock { Text = ClipboardHistory.Items.Count == 0 ? "Nothing copied yet" : "Nothing matches", FontSize = Body, Foreground = Quiet, Margin = new Thickness(G3) });
        ShowPreview();
    }

    Border Row(ClipItem c, int i, int number)
    {
        var g = new Grid { Height = 40 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var n = new TextBlock { Text = number > 0 ? number.ToString() : "", FontSize = Small, Foreground = Off, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(n);
        if (c.Kind == ClipKind.Image && Thumb(c, 80) is { } img)
        {
            // at the end of the row, so every title starts in the same place
            var pic = new Image { Source = img, Width = 34, Height = 24, Stretch = Stretch.UniformToFill, Margin = new Thickness(G3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            pic.Clip = new RectangleGeometry(new Rect(0, 0, 34, 24), 3, 3);
            Grid.SetColumn(pic, 3);
            g.Children.Add(pic);
        }
        var title = new TextBlock { Text = Label(c), FontSize = Body, Foreground = i == index ? Bright : Soft, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (IsLink(c) && !(prefs.HideSecrets && LooksSecret(c)) && LinkUri(c) is { } u)
        {
            var (host, rest) = LinkParts(u);
            title.Text = null;
            title.Inlines.Add(new System.Windows.Documents.Run(host));
            if (rest.Length > 0) title.Inlines.Add(new System.Windows.Documents.Run("  " + rest) { Foreground = Quiet });
        }
        Grid.SetColumn(title, 2);
        g.Children.Add(title);
        var row = new Border { Child = g, CornerRadius = new CornerRadius(7), Padding = new Thickness(G3, 0, G3, 0), Background = i == index ? Picked : Brushes.Transparent, Cursor = Cursors.Hand };
        row.MouseEnter += (_, _) => { if (i != index) row.Background = Hover; };
        row.MouseLeave += (_, _) => { if (i != index) row.Background = Brushes.Transparent; };
        row.MouseLeftButtonUp += (_, e) => { if (e.ClickCount == 1) { index = i; Paste(false); } };
        if (c.Kind == ClipKind.Files && c.Files.Count > 0)
        {
            Point? from = null;
            row.PreviewMouseLeftButtonDown += (_, e) => from = e.GetPosition(row);
            row.MouseMove += (_, e) =>
            {
                if (from is not { } f || e.LeftButton != MouseButtonState.Pressed) { from = null; return; }
                var p = e.GetPosition(row);
                if (Math.Abs(p.X - f.X) + Math.Abs(p.Y - f.Y) < 8) return;
                from = null;
                var files = c.Files.Where(File.Exists).ToArray();
                if (files.Length == 0) return;
                try { DragDrop.DoDragDrop(row, new DataObject(DataFormats.FileDrop, files), DragDropEffects.Copy); } catch (Exception ex) { Log.Error(ex); }
            };
        }
        return row;
    }

    void ShowPreview()
    {
        if (shown.Count == 0) { preview.Child = null; return; }
        var c = shown[index];
        var dock = new DockPanel();
        var meta = Text(Meta(c), Small, Quiet);
        meta.Margin = new Thickness(0, G3, 0, G2);
        var acts = new StackPanel { Orientation = Orientation.Horizontal };
        void Act(string label, Action run, bool main = false)
        {
            var t = Text(label, Body, main ? Bright : Quiet, strong: main);
            t.Margin = new Thickness(0, 0, G4, 0);
            t.Cursor = Cursors.Hand;
            t.MouseLeftButtonUp += (_, _) => run();
            acts.Children.Add(t);
        }
        Act("Paste", () => Paste(false), main: true);
        if (IsLink(c) && LinkUri(c) is { } u) Act("Open", () => { Hide(); try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch (Exception ex) { Log.Error(ex); } });
        else if (c.Kind != ClipKind.Image) Act("Paste as plain text", () => Paste(true));
        Act(c.Pinned ? "Unpin" : "Pin", Pin);
        Act("Forget", Forget);
        DockPanel.SetDock(acts, Dock.Bottom);
        DockPanel.SetDock(meta, Dock.Bottom);
        dock.Children.Add(acts);
        dock.Children.Add(meta);

        UIElement big;
        if (prefs.HideSecrets && LooksSecret(c))
            big = new TextBlock { Text = "Hidden while secrets are hidden.\nCtrl+H shows them.", FontSize = Body, Foreground = Quiet, LineHeight = 20 };
        else if (c.Kind == ClipKind.Image && Thumb(c, 900) is { } img)
            big = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = new Image { Source = img, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top } };
        else if (c.Kind == ClipKind.Files)
        {
            var files = new StackPanel();
            foreach (var f in c.Files.Take(12))
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, G2) };
                var icon = new Image { Width = 24, Height = 24, Margin = new Thickness(0, 0, G3, 0) };
                ShellImages.Request(f, 48, bmp => Dispatcher.BeginInvoke(() => icon.Source = bmp));
                line.Children.Add(icon);
                line.Children.Add(new TextBlock { Text = Path.GetFileName(f), FontSize = Body, Foreground = Soft, VerticalAlignment = VerticalAlignment.Center });
                files.Children.Add(line);
            }
            if (c.Files.Count > 12) files.Children.Add(Text($"and {c.Files.Count - 12} more", Small, Quiet));
            big = files;
        }
        else if (IsLink(c) && LinkUri(c) is { } link)
        {
            // the page's own name once it's read (the site's name until then), and the whole link under it
            var (host, _) = LinkParts(link);
            var head = new TextBlock { Text = pageTitles.TryGetValue(link.AbsoluteUri, out var known) && known.Length > 0 ? known : host, FontSize = Big, Foreground = Bright, TextWrapping = TextWrapping.Wrap, LineHeight = 22 };
            var site = Text(host, Small, Quiet);
            site.Margin = new Thickness(0, G1, 0, 0);
            site.Visibility = head.Text == host ? Visibility.Collapsed : Visibility.Visible;
            var whole = new TextBlock { Text = link.AbsoluteUri, FontSize = Body, Foreground = Soft, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(0, G4, 0, 0) };
            var col = new StackPanel();
            col.Children.Add(head);
            col.Children.Add(site);
            col.Children.Add(whole);
            big = col;
            if (!pageTitles.ContainsKey(link.AbsoluteUri))
                _ = PageTitle(link).ContinueWith(t => Dispatcher.BeginInvoke(() => { if (t.Result is { Length: > 0 } name) { head.Text = name; site.Visibility = Visibility.Visible; } }));
        }
        else
        {
            bool code = c.Text.Contains('\n') && Regex.IsMatch(c.Text, @"[{};=<>]|^\s{2,}", RegexOptions.Multiline);
            var text = c.Text.Length > 6000 ? c.Text[..6000] : c.Text;
            big = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                Content = new TextBlock
                {
                    Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Soft, LineHeight = code ? 18 : 21,
                    FontSize = code ? 12.5 : Big, FontFamily = code ? new FontFamily(Theme.Now.CodeFont) : FontFamily,
                },
            };
        }
        dock.Children.Add(big);
        preview.Child = dock;
    }

    static string Label(ClipItem c) => prefs.HideSecrets && LooksSecret(c) ? "•••••••••••• hidden" : c.Kind switch
    {
        ClipKind.Image => $"Picture, {c.Width} by {c.Height}",
        ClipKind.Files when c.Files.Count == 0 => "Files",
        ClipKind.Files => c.Files.Count == 1 ? Path.GetFileName(c.Files[0]) : $"{Path.GetFileName(c.Files[0])} and {c.Files.Count - 1} more",
        _ => c.Title,
    };

    static string Meta(ClipItem c)
    {
        var what = c.Kind switch
        {
            ClipKind.Image => $"Picture, {c.Width} by {c.Height}",
            ClipKind.Files when c.Files.Count == 0 => "Files",
        ClipKind.Files => c.Files.Count == 1 ? "1 file" : $"{c.Files.Count} files",
            _ when IsLink(c) => "Link",
            _ => c.Text.Length < 1000 ? $"{c.Text.Length} characters" : $"{c.Text.Length / 1000.0:0.#}k characters",
        };
        return what + (c.App.Length > 0 ? ", from " + c.App : "") + ", " + ClipboardHistory.Ago(c.When);
    }

    static readonly Dictionary<Guid, BitmapSource> thumbs = new();
    static (Guid Id, BitmapSource Image)? lastBig;
    static BitmapSource? Thumb(ClipItem c, int width)
    {
        if (width <= 80 && thumbs.TryGetValue(c.Id, out var hit)) return hit;
        if (width > 80 && lastBig is { } last && last.Id == c.Id) return last.Image;
        if (!File.Exists(c.ImagePath)) return null;
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.DecodePixelWidth = width;
            b.UriSource = new Uri(c.ImagePath);
            b.EndInit();
            b.Freeze();
            if (width <= 80) thumbs[c.Id] = b; else lastBig = (c.Id, b);
            return b;
        }
        catch (Exception) { return null; }
    }

    // ---- links: a clip that is one web address

    static readonly Regex LinkText = new(@"^(https?://|www\.)\S+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static bool IsLink(ClipItem c) => c.Kind == ClipKind.Text && c.Text.Length < 4000 && LinkText.IsMatch(c.Text.Trim());

    static Uri? LinkUri(ClipItem c)
    {
        var t = c.Text.Trim();
        if (!t.StartsWith("http", StringComparison.OrdinalIgnoreCase)) t = "https://" + t;
        return Uri.TryCreate(t, UriKind.Absolute, out var u) ? u : null;
    }

    // "github.com" and "/you/project/pull/12": the site to read first, the rest quieter
    static (string Host, string Tail) LinkParts(Uri u)
    {
        var host = u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
        var rest = u.PathAndQuery == "/" ? "" : u.PathAndQuery.TrimEnd('/');
        try { rest = Uri.UnescapeDataString(rest); } catch { }
        return (host, rest);
    }

    // The page's <title>, read once when you look at the link and kept while the app runs. Links that look like
    // a one-time sign-in (a token, code or key in them) are never opened, since reading them could use them up.
    static readonly Dictionary<string, string> pageTitles = new();
    static readonly System.Net.Http.HttpClient web = MakeWeb();
    static System.Net.Http.HttpClient MakeWeb()
    {
        var h = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
        h.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        return h;
    }
    static readonly Regex OneTime = new(@"[?&#](token|code|key|auth|sig|signature|otp|magic|login|reset|invite|ticket)\w*=|/(reset|invite|magic|verify|confirm|activate|unsubscribe|login|signin|auth|token|otp|join)[\w-]*/[^/?#]{6,}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex TitleTag = new(@"<meta[^>]+property=[""']og:title[""'][^>]+content=[""']([^""']+)|<title[^>]*>([^<]+)</title>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static async System.Threading.Tasks.Task<string?> PageTitle(Uri u)
    {
        var key = u.AbsoluteUri;
        pageTitles[key] = "";
        if (OneTime.IsMatch(key)) return null;
        try
        {
            using var res = await web.GetAsync(u, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
            if (res.Content.Headers.ContentType?.MediaType is { } type && !type.Contains("html")) return null;
            await using var stream = await res.Content.ReadAsStreamAsync();
            var buf = new byte[256 * 1024];
            int got = 0, n;
            while (got < buf.Length && (n = await stream.ReadAsync(buf.AsMemory(got))) > 0) got += n;
            var html = System.Text.Encoding.UTF8.GetString(buf, 0, got);
            if (TitleTag.Match(html) is not { Success: true } m) return null;
            var name = System.Net.WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim();
            name = Regex.Replace(name, @"\s+", " ");
            pageTitles[key] = name;
            return name;
        }
        catch (Exception ex) { Log.Note("link title: " + ex.Message); return null; }
    }

    // ---- secrets: passwords, keys and tokens, masked while you share your screen

    static readonly Regex KnownKey = new(@"^(sk-|sk_live_|pk_live_|rk_live_|ghp_|gho_|ghu_|ghs_|github_pat_|glpat-|xox[abprs]-|AKIA|ASIA|AIza|ya29\.|eyJ[\w-]+\.[\w-]+\.|npm_|hf_|SG\.)", RegexOptions.Compiled);
    static readonly Regex Labelled = new(@"\b(password|passwd|pwd|passcode|secret|api[_ -]?key|token|private[_ -]?key)\b\s*[:=]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool LooksSecret(ClipItem c)
    {
        if (c.Kind != ClipKind.Text) return false;
        var t = c.Text.Trim();
        if (t.Length == 0) return false;
        if (t.Contains("-----BEGIN") && t.Contains("PRIVATE KEY")) return true;
        if (Labelled.IsMatch(t)) return true;
        if (t.Length < 8 || t.Length > 600 || t.Any(char.IsWhiteSpace)) return false;
        if (KnownKey.IsMatch(t)) return true;
        // one word with no spaces that is not a link, path, email or plain number, and mixes kinds of characters
        if (t.Contains("://") || t.Contains('\\') || t.Contains('/') || t.Contains('@') || t.All(char.IsDigit)) return false;
        bool upper = t.Any(char.IsUpper), lower = t.Any(char.IsLower), digit = t.Any(char.IsDigit), symbol = t.Any(ch => !char.IsLetterOrDigit(ch));
        int mix = (upper ? 1 : 0) + (lower ? 1 : 0) + (digit ? 1 : 0) + (symbol ? 1 : 0);
        return (t.Length >= 8 && mix >= 3 && digit) || (t.Length >= 24 && mix >= 2 && digit);
    }

    static void SavePrefs()
    {
        try { Directory.CreateDirectory(Store.Dir); File.WriteAllText(PrefsFile, JsonSerializer.Serialize(prefs)); } catch (Exception ex) { Log.Error(ex); }
    }

    void ToggleSecrets()
    {
        prefs.HideSecrets = !prefs.HideSecrets;
        SavePrefs();
        Fill();
        box.Focus();
    }

    static PanelPrefs LoadPrefs()
    {
        try { return JsonSerializer.Deserialize<PanelPrefs>(File.ReadAllText(PrefsFile)) ?? new(); }
        catch (Exception) { return new(); }
    }

    // ---- keys

    void OnKey(object sender, KeyEventArgs e)
    {
        if (peeking) { e.Handled = true; return; } // a key typed while a peek shows does nothing
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Escape: Hide(); break;
            case Key.Down: Move(1); break;
            case Key.Up: Move(-1); break;
            case Key.PageDown: Move(8); break;
            case Key.PageUp: Move(-8); break;
            case Key.Enter: Paste(shift); break;
            case Key.Tab: kind = (Kinds)(((int)kind + (shift ? KindCount - 1 : 1)) % KindCount); index = 0; Fill(); break;
            case Key.P when ctrl: Pin(); break;
            case Key.H when ctrl: ToggleSecrets(); break;
            case Key.Delete when shift: Forget(); break;
            case >= Key.D1 and <= Key.D9 when box.Text.Length == 0 && !ctrl:
            case >= Key.NumPad1 and <= Key.NumPad9 when box.Text.Length == 0 && !ctrl:
                int n = key >= Key.NumPad1 ? key - Key.NumPad1 + 1 : key - Key.D1 + 1;
                var unpinned = shown.Where(c => !c.Pinned).ToList();
                if (n <= unpinned.Count) { index = shown.IndexOf(unpinned[n - 1]); Paste(shift); }
                break;
            default: return;
        }
        e.Handled = true;
    }

    void Move(int by)
    {
        if (shown.Count == 0) return;
        index = Math.Clamp(index + by, 0, shown.Count - 1);
        Fill();
        // keep the picked row in view
        var rows = list.Children.OfType<Border>().ToList();
        if (index < rows.Count) rows[index].BringIntoView();
    }

    void Paste(bool plain)
    {
        if (shown.Count == 0) return;
        var c = shown[index];
        Hide();
        ClipboardHistory.PasteInto(previous, c, plain && c.Kind != ClipKind.Image);
    }

    void Pin()
    {
        if (shown.Count == 0) return;
        ClipboardHistory.TogglePin(shown[index]);
        Fill();
    }

    void Forget()
    {
        if (shown.Count == 0) return;
        ClipboardHistory.Forget(shown[index]);
        Fill();
    }

    static Border KeyCap(string k) => new()
    {
        BorderBrush = Kit.Rule, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = k, FontSize = 11, Foreground = Soft },
    };

    // ---- dev lever: the real window on screen with sample clips, deaf to keys and clicks; a picture of it
    // (glass and all) is saved when a file is named
    bool peeking;
    internal static void Peek(TimeSpan time, string? shot, Action done)
    {
        var w = new ClipPanel { peeking = true, IsHitTestVisible = false };
        w.ShowAt(IntPtr.Zero);
        double pad = 0;
        // WINV_BEHIND names a picture to stand behind the panel, so the glass has something to show
        if (Environment.GetEnvironmentVariable("WINV_BEHIND") is { Length: > 0 } picture && File.Exists(picture))
        {
            var behind = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                Left = w.Left - 60, Top = w.Top - 60, Width = w.Width + 120, Height = w.Height + 120,
                Background = new ImageBrush(new BitmapImage(new Uri(picture))) { Stretch = Stretch.UniformToFill },
            };
            behind.Show();
            w.Activate();
            w.Closed += (_, _) => behind.Close();
            pad = 60;
        }
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        clock.Tick += (_, _) =>
        {
            if (shot != null && GetWindowRect(w.hwnd, out var r))
            {
                int edge = (int)(pad * (r.R - r.L) / w.Width); // the picture behind, as a margin round the panel
                using var bmp = new System.Drawing.Bitmap(r.R - r.L + edge * 2, r.B - r.T + edge * 2);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.L - edge, r.T - edge, 0, 0, bmp.Size);
                bmp.Save(shot, System.Drawing.Imaging.ImageFormat.Png);
                shot = null;
            }
            clock.Interval = time;
            clock.Tick += (_, _) => { clock.Stop(); w.Close(); done(); };
        };
        clock.Start();
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

    // ---- dev lever: the panel with sample clips, drawn to a PNG without ever showing a window
    internal static void Render(string file, int pick)
    {
        var w = new ClipPanel();
        w.Fill();
        w.index = pick;
        w.Fill();
        var root = (FrameworkElement)w.Content;
        root.Measure(new Size(w.Width, w.Height));
        root.Arrange(new Rect(0, 0, w.Width, w.Height));
        root.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)w.Width, (int)w.Height, 96, 96, PixelFormats.Pbgra32);
        var ground = new DrawingVisual();
        using (var dc = ground.RenderOpen()) dc.DrawRectangle(Frozen(0xFF2A2C30), null, new Rect(0, 0, w.Width, w.Height));
        rtb.Render(ground);
        rtb.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(rtb));
        using var stream = File.Create(file);
        png.Save(stream);
        w.Close();
    }

    [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int L, R, T, B; }
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
}
