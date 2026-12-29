using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicSync;

public sealed class Matching(Config c)
{
    public string Normalize(string? text, bool artist = false)
    {
        string s = text ?? "";
        if (artist) s = Regex.Replace(s, @"\s*[,;]\s*", ", ");
        s = s.Normalize(Enum.Parse<NormalizationForm>(c.Matching.UnicodeNormalization, true)).Trim();
        if (c.Matching.CollapseWhitespace) s = Regex.Replace(s, @"\s+", " ");
        return c.Matching.IgnoreCase ? s.ToUpperInvariant() : s;
    }

    public static bool NumbersAgree(Track track, Media candidate, bool sourceFlac = false)
    {
        static Match Prefix(string path) =>
            Regex.Match(Path.GetFileNameWithoutExtension(path), @"^(?:(\d{1,3})-)?(\d{1,3})[ ._-]+");
        var x = Prefix(track.Path);
        var y = Prefix(candidate.Path);
        bool Agree(string server, string tag, int group)
        {
            if (int.TryParse(server?.Split('/')[0], out int left) &&
                int.TryParse(candidate.Tags.GetValueOrDefault(tag)?.Split('/')[0], out int right))
            {
                if (left != right) return false;
                // Navidrome generates paths from tags, but the original filename can predate a retag.
                if (sourceFlac && left > 0) return true;
            }
            return !int.TryParse(x.Groups[group].Value, out left) ||
                   !int.TryParse(y.Groups[group].Value, out right) || left == right;
        }
        return Agree(track.Number, "track", 2) && Agree(track.DiscNumber, "disc", 1);
    }

    internal record Result(string Kind, List<Media> Candidates, string Reason = "");

    internal Result Find(Track t, IEnumerable<Media> sameTitle, bool sourceFlac = false)
    {
        if (string.IsNullOrWhiteSpace(t.Title) || string.IsNullOrWhiteSpace(t.Artist) ||
            string.IsNullOrWhiteSpace(t.Album) || t.Duration <= 0)
            return new("Review", [], "Missing title, artist, album or duration.");
        var near = sameTitle.Where(m => Math.Abs(m.Duration - t.Duration) <= c.Matching.DurationToleranceSeconds &&
            Normalize(t.Title) == Normalize(m.Tags.GetValueOrDefault("title")) && NumbersAgree(t, m, sourceFlac)).ToList();
        var plausible = near.Where(m => Normalize(t.Artist, true) == Normalize(m.Tags.GetValueOrDefault("artist"), true) &&
            Normalize(t.Album) == Normalize(m.Tags.GetValueOrDefault("album"))).ToList();
        if (plausible.Count == 1) return new("Unique", plausible);
        if (plausible.Count > 1) return new("Ambiguous", plausible, "Multiple managed files match this recording.");
        return near.Count == 0 ? new("Missing", []) : new("Review", near, "Title and length match. Check the artist and album.");
    }

    (Result Match, string Method) FindSong(Song r, ILookup<string, Media> titles, List<Media> index)
    {
        var result = Find(r.Track, titles[Normalize(r.Track.Title)]);
        if (r.HandedOff && !string.IsNullOrEmpty(r.OutputHash) && result.Kind != "Unique")
        {
            long size = File.Exists(r.Output) ? new FileInfo(r.Output).Length : 0;
            var exact = index.Where(m => (size == 0 || size == m.Size) &&
                Paths.Within(m.Path, c.AppleMusic.MediaFolder) && !Paths.Within(m.Path, c.AppleMusic.ImportFolder) &&
                Imports.Intact(m.Path, r.OutputHash)).ToList();
            if (exact.Count == 1) return (new("Unique", exact), "SubmittedOutputSHA256");
            if (exact.Count > 1) result = new("Ambiguous", exact, "Multiple managed copies of the submitted audio.");
        }
        return (result, "MetadataDurationReconciliation");
    }

    internal int CountMatches(List<Song> submitted, List<Media> index)
    {
        var titles = index.ToLookup(m => Normalize(m.Tags.GetValueOrDefault("title")));
        return submitted.Count(song => FindSong(song, titles, index).Match.Kind == "Unique");
    }

    internal int Reconcile(Journal state, List<Media> index)
    {
        var titles = index.ToLookup(m => Normalize(m.Tags.GetValueOrDefault("title")));
        var paths = index.Select(m => m.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>();
        foreach (var t in state.ActiveTracks())
        {
            ids.Add(t.Id);
            if (!state.Tracks.TryGetValue(t.Id, out var r))
                state.Tracks.Add(t.Id, new Song { Track = t, Stage = "Eligible" });
            else if (r.Excluded || (r.Stage != "Confirmed" && !r.HandedOff && r.CopyHash == "" && r.OutputHash == ""))
                r.Track = t;
        }
        int confirmed = 0;
        foreach (var r in state.Tracks.Values)
        {
            if (r.Excluded) continue;
            Imports.RecoverRename(c, r);
            if (r.Stage == "Confirmed")
            {
                if (!ids.Contains(r.Track.Id) || paths.Contains(r.Destination)) continue;
                r.MissingDestination = true;
            }
            var (result, method) = FindSong(r, titles, index);
            r.Candidates = result.Candidates.Select(m => m.Path).ToArray();
            if (result.Kind == "Unique")
            {
                if (!r.MissingDestination && r.HandedOff) { confirmed++; state.CopyBehaviorValidated = true; }
                r.Confirm(result.Candidates[0], method);
            }
            else if (result.Kind is "Ambiguous" or "Review") r.Set(result.Kind, result.Reason);
            else if (r.MissingDestination && ids.Contains(r.Track.Id) && !File.Exists(r.Import))
            {
                r.Extra["PreviousConfirmation"] = JsonSerializer.SerializeToElement(new { r.Destination, r.MatchEvidence, r.Import, r.SubmittedUtc });
                r.Destination = r.Import = r.SubmittedUtc = "";
                r.MatchEvidence = null;
                r.MissingDestination = false;
                r.Set("Eligible", "The previously verified copy was removed.");
            }
            else if (r.HandedOff || r.MissingDestination)
                r.Set("Unresolved", File.Exists(r.Import) ? "Waiting for a managed copy. Check again or finish the import manually."
                    : "Apple Music may have taken the file. Check again before attempting a restore.");
            else if (r.Stage is "Ambiguous" or "Review") r.Set("Eligible");
        }
        state.Reconciled = true;
        return confirmed;
    }
}
