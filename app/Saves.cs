// Reading, checking and installing Sea of Stars saves.
//
// Both platforms store a save as a LEB128 length followed by that many bytes of
// UTF-8 JSON. The PC version adds ".sos" and keeps an index of which files exist.
// Save data is copied unchanged, including an old "saveVersion": the PC game
// upgrades old saves on load, and skips part of that if the version says 4+.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

public class SaveException : Exception
{
    public SaveException(string message) : base(message) { }
}

public class SaveFile
{
    public string Name;      // file name without ".sos", as listed in the index
    public int Slot;
    public bool IsAuto;
    public byte[] Raw;
    public int Level;
    public double Hours;
    public DateTime Saved;
    public string Error;     // set when the file can't be used

    // The game numbers its slots from 1, the files from 0.
    public string Label { get { return "Slot " + (Slot + 1) + (IsAuto ? " autosave" : ""); } }

    // Invariant, because some regions' calendars would show another year.
    public string SavedText
    {
        get { return Saved.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture); }
    }

    public string Summary
    {
        get
        {
            return Error != null ? "Unreadable save"
                : string.Format("Level {0}, {1:0.0} h, {2}", Level, Hours, SavedText);
        }
    }
}

/// One backup folder. The properties are bound in Window.xaml.
public class Backup
{
    public string Folder { get; private set; }
    public List<SaveFile> Saves { get; private set; }
    public string Title { get; private set; }
    public string Detail { get; private set; }
    public string FullName { get { return Title + ", " + Detail; } }

    public Backup(string folder, string stamp, List<SaveFile> saves)
    {
        Folder = folder;
        Saves = saves;
        DateTime made;
        Title = stamp.Length >= 17 && DateTime.TryParseExact(stamp.Substring(0, 17), "yyyy-MM-dd HHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out made)
            ? made.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + stamp.Substring(17) : stamp;
        SaveFile newest = saves.Where(s => s.Error == null).OrderByDescending(s => s.Saved).FirstOrDefault();
        int bad = saves.Count(s => s.Error != null);
        Detail = saves.Count + (saves.Count == 1 ? " save" : " saves")
            + (bad > 0 ? ", " + bad + " unreadable" : "")
            + (newest == null ? "" : ". Newest: " + newest.Label + ", level " + newest.Level
                + ", " + newest.Hours.ToString("0.0") + " h");
    }
}

public static class Saves
{
    const string Index = "SOS_SaveDataIndex";
    const int TempSlot = 99; // the game's own scratch slot
    static readonly Regex SlotName = new Regex(@"^(Autosave_)?SOS_SaveSlot(0|[1-9][0-9]{0,3})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly string[] Required = {
        "partyProgressData", "characterData", "checkpointData",
        "progressionSaveData", "currentParty", "mainCharacter" };

    public static string DefaultPcFolder
    {
        get
        {
            string user = Environment.GetEnvironmentVariable("USERPROFILE")
                ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(user, @"AppData\LocalLow\Sabotage Studio\Sea of Stars");
        }
    }

    /// True for the game's usual save folder if it isn't there yet. Installing makes it,
    /// so the player doesn't have to start the game first.
    public static bool WillCreate(string pcFolder)
    {
        return !Directory.Exists(pcFolder)
            && pcFolder.TrimEnd('\\').Equals(DefaultPcFolder, StringComparison.OrdinalIgnoreCase);
    }

    public static byte[] Decode(byte[] raw)
    {
        long size = 0;
        for (int i = 0; i < raw.Length && i < 5; i++)
        {
            size |= (long)(raw[i] & 0x7F) << (7 * i);
            if (raw[i] >= 0x80) continue;
            if (raw.Length - i - 1 != size)
                throw new SaveException("The file is damaged or incomplete.");
            return raw.Skip(i + 1).ToArray();
        }
        throw new SaveException("This isn't a Sea of Stars save.");
    }

    public static byte[] Encode(byte[] body)
    {
        var bytes = new List<byte>();
        int size = body.Length;
        for (; size >= 0x80; size >>= 7) bytes.Add((byte)(size & 0x7F | 0x80));
        bytes.Add((byte)size);
        bytes.AddRange(body);
        return bytes.ToArray();
    }

