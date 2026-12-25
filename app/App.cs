using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

/// One save as shown on a card. The properties are bound in Window.xaml.
public class Entry : INotifyPropertyChanged
{
    public readonly SaveFile Save;
    readonly Action changed;
    bool ticked;

    public Entry(SaveFile save, SaveFile onPc, bool slotEmpty, Action changed)
    {
        Save = save;
        this.changed = changed;
        IsSame = SameSave(save, onPc);
        Replaces = onPc != null && !IsSame && Usable;
        Played = Usable ? string.Format("{0:0.0} hours \u00B7 {1}", save.Hours, save.SavedText) : save.Error;
        OnPc = !Usable ? "Can't be installed" : slotEmpty ? "PC slot is empty"
            : onPc == null ? "Not in this PC slot yet"
            : IsSame ? "Already on PC" : "Replaces: " + onPc.Summary;
        // Only tick saves for empty slots, so nothing is replaced and two playthroughs
        // don't end up sharing a slot unless the player asks for it.
        ticked = Usable && slotEmpty;
    }

    public static bool SameSave(SaveFile a, SaveFile b)
    {
        return a != null && b != null && a.Raw != null && b.Raw != null && a.Raw.SequenceEqual(b.Raw);
    }

    public bool IsAuto { get { return Save.IsAuto; } }
    public bool Usable { get { return Save.Error == null; } }
    public bool IsSame { get; private set; }
    public bool Replaces { get; private set; }
    public string Kind { get { return IsAuto ? "Autosave" : "Manual save"; } }
    public string LevelText { get { return Usable ? "Level " + Save.Level : ""; } }
    public string Played { get; private set; }
    public string OnPc { get; private set; }
    public string FullName { get { return Save.Label + ", " + LevelText + ", " + Played + ", " + OnPc; } }
    public bool Ticked
    {
        get { return ticked; }
        set
        {
            if (ticked == value) return;
            ticked = value;
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Ticked"));
            changed();
        }
    }
    public event PropertyChangedEventHandler PropertyChanged;
}

public class Card
{
    public string Title { get; set; }
    public ImageSource TitleImage { get; set; }
    public double TitleWidth { get; set; }
    public List<Entry> Entries { get; set; }
}

public class Layout : INotifyPropertyChanged
{
    int columns = 3;
    public int Columns
    {
        get { return columns; }
        set
        {
            if (columns == value) return;
            columns = value;
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Columns"));
        }
    }
    public event PropertyChangedEventHandler PropertyChanged;
}

/// The folders the player chose, kept between runs. Failing to keep them is harmless.
static class Remembered
{
    static string FilePath
    {
        get
        {
            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA")
                ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return System.IO.Path.Combine(local, "Solstice Saves", "folders.txt");
        }
    }

    static Dictionary<string, string> Read()
    {
        var folders = new Dictionary<string, string>();
        try
        {
            foreach (string line in File.ReadAllLines(FilePath))
            {
                int split = line.IndexOf('=');
                if (split > 0) folders[line.Substring(0, split)] = line.Substring(split + 1);
            }
        }
        catch (Exception) { }
        return folders;
    }

    /// Returns null if nothing was kept or the folder is gone.
    public static string Get(string key)
    {
        string folder;
        return Read().TryGetValue(key, out folder) && Directory.Exists(folder) ? folder : null;
    }

    public static void Set(string key, string folder)
    {
        try
        {
            var folders = Read();
            folders[key] = folder;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath));
            File.WriteAllLines(FilePath, folders.Select(f => f.Key + "=" + f.Value));
        }
        catch (Exception) { }
    }
}

public class App
{
    readonly Window window;
    readonly Layout layout = new Layout();
    List<Entry> entries = new List<Entry>();
    string switchFolder, pcFolder; // the Switch one can be a zip file
    bool pcHasSaves;
    string seen; // what was in the folders when the cards were filled
    Action onYes, onNo;
    IInputElement focusBefore;

