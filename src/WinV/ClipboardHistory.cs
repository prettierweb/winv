using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WinV;

public enum ClipKind { Text, Image, Files }

public sealed class ClipItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ClipKind Kind { get; set; }
    public string Text { get; set; } = "";
    public List<string> Files { get; set; } = new();
    public string App { get; set; } = "";
    public DateTime When { get; set; } = DateTime.Now;
    public bool Pinned { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    public string ImagePath => Path.Combine(ClipboardHistory.ImageDir, Id + ".png");

    public string Title => Kind switch
    {
        ClipKind.Image => $"Image, {Width} × {Height}",
        ClipKind.Files => Files.Count == 1 ? Path.GetFileName(Files[0]) : $"{Files.Count} files: {string.Join(", ", Files.Take(3).Select(Path.GetFileName))}",
        _ => FirstLine(Text),
    };

    static string FirstLine(string text)
    {
        var line = text.TrimStart().Split('\n')[0].Trim();
        return line.Length > 160 ? line[..160] : line;
    }
}

// Everything copied, text, pictures and files, kept on disk so it outlasts a restart.
// Password managers mark what they copy as private; that is never kept.
public static class ClipboardHistory
{
    const int Keep = 300;
    // pictures take the room: the newest 60, and no more than 150 MB of them; pinned ones always stay
    const int KeepImages = 60;
    const long ImageBytes = 150L * 1024 * 1024;
    const int MaxText = 200_000;

    public static readonly string ImageDir = Path.Combine(Store.Dir, "clips");
    static readonly string FilePath = Path.Combine(Store.Dir, "clips.json");
    static List<ClipItem> items = new();
    static HwndSource? listener;
    static bool enabled;
    static readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public static IReadOnlyList<ClipItem> Items => items;
    static DateTime ignoreUntil;

