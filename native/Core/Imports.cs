using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace MusicSync;

internal static class Imports
{
    internal static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static bool Intact(string? path, string? hash)
    {
        if (string.IsNullOrEmpty(hash) || !File.Exists(path)) return false;
        Paths.Safe(path);
        return Hash(path) == hash;
    }

    internal static void Check(string path, string root)
    {
        if (!Paths.Within(path, root)) throw new InvalidDataException("A journal path is outside its configured folder.");
        Paths.Safe(path);
    }

    internal static async Task<Process?> StartAsync(Config c, CancellationToken ct)
    {
        using var current = Process.GetCurrentProcess();
        Process? Running(out bool multiple)
        {
            var found = Process.GetProcessesByName(c.AppleMusic.ProcessName);
            var local = found.Where(p => p.SessionId == current.SessionId).ToList();
            multiple = local.Count > 1;
            var app = local.FirstOrDefault();
            foreach (var process in found)
                if (process != app) process.Dispose();
            return app;
        }
        using var existing = Running(out _);
        if (existing != null) return null;
        if (string.IsNullOrWhiteSpace(c.AppleMusic.LaunchTarget))
            throw new InvalidOperationException("Open Apple Music and try again. Your converted files are ready.");
        using var app = Process.Start(new ProcessStartInfo(c.AppleMusic.LaunchTarget) { UseShellExecute = true });
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(1000, ct);
            if (Running(out bool multiple) is not { } started) continue;
            // AppsFolder activation can return a shell process or no process at all.
            bool packaged = c.AppleMusic.LaunchTarget.StartsWith(@"shell:AppsFolder\AppleInc.AppleMusicWin_", StringComparison.OrdinalIgnoreCase)
                && started.ProcessName.Equals("AppleMusic", StringComparison.OrdinalIgnoreCase);
            if (!multiple && (started.Id == app?.Id || packaged))
            {
                try
                {
                    // Keep the process handle so a recycled PID cannot target a different window.
                    _ = started.SafeHandle;
                    return started;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            started.Dispose();
            return null;
        }
        throw new TimeoutException("Apple Music did not start. Nothing was submitted.");
    }

    internal static void Close(Process app, List<string> warnings)
    {
        try
        {
            if (app.HasExited || app.CloseMainWindow()) return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        warnings.Add("Imports verified, but Apple Music could not be closed. You can close it manually.");
    }

    static string NamedPath(Config c, Song r, string root, bool collisions)
    {
        string relative;
        if (c.Source.DownloadFromNavidrome || r.Source == "Navidrome")
        {
            string name = string.Join("_", r.Label.Split(Path.GetInvalidFileNameChars()));
            relative = $"Music-Sync - {name[..Math.Min(name.Length, 180)]}.m4a";
        }
        else
        {
            string source = string.IsNullOrEmpty(r.Source) ? Paths.Source(c, r.Track.Path) : r.Source;
            Check(source, c.Source.Root);
            relative = Path.ChangeExtension(Path.GetRelativePath(c.Source.Root, source), ".m4a");
        }
        string path = Paths.Full(Path.Combine(root, relative));
        Check(path, root);
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        string stem = Path.GetFileNameWithoutExtension(path);
        for (int n = 2; collisions && Path.Exists(path); n++)
            path = Path.Combine(dir, $"{stem} ({n}).m4a");
        return path;
    }

    internal static void RecoverRename(Config c, Song r)
    {
        if (r.ImportRenameFrom is not { } old) return;
        Check(old, c.AppleMusic.ImportFolder);
        Check(r.Import, c.AppleMusic.ImportFolder);
        if (File.Exists(old) && File.Exists(r.Import)) throw new IOException("Both sides of an interrupted rename exist. Inspect them before continuing.");
        if (File.Exists(old)) r.Import = old;
        if (File.Exists(r.Import) && !Intact(r.Import, r.OutputHash)) throw new IOException("A pending import changed during rename. Files retained.");
        r.ImportRenameFrom = null;
    }

    internal static bool Submit(Config c, Journal journal, Song r)
    {
        if (!r.Eligible || r.Stage != "TranscodeComplete") return false;
        Check(r.Output, c.Paths.Workspace);
        if (!Intact(r.Output, r.OutputHash))
        {
            r.Set("Failed", "Output changed before submission.");
            journal.Save(c);
            return false;
        }
        var destination = NamedPath(c, r, c.AppleMusic.ImportFolder, true);
        string parent = Directory.GetParent(c.AppleMusic.MediaFolder)?.FullName ?? throw new IOException("Cannot stage outside Apple Music.");
        var dir = Path.Combine(parent, ".Music-Sync-staging");
        Paths.Safe(dir);
        if (Paths.Within(dir, c.AppleMusic.MediaFolder) || StringComparer.OrdinalIgnoreCase.Equals(dir, c.AppleMusic.MediaFolder))
            throw new IOException("Cannot stage inside Apple Music.");
        Directory.CreateDirectory(dir);
        string staged = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".m4a");
        File.Copy(r.Output, staged, false);
        try
        {
            if (!Intact(staged, r.OutputHash)) throw new IOException("The staged copy failed verification.");
            r.Import = destination;
            r.Set("SubmissionInProgress");
            // The durable intent must survive a crash between the move and the receipt.
            journal.Save(c);
            try { File.Move(staged, destination); }
            catch (IOException)
            {
                r.Set("Unresolved", "Handoff interrupted. Verify the managed library before taking further action.");
                journal.Save(c);
                return false;
            }
            r.SubmittedUtc = DateTime.UtcNow.ToString("O");
            r.Set("Submitted");
            journal.Save(c);
            return true;
        }
        finally { File.Delete(staged); }
    }

    internal static void Cleanup(Config c, Journal state, List<string> warnings)
    {
        foreach (var r in state.Tracks.Values.Where(r => r.Stage == "Confirmed"))
        {
            void Remove(string? path, string hash, string root)
            {
                if (!File.Exists(path)) return;
                Check(path, root);
                if (!Intact(path, hash)) { warnings.Add("Changed file retained: " + path); return; }
                File.Delete(path);
            }
            if (state.CopyBehaviorValidated) Remove(r.Import, r.OutputHash, c.AppleMusic.ImportFolder);
            Remove(r.ManualImport, r.OutputHash, c.Paths.Workspace);
            Remove(r.Copy, r.CopyHash, c.Paths.Workspace);
            Remove(r.Output, r.OutputHash, c.Paths.Workspace);
            if (!string.IsNullOrEmpty(r.Copy) && Path.GetDirectoryName(r.Copy) is string dir &&
                Guid.TryParseExact(Path.GetFileName(dir), "N", out _) && Directory.Exists(dir))
            {
                Check(dir, c.Paths.Workspace);
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
        }
    }

    internal static string ManualCopy(Config c, Journal journal, Song song)
    {
        Check(song.Import, c.AppleMusic.ImportFolder);
        if (song.Stage != "Unresolved" || song.Candidates.Length > 0 || !Intact(song.Import, song.OutputHash))
            throw new InvalidOperationException("This handoff no longer has an intact pending file. Check Apple Music again.");
        var root = Path.Combine(c.Paths.Workspace, "manual-import");
        var path = NamedPath(c, song, root, false);
        if (!File.Exists(path)) File.Copy(song.Import, path, false);
        if (!Intact(path, song.OutputHash)) throw new IOException("A different manual copy exists. Inspect it first.");
        song.ManualImport = path;
        journal.Save(c);
        return path;
    }
}

public static class Review
{
    public static void Exclude(Config c, IEnumerable<string> ids, bool exclude)
    {
        using var guard = Journal.Lock(c);
        var state = Journal.Load(c);
        foreach (var id in ids)
        {
            var r = state.Tracks[id];
            if (exclude && (r.Stage != "Failed" || r.HandedOff)) throw new InvalidOperationException("Only failed tracks without a pending import can be excluded.");
            r.Excluded = exclude;
            r.UpdatedUtc = DateTime.UtcNow.ToString("O");
        }
        state.Save(c);
    }

    public static async Task ConfirmAsync(Config c, string id, string path)
    {
        using var guard = Journal.Lock(c);
        var journal = Journal.Load(c);
        var r = journal.Tracks[id];
        Imports.Check(path, c.AppleMusic.MediaFolder);
        if (Paths.Within(path, c.AppleMusic.ImportFolder) || !r.Candidates.Contains(path) ||
            r.Stage is not ("Ambiguous" or "Review") || r.Excluded) throw new InvalidOperationException("Refresh matches and try again.");
        Media m = await Audio.ProbeAsync(c, path, default);
        var match = new Matching(c).Find(r.Track, [m]);
        if (match.Candidates.Count != 1 && !(r.HandedOff && Imports.Intact(path, r.OutputHash)))
            throw new InvalidOperationException("This file no longer matches. Check Apple Music again.");
        r.Confirm(m, "ExplicitDesktopReview");
        if (r.HandedOff) journal.CopyBehaviorValidated = true;
        journal.Save(c);
    }

    public static string PrepareManual(Config c, string id)
    {
        using var guard = Journal.Lock(c);
        var journal = Journal.Load(c);
        return Imports.ManualCopy(c, journal, journal.Tracks[id]);
    }

    public static void Restore(Config c, string id, string confirmation)
    {
        using var guard = Journal.Lock(c);
        var journal = Journal.Load(c);
        var r = journal.Tracks[id];
        Imports.Check(r.Import, c.AppleMusic.ImportFolder);
        Imports.Check(r.Output, c.Paths.Workspace);
        if (confirmation != "RESTORE" || r.Stage != "Unresolved" || r.Candidates.Length > 0 ||
            File.Exists(r.Import) || !journal.Current().Contains(r) || !Imports.Intact(r.Output, r.OutputHash))
            throw new InvalidOperationException("Cannot restore this submission. Refresh matches first.");
        r.Extra["PreviousSubmission"] = JsonSerializer.SerializeToElement(new { r.Import, r.SubmittedUtc });
        r.Import = r.SubmittedUtc = "";
        r.Set("Eligible", "Restoration requested. Recheck the library before submitting.");
        journal.Save(c);
    }
}
