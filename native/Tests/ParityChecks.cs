using System.Security.Cryptography;

namespace MusicSync;

public static class ParityChecks
{

    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static void Reject(Action action, string message)
    {
        try { action(); } catch (InvalidDataException) { return; } catch (InvalidOperationException) { return; }
        throw new Exception(message);
    }
    public static Task Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "MusicSync-parity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var c = new Config();
            c.Navidrome.Url = "https://example.invalid";
            c.Source.Root = Path.Combine(root, "source");
            c.AppleMusic.MediaFolder = Path.Combine(root, "media");
            c.AppleMusic.ImportFolder = Path.Combine(root, "media", "import");
            c.Paths.Workspace = Path.Combine(root, "work");
            c.Paths.StateFile = Path.Combine(root, "state", "journal.json");
            foreach (string dir in new[] { c.Source.Root, c.AppleMusic.ImportFolder, c.Paths.Workspace, Path.GetDirectoryName(c.Paths.StateFile)! }) Directory.CreateDirectory(dir);
            void Save(Journal j) => j.Save(c);
            int Reconcile(Journal j, Snapshot s, List<Media> m) => new Matching(c).Reconcile(j, s, m);
            var track = new Track { Id = "one", Artist = "Artist", Album = "Album", Title = "Song", Path = "01 Song.flac", Duration = 100 };
            var snapshot = new Snapshot { Entries = [track] };
            var journal = Journal.Load(c);
            string output = Path.Combine(c.Paths.Workspace, "output.m4a");
            File.WriteAllText(output, "fixture audio");
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(output)));
            var song = new Song { Track = track, Stage = "TranscodeComplete", Output = output, OutputHash = hash };
            journal.Tracks.Add(track.Id, song); journal.LastSnapshot = snapshot;
            string occupied = Path.Combine(c.AppleMusic.ImportFolder, "01 Song.m4a");
            File.WriteAllText(occupied, "existing");
            Check(Imports.Submit(c, journal, song), "Synthetic submission failed.");
            Check(song.Import.EndsWith("01 Song (2).m4a") && File.ReadAllText(occupied) == "existing", "Collision overwrote existing file.");
            Reconcile(journal, snapshot, []);
            Check(song.Stage == "Unresolved" && !song.Eligible && File.Exists(song.Import), "Delayed handoff must remain pending.");
            var reloaded = Journal.Load(c);
            Check(reloaded.Tracks["one"].Stage == "Submitted", "Submitted intent was not durable.");
            Save(journal);
            Reject(() => Review.Exclude(c, ["one"], true), "Pending handoff was excluded.");
            Reject(() => Review.Restore(c, "one", "RESTORE"), "Intact pending handoff was restored.");
            string managed = Path.Combine(c.AppleMusic.MediaFolder, "renamed.m4a"); File.Copy(output, managed);
            var managedFile = new Media { Path = managed, Size = new FileInfo(managed).Length, Duration = 5 };
            var other = new Song { Track = new Track { Id = "two", Artist = "Artist", Album = "Album", Title = "Other", Duration = 100 }, Stage = "Submitted" };
            var matching = new Matching(c);
            Check(matching.CountMatches([song, other], [managedFile]) == 1 && song.Stage == "Unresolved" && !journal.CopyBehaviorValidated,
                "A partial batch may show a matching hash without committing a confirmation.");
            Reconcile(journal, snapshot, [managedFile]);
            Check(song.Stage == "Confirmed" && song.Destination == managed && journal.CopyBehaviorValidated, "Exact hash fallback did not confirm.");
            string second = Path.Combine(c.AppleMusic.MediaFolder, "duplicate.m4a"); File.Copy(output, second);
            song.Stage = "Submitted"; song.Destination = "";
            var duplicate = new Media { Path = second, Size = managedFile.Size, Duration = 5 };
            Check(matching.CountMatches([song], [managedFile, duplicate]) == 0, "Ambiguous copies do not finish the batch.");
            Reconcile(journal, snapshot, [managedFile, duplicate]);
            Check(song.Stage == "Ambiguous" && song.Candidates.Length == 2, "Identical managed copies must be ambiguous.");
            song.Stage = "Confirmed"; File.WriteAllText(song.Import, "changed");
            var warnings = new List<string>(); Imports.Cleanup(c, journal, warnings);
            Check(File.Exists(song.Import) && warnings.Count == 1 && !File.Exists(output) && File.Exists(managed), "Cleanup did not retain changed or managed files safely.");
            string renamed = Path.Combine(c.AppleMusic.ImportFolder, "renamed-pending.m4a");
            File.WriteAllText(renamed, "fixture audio");
            song.ImportRenameFrom = renamed; song.Import = Path.Combine(c.AppleMusic.ImportFolder, "absent.m4a"); song.Stage = "SubmissionInProgress";
            Imports.RecoverRename(c, song);
            Check(song.Import == renamed && song.ImportRenameFrom is null, "Interrupted rename was not recovered.");
            File.Delete(renamed); File.WriteAllText(output, "fixture audio"); song.Stage = "Unresolved"; song.Candidates = []; journal.LastSnapshot = snapshot; Save(journal);
            Review.Restore(c, "one", "RESTORE");
            Check(Journal.Load(c).Tracks["one"].Stage == "Eligible", "Explicit restore did not make the missing handoff eligible.");
            journal = Journal.Load(c); journal.Tracks["one"].Stage = "Failed"; Save(journal);
            Review.Exclude(c, ["one"], true);
            Check(Journal.Load(c).Tracks["one"].Excluded, "Failed track exclusion was not saved.");
            Review.Exclude(c, ["one"], false);
            Check(!Journal.Load(c).Tracks["one"].Excluded, "Excluded track was not restored.");
            c.Navidrome.Url = "https://different.invalid";
            Reject(() => Journal.Load(c), "Journal bound to a different server was accepted.");
            c.Navidrome.Url = "https://example.invalid";
            File.WriteAllText(c.Paths.StateFile, "broken");
            Reject(() => Journal.Load(c), "Corrupt journal was accepted.");
            File.Delete(c.Paths.StateFile); File.WriteAllText(c.Paths.StateFile + ".bak", "backup");
            Reject(() => Journal.Load(c), "Missing journal with backup was accepted.");
        }
        finally { Directory.Delete(root, true); }
        return Task.CompletedTask;
    }
}