    public static void Start(bool on)
    {
        enabled = on;
        if (!on || listener != null) return;
        try { if (File.Exists(FilePath)) items = JsonSerializer.Deserialize<List<ClipItem>>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex)
        {
            // keep the unreadable file, so starting fresh never overwrites pinned clips for good
            Log.Error(ex);
            try { File.Copy(FilePath, FilePath + ".bad", true); } catch { }
        }
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); Save(); };
        // a message-only window: it exists to be told when the clipboard changes
        listener = new HwndSource(new HwndSourceParameters("WinV clipboard") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0 });
        listener.AddHook(Hook);
        AddClipboardFormatListener(listener.Handle);
        Trim();
        // pictures left behind by clips that are gone
        var known = items.Where(i => i.Kind == ClipKind.Image).Select(i => i.ImagePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Task.Run(() =>
        {
            try { foreach (var f in Directory.EnumerateFiles(ImageDir, "*.png")) if (!known.Contains(f)) File.Delete(f); }
            catch (Exception) { }
        });
    }

    static void Trim()
    {
        foreach (var old in items.Where(i => !i.Pinned).Skip(Keep).ToList()) Forget(old);
        long bytes = 0;
        int count = 0;
        foreach (var img in items.Where(i => i.Kind == ClipKind.Image && !i.Pinned).ToList())
        {
            long size = 0;
            try { size = new FileInfo(img.ImagePath).Length; } catch (Exception) { }
            bytes += size; count++;
            if (count > KeepImages || bytes > ImageBytes) Forget(img);
        }
    }

    static IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE && enabled)
            // let the app that copied finish writing before reading
            Application.Current.Dispatcher.BeginInvoke(Capture, DispatcherPriority.Background);
        return IntPtr.Zero;
    }

    static void Capture()
    {
        try
        {
            // our own paste puts the item back; it was already moved to the top
            if (DateTime.UtcNow < ignoreUntil || Private()) return;
            var app = Owner();
            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList().Cast<string>().ToList();
                if (files.Count > 0) Add(new ClipItem { Kind = ClipKind.Files, Files = files, Text = string.Join("\n", files), App = app });
            }
            else if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText();
                if (text.Trim().Length > 0 && text.Length <= MaxText) Add(new ClipItem { Kind = ClipKind.Text, Text = text, App = app });
            }
            else if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
            {
                var copy = new WriteableBitmap(image);
                copy.Freeze();
                var item = new ClipItem { Kind = ClipKind.Image, App = app, Width = copy.PixelWidth, Height = copy.PixelHeight };
                Directory.CreateDirectory(ImageDir);
                var path = item.ImagePath;
                Task.Run(() =>
                {
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(copy));
                    using var stream = File.Create(path);
                    png.Save(stream);
                }).ContinueWith(_ => Application.Current.Dispatcher.BeginInvoke(() => Add(item)));
            }
        }
        catch (Exception ex) { Log.Note("clipboard read failed: " + ex.Message); }
    }

    static void Add(ClipItem item)
    {
        // copying something again brings it back to the top rather than listing it twice
        var same = items.FirstOrDefault(i => i.Kind == item.Kind && i.Kind != ClipKind.Image && i.Text == item.Text);
        if (same != null)
        {
            items.Remove(same);
            same.When = DateTime.Now;
            if (item.App.Length > 0) same.App = item.App;
            items.Insert(0, same);
        }
        else items.Insert(0, item);
        Trim();
        saveTimer.Stop();
        saveTimer.Start();
    }

    // Dev lever: sample items in memory only, for renders; nothing is written.
    internal static void Sample(IEnumerable<ClipItem> samples)
    {
        foreach (var c in samples.Reverse()) items.Insert(0, c);
    }

    public static void Forget(ClipItem item)
    {
        items.Remove(item);
        if (item.Kind == ClipKind.Image) try { File.Delete(item.ImagePath); } catch (Exception) { }
        saveTimer.Stop();
        saveTimer.Start();
    }

    public static void Clear()
    {
        foreach (var item in items.Where(i => !i.Pinned).ToList()) Forget(item);
        Save();
    }

    public static void TogglePin(ClipItem item)
    {
        item.Pinned = !item.Pinned;
        Save();
    }

    // on quit: anything still waiting on the save timer
    public static void Flush() { if (saveTimer.IsEnabled) { saveTimer.Stop(); Save(); } }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Store.Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items));
            File.Move(tmp, FilePath, overwrite: true); // whole or not at all
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    // Put an item back on the clipboard.
    public static bool Copy(ClipItem item, bool plain = false)
    {
        items.Remove(item);
        item.When = DateTime.Now;
        items.Insert(0, item);
        saveTimer.Stop();
        saveTimer.Start();
        ignoreUntil = DateTime.UtcNow.AddMilliseconds(600);
        try
        {
            switch (item.Kind)
            {
                case ClipKind.Image when File.Exists(item.ImagePath):
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.UriSource = new Uri(item.ImagePath);
                    image.EndInit();
                    Clipboard.SetImage(image);
                    break;
                case ClipKind.Files when !plain:
                    var list = new StringCollection();
                    list.AddRange(item.Files.ToArray());
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            Clipboard.SetFileDropList(list);
                            var now = Clipboard.GetFileDropList();
                            if (now.Count == list.Count && now.Cast<string>().SequenceEqual(list.Cast<string>(), StringComparer.OrdinalIgnoreCase)) break;
                        }
                        catch (Exception ex) when (attempt < 5) { Log.Note("clipboard busy: " + ex.Message); }
                        if (attempt >= 5) throw new InvalidOperationException("the clipboard would not take the files");
                        System.Threading.Thread.Sleep(40);
                    }
                    break;
                default:
                    Clipboard.SetText(item.Text);
                    break;
            }
        }
        catch (Exception ex) { Log.Error(ex); return false; }
        return true;
    }

    // Back to the window you were in, then Ctrl+V as if you pressed it. Not when the clipboard refused the
    // copy: Ctrl+V would paste whatever was there before.
    public static void PasteInto(IntPtr window, ClipItem item, bool plain)
    {
        if (!Copy(item, plain)) return;
        if (window != IntPtr.Zero) SetForegroundWindow(window);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        int waited = 0;
        timer.Tick += (_, _) =>
        {
            bool held = (GetAsyncKeyState(0x10) & 0x8000) != 0 || (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0 || (GetAsyncKeyState(0x12) & 0x8000) != 0;
            if (held && waited++ < 20) return; // Shift, Win or Alt still down: wait (up to about 2 s)
            timer.Stop();
            var inputs = new[]
            {
                Key(VK_CONTROL, false), Key(VK_V, false), Key(VK_V, true), Key(VK_CONTROL, true),
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        };
        timer.Start();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    public static string Ago(DateTime when)
    {
        var span = DateTime.Now - when;
        if (span.TotalMinutes < 1) return "just now";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min ago";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} h ago";
        if (span.TotalDays < 7) return when.ToString("dddd");
        return when.ToString("d MMMM");
    }

    static bool Private()
    {
        if (IsClipboardFormatAvailable(RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"))) return true;
        // Windows' own history setting: the copier can ask to be left out
        uint can = RegisterClipboardFormat("CanIncludeInClipboardHistory");
        if (IsClipboardFormatAvailable(can) && Clipboard.GetData("CanIncludeInClipboardHistory") is MemoryStream s && s.Length >= 4)
        {
            var b = s.ToArray();
            if (BitConverter.ToInt32(b, 0) == 0) return true;
        }
        return false;
    }

    static string Owner()
    {
        var owner = GetClipboardOwner();
        if (owner == IntPtr.Zero) owner = GetForegroundWindow();
        GetWindowThreadProcessId(owner, out var pid);
        try
        {
            var exe = Process.GetProcessById((int)pid).MainModule?.FileName;
            if (exe == null) return "";
            return FileVersionInfo.GetVersionInfo(exe).FileDescription is { Length: > 0 } d ? d : Path.GetFileNameWithoutExtension(exe);
        }
        catch (Exception) { return ""; }
    }

    static INPUT Key(ushort vk, bool up) => new() { type = 1, ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 2u : 0u } };

    const int WM_CLIPBOARDUPDATE = 0x031D;
    const ushort VK_CONTROL = 0x11, VK_V = 0x56;

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; }

    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