    T Get<T>(string name) where T : class { return (T)window.FindName(name); }

    App(string switchFolder, string pcFolder)
    {
        this.switchFolder = switchFolder;
        this.pcFolder = pcFolder;
        var assembly = Assembly.GetExecutingAssembly();
        using (Stream xaml = assembly.GetManifestResourceStream("Window.xaml"))
            window = (Window)XamlReader.Load(xaml);
        window.DataContext = layout;

        Get<Button>("SwitchBrowse").Click += (s, e) => Browse(true);
        Get<Button>("PcBrowse").Click += (s, e) => Browse(false);
        Get<Button>("Restore").Click += (s, e) => ChooseBackup();
        Get<Button>("TickAll").Click += (s, e) => { foreach (Entry x in entries) x.Ticked = x.Usable && !x.IsSame; };
        Get<Button>("ClearAll").Click += (s, e) => { foreach (Entry x in entries) x.Ticked = false; };
        Get<Button>("Install").Click += (s, e) => InstallSelected();
        Get<Button>("AskYes").Click += (s, e) => CloseMessage(onYes);
        Get<Button>("AskNo").Click += (s, e) => CloseMessage(onNo);
        // Ctrl+click can leave the list with nothing selected.
        Get<ListBox>("AskList").SelectionChanged += (s, e) =>
            Get<Button>("AskYes").IsEnabled = Get<ListBox>("AskList").SelectedItem != null;
        Get<ScrollViewer>("Scroller").SizeChanged += (s, e) =>
            layout.Columns = Math.Max(1, Math.Min(3, (int)(e.NewSize.Width / 300)));
        window.DragOver += (s, e) => {
            e.Effects = Dropped(e) == null ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        };
        window.Drop += (s, e) => {
            string folder = Dropped(e);
            if (folder == null) return;
            this.switchFolder = folder;
            // A zip is usually used once, so the remembered folder is kept.
            if (!Saves.IsZip(folder)) Remembered.Set("switch", folder);
            Reload();
        };
        window.Activated += (s, e) => RefreshIfChanged();
        window.SourceInitialized += (s, e) => DarkTitleBar();
        DrawStars();
        ShowPixelText("Heading", "Solstice Saves", 2.4);
        window.Width = Math.Min(window.Width, SystemParameters.WorkArea.Width);
        window.Height = Math.Min(900, SystemParameters.WorkArea.Height);
        Get<Image>("Sea").Source = PixelArt.Sea();
        Reload();
    }

    /// The folder or zip file being dropped, or null if it isn't one.
    string Dropped(DragEventArgs e)
    {
        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        bool open = Get<Grid>("Overlay").Visibility == Visibility.Visible;
        return !open && paths != null && paths.Length == 1
            && (Directory.Exists(paths[0]) || Saves.IsZip(paths[0])) ? paths[0] : null;
    }

    // ---- saves ----

    void Browse(bool forSwitch)
    {
        string picked;
        try
        {
            picked = FolderPicker.Show(new WindowInteropHelper(window).Handle,
                forSwitch ? "Choose the folder with your Switch saves" : "Choose the PC game's save folder",
                forSwitch ? switchFolder : pcFolder);
        }
        catch (Exception e) { Tell("Couldn't open the folder picker", e.Message); return; }
        if (picked == null) return;
        // Picking the folder one level up is an easy mistake.
        string inside = System.IO.Path.Combine(picked, "Sea of Stars");
        if (forSwitch) switchFolder = picked;
        else pcFolder = Directory.Exists(inside) ? inside : picked;
        Remembered.Set(forSwitch ? "switch" : "pc", forSwitch ? switchFolder : pcFolder);
        Reload();
    }