    /// A save's name with the game's capitals, since Windows treats any capitals as the same file.
    static string GameName(string name)
    {
        Match m = SlotName.Match(name);
        return !m.Success ? name : (m.Groups[1].Success ? "Autosave_" : "") + "SOS_SaveSlot" + m.Groups[2].Value;
    }

    /// Switch saves can be in a folder or a zip file.
    public static bool IsZip(string path)
    {
        return path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(path);
    }

    /// Lists the saves in a folder. Switch files have no extension, PC files ".sos".
    /// Switch saves can also be listed from a zip file.
    public static List<SaveFile> List(string folder, bool pc)
    {
        if (!pc && IsZip(folder)) return ListZip(folder);
        if (pc && WillCreate(folder)) return new List<SaveFile>();
        var found = new List<SaveFile>();
        foreach (string path in Directory.GetFiles(folder))
        {
            string name = Path.GetFileName(path);
            if (pc)
            {
                if (!name.EndsWith(".sos", StringComparison.OrdinalIgnoreCase)) continue;
                name = name.Substring(0, name.Length - 4);
            }
            if (IsSave(name)) found.Add(Read(name, () => File.ReadAllBytes(path)));
        }
        return Sorted(found);
    }

    /// Reads the saves without unpacking anything to disk.
    static List<SaveFile> ListZip(string path)
    {
        try
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
            {
                // They may be in a folder inside the zip.
                var folders = zip.Entries.Where(e => IsSave(NameInZip(e)))
                    .GroupBy(e => e.FullName.Substring(0, e.FullName.Length - NameInZip(e).Length)).ToList();
                if (folders.Count > 1)
                    throw new SaveException("That zip has saves in more than one folder. "
                        + "Extract it, then drop the folder you want here.");
                return Sorted(folders.SelectMany(f => f).GroupBy(e => GameName(NameInZip(e)))
                    .Select(same => Read(same.Key, () => ReadEntry(same.First()))));
            }
        }
        catch (InvalidDataException)
        {
            throw new SaveException("That zip file can't be opened. It may be damaged.");
        }
    }

    // Some programs write "\\" between folders instead of "/".
    static string NameInZip(ZipArchiveEntry entry)
    {
        return entry.FullName.Substring(entry.FullName.LastIndexOfAny(new[] { '/', '\\' }) + 1);
    }