    /// The player may have played or copied files since the cards were filled.
    void RefreshIfChanged()
    {
        if (Get<Grid>("Overlay").Visibility == Visibility.Visible || Look() == seen) return;
        var earlier = entries.ToDictionary(x => x.FullName, x => x.Ticked);
        Reload();
        foreach (Entry x in entries) // keep the choices that still mean the same
        {
            bool ticked;
            if (earlier.TryGetValue(x.FullName, out ticked)) x.Ticked = ticked;
        }
    }

    string Look() { return Look(switchFolder) + "|" + Look(pcFolder); }

    static string Look(string folder)
    {
        try
        {
            var files = Saves.IsZip(folder) ? new[] { new FileInfo(folder) } : new DirectoryInfo(folder).GetFiles();
            return string.Join("/", files
                .Select(f => f.Name + ":" + f.Length + ":" + f.LastWriteTimeUtc.Ticks));
        }
        catch (Exception) { return "none"; }
    }

    void Reload()
    {
        seen = Look();
        entries = new List<Entry>();
        string problem = null;
        try
        {
            if (!Directory.Exists(switchFolder) && !Saves.IsZip(switchFolder))
                problem = "Choose the folder with your Switch saves, or drop the folder or a zip of it here.";
            else if (!Directory.Exists(pcFolder) && !Saves.WillCreate(pcFolder))
                problem = "The PC save folder wasn't found. Click Change to choose it again.";
            else
            {
                var onPc = Saves.List(pcFolder, true).ToDictionary(s => s.Name);
                pcHasSaves = onPc.Count > 0;
                foreach (SaveFile s in Saves.List(switchFolder, false))
                {
                    SaveFile old;
                    onPc.TryGetValue(s.Name, out old);
                    entries.Add(new Entry(s, old, onPc.Values.All(x => x.Slot != s.Slot), UpdateStatus));
                }
                if (entries.Count == 0) problem = "There are no Switch saves there.";
            }
        }
        catch (Exception e) { problem = e.Message; }

        ShowPath("SwitchPath", switchFolder);
        ShowPath("PcPath", pcFolder);
        Get<ItemsControl>("Cards").ItemsSource = entries.GroupBy(x => x.Save.Slot)
            .Select(g => MakeCard("Slot " + (g.Key + 1), g.ToList())).ToList();
        var empty = Get<TextBlock>("Empty");
        empty.Text = problem ?? "";
        empty.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
        Get<Button>("Restore").IsEnabled = Directory.Exists(pcFolder) || Saves.WillCreate(pcFolder);
        Get<Button>("TickAll").IsEnabled = entries.Any(x => x.Usable && !x.IsSame);
        UpdateStatus();
    }

    void ShowPixelText(string name, string text, double zoom)
    {
        double width;
        var image = Get<Image>(name);
        image.Source = PixelArt.Text(text, zoom, Color.FromRgb(0xFF, 0xCB, 0x6B), out width);
        image.MaxWidth = width; // shrinks if the window is narrower
        System.Windows.Automation.AutomationProperties.SetName(image, text);
    }

    static Card MakeCard(string title, List<Entry> entries)
    {
        double width;
        ImageSource image = PixelArt.Text(title, 2, Color.FromRgb(0xFF, 0xF1, 0xC4), out width);
        return new Card { Title = title, TitleImage = image, TitleWidth = width, Entries = entries };
    }

    void ShowPath(string name, string path)
    {
        var text = Get<TextBlock>(name);
        text.Text = path == "" ? "Not chosen yet" : path;
        text.ToolTip = path == "" ? null : path;
    }

    void UpdateStatus()
    {
        int n = entries.Count(x => x.Ticked);
        Get<Button>("Install").IsEnabled = Get<Button>("ClearAll").IsEnabled = n > 0;
        Get<TextBlock>("Status").Text = entries.Count == 0 ? ""
            : n > 0 ? Count(n) + " selected." + (pcHasSaves ? " Your PC saves are backed up first."
                : Saves.WillCreate(pcFolder) ? " The PC save folder will be created." : "")
            : entries.All(x => x.IsSame) ? "All of these saves are already on PC."
            : "Select the saves you want on PC.";
    }

    static string Count(int n) { return n + (n == 1 ? " save" : " saves"); }

    void InstallSelected()
    {
        try
        {
            var chosen = entries.Where(x => x.Ticked).Select(x => x.Save).ToList();
            // Read again: the game may have saved since the cards were filled.
            var onPc = Saves.List(pcFolder, true).ToDictionary(s => s.Name);
            chosen.RemoveAll(s => onPc.ContainsKey(s.Name) && Entry.SameSave(s, onPc[s.Name]));
            if (chosen.Count == 0)
            {
                Reload();
                Tell("Already on PC", "The saves you selected are already there, so nothing was changed.");
                return;
            }
            var replaced = chosen.Where(s => onPc.ContainsKey(s.Name)).ToList();
            if (replaced.Count == 0) { Install(chosen); return; }
            Ask("Replace " + (replaced.Count == 1 ? "this PC save?" : "these PC saves?"),
                string.Join("\n", replaced.Select(s => s.Label + ": " + onPc[s.Name].Summary))
                    + "\n\nA backup is made first.",
                "Replace", () => Install(chosen), "Cancel", null);
        }
        catch (Exception e) { Failed(e); }
    }

    void Install(List<SaveFile> chosen)
    {
        try
        {
            string backup = Saves.Install(chosen, pcFolder);
            Finished(Count(chosen.Count) + " installed", backup);
        }
        catch (Exception e) { Failed(e); }
    }

    void Finished(string title, string backup)
    {
        Reload();
        Ask(title,
            "You can start the game now. If its store reports a cloud save conflict, choose the local files."
                + (backup == null ? "" : "\n\nYour earlier PC saves are in:\n" + backup),
            "Done", null, backup == null ? null : "Show backup", () => Process.Start("explorer.exe", "\"" + backup + "\""));
    }

    void Failed(Exception e, string title = "Not installed")
    {
        Reload();
        Tell(title, e.Message);
    }

    void ChooseBackup()
    {
        try
        {
            List<Backup> backups = Saves.Backups(pcFolder);
            if (backups.Count == 0)
            {
                Tell("No backups yet", "One is made each time you install over existing PC saves.");
                return;
            }
            var list = Get<ListBox>("AskList");
            Ask("Restore a backup",
                "Your PC saves will go back to how they were in the backup you choose."
                    + (Saves.List(pcFolder, true).Count > 0
                        ? " The saves on PC now are kept in a backup, so you can undo this." : ""),
                "Restore", () => Restore((Backup)list.SelectedItem), "Cancel", null);
            list.ItemsSource = backups;
            list.SelectedIndex = 0;
            list.Visibility = Visibility.Visible;
            window.UpdateLayout();
            ((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0)).Focus();
        }
        catch (Exception e) { Failed(e, "Couldn't list backups"); }
    }

    void Restore(Backup backup)
    {
        try { Finished("Backup restored", Saves.Restore(backup.Folder, pcFolder)); }
        catch (Exception e) { Failed(e, "Not restored"); }
    }

    // ---- messages inside the window ----

    void Tell(string title, string text) { Ask(title, text, "OK", null, null, null); }

    void Ask(string title, string text, string yes, Action yesAction, string no, Action noAction)
    {
        focusBefore = Keyboard.FocusedElement;
        onYes = yesAction;
        onNo = noAction;
        ShowPixelText("AskTitle", title, 2);
        Get<TextBlock>("AskText").Text = text;
        Get<ListBox>("AskList").Visibility = Visibility.Collapsed;
        Button yesButton = Get<Button>("AskYes"), noButton = Get<Button>("AskNo");
        yesButton.Content = yes;
        yesButton.IsEnabled = true;
        noButton.Content = no;
        noButton.Visibility = no == null ? Visibility.Collapsed : Visibility.Visible;
        // Escape only cancels a question; on a plain message it closes it.
        noButton.IsCancel = no == "Cancel";
        yesButton.IsCancel = !noButton.IsCancel;
        Get<Grid>("Main").IsEnabled = false;
        var overlay = Get<Grid>("Overlay");
        overlay.Visibility = Visibility.Visible;
        if (SystemParameters.ClientAreaAnimation)
            overlay.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        window.UpdateLayout();
        (noButton.IsCancel ? noButton : yesButton).Focus();
    }