    static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        const int limit = 64 * 1024 * 1024; // far bigger than any save
        using (Stream from = entry.Open())
        using (var to = new MemoryStream())
        {
            var part = new byte[81920];
            for (int n; (n = from.Read(part, 0, part.Length)) > 0; to.Write(part, 0, n))
                if (to.Length > limit) throw new SaveException("The file is too big to be a save.");
            return to.ToArray();
        }
    }

    static bool IsSave(string name) { return SlotName.IsMatch(name) && !IsTemp(name); }

    static List<SaveFile> Sorted(IEnumerable<SaveFile> saves)
    {
        return saves.OrderBy(s => s.Slot).ThenBy(s => s.IsAuto).ToList();
    }

    static SaveFile Read(string name, Func<byte[]> read)
    {
        Match m = SlotName.Match(name);
        var save = new SaveFile {
            Name = GameName(name), Slot = int.Parse(m.Groups[2].Value), IsAuto = m.Groups[1].Success };
        try { Load(save, read()); }
        catch (SaveException e) { save.Error = e.Message; }
        catch (InvalidDataException) { save.Error = "The file is damaged or password-protected."; }
        catch (IOException e) { save.Error = e.Message; }
        catch (UnauthorizedAccessException e) { save.Error = e.Message; }
        return save;
    }

    static void Load(SaveFile save, byte[] raw)
    {
        save.Raw = raw;
        byte[] body = Decode(save.Raw);
        try
        {
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var data = json.Deserialize<Dictionary<string, object>>(
                new UTF8Encoding(false, true).GetString(body));
            string missing = Required.FirstOrDefault(k => !data.ContainsKey(k));
            if (missing != null)
                throw new SaveException("The save has no \"" + missing + "\" section.");
            if (Convert.ToInt32(data["slotIndex"]) != save.Slot)
                throw new SaveException("The file name doesn't match the slot stored inside it.");
            var party = (Dictionary<string, object>)data["partyProgressData"];
            var progress = (Dictionary<string, object>)data["progressionSaveData"];
            save.Level = Convert.ToInt32(party["currentLevel"]);
            save.Hours = Convert.ToDouble(progress["playTime"]) / 3600;
            save.Saved = new DateTime(Convert.ToInt64(data["timestamp"]));
        }
        catch (SaveException) { throw; }
        catch (Exception e)
        {
            throw new SaveException("The save data can't be read. (" + e.Message + ")");
        }
    }

    public static byte[] MakeIndex(IEnumerable<string> names)
    {
        var sorted = names.Select(n => SlotName.Match(n)).Where(m => m.Success)
            .OrderBy(m => int.Parse(m.Groups[2].Value) != TempSlot) // the game lists it first
            .ThenBy(m => int.Parse(m.Groups[2].Value)).ToList();
        Func<bool, string> join = auto => string.Join(",", sorted
            .Where(m => m.Groups[1].Success == auto).Select(m => "\"" + m.Value + "\""));
        return Encode(Encoding.UTF8.GetBytes("{\"saveSlotFiles\":[" + join(false)
            + "],\"autoSaveSlotFiles\":[" + join(true) + "]}"));
    }

    /// Copies the saves in. If the PC folder has saves already it is backed up first,
    /// and the backup's path is returned; otherwise returns null.
    public static string Install(ICollection<SaveFile> saves, string pcFolder)
    {
        if (saves.Count == 0 || saves.Any(s => s.Error != null))
            throw new SaveException("There are no usable saves to install.");
        pcFolder = CheckPcFolder(pcFolder);
        string backup = BackUp(pcFolder);
        Change(pcFolder, saves.ToDictionary(s => s.Name, s => s.Raw), new string[0], backup);
        return backup;
    }

    /// The backups made of a PC folder that have saves in them, newest first.
    public static List<Backup> Backups(string pcFolder)
    {
        int stamp = BackupStart(pcFolder).Length;
        return BackupFolders(pcFolder).AsParallel().AsOrdered() // reading every save takes a while
            .Select(d => new Backup(d, Path.GetFileName(d).Substring(stamp), ListBackup(d)))
            .Where(b => b.Saves.Count > 0).ToList();
    }

    /// A folder that can't be opened is left out, so it doesn't hide the other backups.
    static List<SaveFile> ListBackup(string folder)
    {
        try { return List(folder, true); }
        catch (IOException) { return new List<SaveFile>(); }
        catch (UnauthorizedAccessException) { return new List<SaveFile>(); }
    }

    static string BackupStart(string pcFolder)
    {
        return Path.GetFileName(Path.GetFullPath(pcFolder).TrimEnd('\\')) + " backup ";
    }

    static List<string> BackupFolders(string pcFolder)
    {
        string parent = Path.GetDirectoryName(Path.GetFullPath(pcFolder).TrimEnd('\\'));
        string start = BackupStart(pcFolder);
        if (!Directory.Exists(parent)) return new List<string>();
        return Directory.GetDirectories(parent)
            .Where(d => Path.GetFileName(d).StartsWith(start, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// Makes the PC saves the same as in a backup, removing saves the backup doesn't have.
    /// Other files are left alone. Like Install, returns the path of a backup of the earlier saves, or null.
    public static string Restore(string backupFolder, string pcFolder)
    {
        pcFolder = CheckPcFolder(pcFolder);
        var wanted = SlotFiles(backupFolder);
        if (!wanted.Keys.Any(n => !IsTemp(n)))
            throw new SaveException("That backup has no saves in it.");
        var current = SlotFiles(pcFolder);
        var extra = current.Keys.Where(n => !IsTemp(n) && !wanted.ContainsKey(n)).ToList();
        if (SameSaves(current, wanted))
            throw new SaveException("Your PC saves already match that backup, so nothing was changed.");
        string backup = BackUp(pcFolder);
        Change(pcFolder, wanted, extra, backup);
        return backup;
    }

    static bool SameSaves(Dictionary<string, byte[]> a, Dictionary<string, byte[]> b)
    {
        return a.Keys.Where(n => !IsTemp(n)).OrderBy(n => n).SequenceEqual(b.Keys.Where(n => !IsTemp(n)).OrderBy(n => n))
            && a.All(f => IsTemp(f.Key) || f.Value.SequenceEqual(b[f.Key]));
    }

    static bool IsTemp(string name) { return int.Parse(SlotName.Match(name).Groups[2].Value) == TempSlot; }

    static Dictionary<string, byte[]> SlotFiles(string folder)
    {
        return PcFiles(folder).Where(f => SlotName.IsMatch(f.Key))
            .ToDictionary(f => f.Key, f => File.ReadAllBytes(f.Value));
    }

    static string CheckPcFolder(string pcFolder)
    {
        bool create = WillCreate(pcFolder);
        if (!create && !Directory.Exists(pcFolder))
            throw new SaveException("The PC save folder wasn't found. Click Change to choose it again.");
        if (Process.GetProcessesByName("SeaOfStars").Length > 0)
            throw new SaveException("Sea of Stars is running. Close it, then try again.");
        pcFolder = Path.GetFullPath(pcFolder);
        if (Path.GetPathRoot(pcFolder) == pcFolder)
            throw new SaveException("That's the top of a drive, not the game's save folder.");
        if (create) Directory.CreateDirectory(pcFolder);
        return pcFolder.TrimEnd('\\');
    }

    /// Returns the backup that holds the current saves: an earlier one if it has exactly
    /// the same saves, otherwise a new one. Returns null if there are no saves.
    static string BackUp(string pcFolder)
    {
        if (List(pcFolder, true).Count == 0) return null;
        var current = SlotFiles(pcFolder);
        foreach (string old in BackupFolders(pcFolder))
        {
            try { if (SameSaves(current, SlotFiles(old))) return old; }
            catch (IOException) { } // can't be read, so don't rely on it
            catch (UnauthorizedAccessException) { }
        }
        string stem = pcFolder + " backup " + DateTime.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture);
        string backup = stem;
        for (int n = 2; Directory.Exists(backup); n++) backup = stem + " (" + n + ")";
        try { CopyFolder(pcFolder, backup); }
        catch (Exception e)
        {
            try { Directory.Delete(backup, true); } catch (Exception) { }
            throw new SaveException("The backup couldn't be made, so nothing was changed.\n\n" + e.Message);
        }
        return backup;
    }

    /// Writes and removes saves and updates the index, or puts everything back.
    static void Change(string pcFolder, Dictionary<string, byte[]> write, ICollection<string> remove, string backup)
    {
        Func<string, string> path = name => Path.Combine(pcFolder, name + ".sos");
        var before = new Dictionary<string, byte[]>(); // what to put back if a step fails
        try
        {
            foreach (var save in write) Replace(path(save.Key), save.Value, before);
            // Between the two, so the index never names a file that isn't there.
            Replace(path(Index), MakeIndex(PcFiles(pcFolder).Keys.Except(remove)), before);
            foreach (string name in remove)
            {
                before[path(name)] = File.ReadAllBytes(path(name));
                File.Delete(path(name));
            }
        }
        catch (Exception e)
        {
            if (Undo(before))
                throw new SaveException("The saves couldn't be written, so your PC saves were left as they were.\n\n"
                    + e.Message);
            throw new SaveException("This stopped partway: " + e.Message
                + (backup == null ? "" : "\n\nYour earlier PC saves are safe in:\n" + backup));
        }
    }

    static void Replace(string path, byte[] data, Dictionary<string, byte[]> before)
    {
        before[path] = File.Exists(path) ? File.ReadAllBytes(path) : null;
        Write(path, data);
    }

    static bool Undo(Dictionary<string, byte[]> before)
    {
        bool done = true;
        foreach (var file in before)
        {
            try
            {
                if (file.Value == null) File.Delete(file.Key);
                else if (!File.Exists(file.Key) || !File.ReadAllBytes(file.Key).SequenceEqual(file.Value)) Write(file.Key, file.Value);
            }
            catch (Exception) { done = false; }
        }
        return done;
    }

    static void Write(string path, byte[] data)
    {
        string temp = path + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); } // only still there if something failed
    }

    /// Paths of the ".sos" files by name. A "*.sos" search would also find ".sos_old".
    static Dictionary<string, string> PcFiles(string folder)
    {
        return Directory.GetFiles(folder)
            .Where(p => Path.GetExtension(p).Equals(".sos", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(p => GameName(Path.GetFileNameWithoutExtension(p)));
    }

    static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (string d in Directory.GetDirectories(from)) CopyFolder(d, Path.Combine(to, Path.GetFileName(d)));
    }
}