    void CloseMessage(Action then)
    {
        Get<Grid>("Overlay").Visibility = Visibility.Collapsed;
        Get<Grid>("Main").IsEnabled = true;
        if (focusBefore != null) focusBefore.Focus();
        if (then == null) { RefreshIfChanged(); return; }
        try { then(); }
        catch (Exception e) { Tell("Something went wrong", e.Message); }
    }

    // ---- looks ----

    void DrawStars()
    {
        var sky = Get<Canvas>("Sky");
        var random = new Random(7);
        var tints = new[] { Colors.White, Color.FromRgb(0x9C, 0xCB, 0xFF), Color.FromRgb(0xFF, 0xE0, 0xA6) };
        for (int i = 0; i < 340; i++)
        {
            double size = random.Next(9) == 0 ? 4 : 2, y = random.NextDouble();
            var star = new Rectangle {
                Width = size, Height = size, Opacity = 0.25 + 0.65 * random.NextDouble() * (1 - 0.6 * y),
                Fill = new SolidColorBrush(tints[random.Next(tints.Length)]) };
            Canvas.SetLeft(star, random.Next(2600));
            Canvas.SetTop(star, y * y * 1500);
            sky.Children.Add(star);
            if (size == 4 && SystemParameters.ClientAreaAnimation)
                star.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(star.Opacity, 0.15,
                    TimeSpan.FromSeconds(1.5 + 2.5 * random.NextDouble())) {
                    AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    void DarkTitleBar()
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        int dark = 1, color = 0x2E0F0A; // 0x00BBGGRR, the top of the sky
        DwmSetWindowAttribute(handle, 20, ref dark, 4);  // unsupported versions just ignore these
        DwmSetWindowAttribute(handle, 35, ref color, 4);
    }

    // Optional arguments: Switch folder or zip, PC folder.
    [STAThread]
    static void Main(string[] args)
    {
        try
        {
            string beside = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Switch");
            var app = new App(args.Length > 0 ? args[0]
                    : Remembered.Get("switch") ?? (Directory.Exists(beside) ? beside : ""),
                args.Length > 1 ? args[1] : Remembered.Get("pc") ?? Saves.DefaultPcFolder);
            new Application().Run(app.window);
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, "Solstice Saves", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

/// Low-resolution pictures, meant to be shown enlarged with hard pixel edges.
static class PixelArt
{
    /// Draws text without smoothing at a tiny size. "width" is how wide to show it so
    /// that every pixel of it covers a whole number of screen pixels.
    public static ImageSource Text(string text, double zoom, Color color, out double width)
    {
        double screen;
        using (var source = new HwndSource(new HwndSourceParameters()))
            screen = source.CompositionTarget.TransformToDevice.M11;
        var block = new TextBlock {
            Text = text, FontFamily = new FontFamily("Verdana"), FontWeight = FontWeights.Bold, FontSize = 11 };
        TextOptions.SetTextFormattingMode(block, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(block, TextRenderingMode.Aliased);
        block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        int w = (int)Math.Ceiling(block.DesiredSize.Width) + 1, h = (int)Math.Ceiling(block.DesiredSize.Height) + 1;
        block.Arrange(new Rect(0, 0, w, h));
        var drawn = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        drawn.Render(block);
        var ink = new int[w * h];
        drawn.CopyPixels(ink, w * 4, 0);
        // Recolor, with a one-pixel drop shadow down and to the right.
        var result = new int[w * h];
        for (int i = 0; i < ink.Length; i++)
        {
            bool shadow = i > w && i % w > 0 && (uint)ink[i - w - 1] >> 24 > 127;
            if ((uint)ink[i] >> 24 > 127) result[i] = Argb(color);
            else if (shadow) result[i] = Argb(Color.FromRgb(0x07, 0x0A, 0x22));
        }
        width = w * Math.Max(1, Math.Round(zoom * screen)) / screen;
        return Picture(result, w, h);
    }

    /// Dark islands on the horizon and a calm sea with glints of light.
    public static ImageSource Sea()
    {
        const int w = 640, h = 60, horizon = 26;
        var px = new int[w * h];
        var random = new Random(11);
        for (int x = 0; x < w; x++)
        {
            double far = 9 + 5 * Math.Sin(x / 31.0) + 3 * Math.Sin(x / 11.0 + 1);
            double near = 6 * Math.Sin(x / 47.0 + 2) + 4 * Math.Sin(x / 9.0) + 2 * Math.Sin(x / 4.0);
            for (int y = 0; y < horizon; y++)
                if (horizon - y <= near) px[y * w + x] = Argb(Color.FromRgb(0x1B, 0x18, 0x48));
                else if (horizon - y <= far) px[y * w + x] = Argb(Color.FromRgb(0x3A, 0x2A, 0x68));
            for (int y = horizon; y < h; y++)
                px[y * w + x] = Argb(y - horizon < 3 ? Color.FromRgb(0x2A, 0x2F, 0x78)
                    : y - horizon < 11 ? Color.FromRgb(0x1C, 0x23, 0x60) : Color.FromRgb(0x12, 0x18, 0x48));
        }
        for (int i = 0; i < 260; i++)
        {
            int y = horizon + random.Next(h - horizon), length = 2 + random.Next(4 + (y - horizon) / 3);
            int start = random.Next(w - length);
            Color glint = random.Next(5) == 0 ? Color.FromRgb(0x6A, 0x5A, 0x8E) : Color.FromRgb(0x33, 0x40, 0x8C);
            for (int x = start; x < start + length; x++) px[y * w + x] = Argb(glint);
        }
        return Picture(px, w, h);
    }

    static int Argb(Color c) { return c.A << 24 | c.R << 16 | c.G << 8 | c.B; }

    static ImageSource Picture(int[] pixels, int w, int h)
    {
        var picture = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        picture.Freeze();
        return picture;
    }
}

/// The modern Windows folder picker, which .NET Framework doesn't expose.
static class FolderPicker
{
    [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
    class FileOpenDialog { }

    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(uint count, IntPtr types);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IntPtr events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IShellItem item);
        void SetFolder(IShellItem item);
        void GetFolder(out IShellItem item);
        void GetCurrentSelection(out IShellItem item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetResult(out IShellItem item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid id, out IntPtr result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, out IShellItem item);

    const int Cancelled = unchecked((int)0x800704C7);
    const uint PickFolders = 0x20, FileSystemOnly = 0x40, FileSystemPath = 0x80058000;

    public static string Show(IntPtr owner, string title, string start)
    {
        var dialog = (IFileDialog)new FileOpenDialog();
        uint options;
        dialog.GetOptions(out options);
        dialog.SetOptions(options | PickFolders | FileSystemOnly);
        dialog.SetTitle(title);
        IShellItem item;
        if (Directory.Exists(start))
        {
            Guid id = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName(System.IO.Path.GetFullPath(start), IntPtr.Zero, ref id, out item);
            dialog.SetFolder(item);
        }
        int result = dialog.Show(owner);
        if (result == Cancelled) return null;
        Marshal.ThrowExceptionForHR(result);
        dialog.GetResult(out item);
        string path;
        item.GetDisplayName(FileSystemPath, out path);
        return path;
    }
}
