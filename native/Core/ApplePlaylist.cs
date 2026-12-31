using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;

namespace MusicSync;

// Apple Music for Windows merges imports. Edit only the playlist identified by its saved sidebar ID.
internal sealed class ApplePlaylist(Element main, PlaylistSync plan, CancellationToken ct)
{
    [DllImport("user32.dll")] static extern nint GetDlgItem(nint window, int id);
    [DllImport("user32.dll")] static extern bool PostMessage(nint window, int message, nint w, nint l);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] static extern nint OpenInputDesktop(int flags, bool inherit, int access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(nint desktop);

    internal static Task UpdateAsync(PlaylistSync plan, CancellationToken ct) => RunAsync(plan, null, ct);

    internal static Task PurgeAsync(PlaylistSync plan, Action<Media> verify, CancellationToken ct) => RunAsync(plan, verify, ct);

    static Task RunAsync(PlaylistSync plan, Action<Media>? purge, CancellationToken ct) => Task.Run(() =>
    {
        using var gate = new Mutex(false, @"Local\MusicSync.ApplePlaylist");
        try
        {
            if (!gate.WaitOne(0)) throw new IOException("Another playlist update is running. Try again later.");
        }
        catch (AbandonedMutexException) { }
        try
        {
            CheckDesktop();
            using var current = Process.GetCurrentProcess();
            using var app = Process.GetProcessesByName("AppleMusic").SingleOrDefault(p => p.SessionId == current.SessionId);
            if (app == null) throw new IOException("Open Apple Music and try again.");
            // MainWindowHandle can point to an untitled flyout after scrolling a playlist.
            var match = new AndCondition(Is(Element.ProcessIdProperty, app.Id),
                Is(Element.ClassNameProperty, "WinUIDesktopWin32WindowClass"));
            var main = Element.RootElement.FindFirst(TreeScope.Children, match)
                ?? throw new IOException("The Apple Music window is unavailable.");
            var window = main.Current.NativeWindowHandle;
            bool minimized = IsIconic(window);
            try
            {
                if (minimized)
                {
                    ShowWindowAsync(window, 9); // WinUI flyouts cannot open while minimized.
                    for (int i = 0; i < 50 && IsIconic(window); i++) Thread.Sleep(100);
                    if (IsIconic(window)) throw new IOException("Could not restore Apple Music.");
                }
                var playlist = new ApplePlaylist(main, plan, ct);
                playlist.Update();
                if (purge != null) playlist.Purge(purge);
            }
            finally { if (minimized && !app.HasExited) ShowWindowAsync(window, 7); }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (purge != null)
                throw new IOException($"Removal stopped. {ex.Message} Check Apple Music and the temporary playlist “{plan.Name}” before retrying.", ex);
            throw new IOException("Apple Music playlist update incomplete. " + ex.Message + " Music-Sync will retry on the next sync.", ex);
        }
        finally { gate.ReleaseMutex(); }
    }, ct);

    static void CheckDesktop()
    {
        var desktop = OpenInputDesktop(0, false, 0x0100);
        if (desktop == 0) throw new IOException("The desktop must be unlocked.");
        CloseDesktop(desktop);
    }

    static PropertyCondition Is(AutomationProperty property, object value) => new(property, value);
    static Condition Named(ControlType type, string name) =>
        new AndCondition(Is(Element.ControlTypeProperty, type), Is(Element.NameProperty, name));
    Element? Id(string id) => main.FindFirst(TreeScope.Descendants, Is(Element.AutomationIdProperty, id));
    Element? Menu(string name) => main.FindFirst(TreeScope.Descendants, new AndCondition(
        Is(Element.ControlTypeProperty, ControlType.MenuItem),
        new PropertyCondition(Element.NameProperty, name, PropertyConditionFlags.IgnoreCase)));
    static void Click(Element e) => ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    static void Expand(Element e) => ((ExpandCollapsePattern)e.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
    static SelectionItemPattern Selection(Element e) => (SelectionItemPattern)e.GetCurrentPattern(SelectionItemPattern.Pattern);

    Element Wait(Func<Element?> find, string target, int seconds = 8, Func<string>? detail = null)
    {
        long end = Environment.TickCount64 + seconds * 1000L;
        do
        {
            ct.ThrowIfCancellationRequested();
            try { if (find() is { } e) return e; }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(80);
        } while (Environment.TickCount64 < end);
        throw new IOException($"Could not verify {target} in Apple Music." + (detail == null ? "" : " " + detail()));
    }

    // WinUI can cache the pre-rename automation name on both the sidebar item and header.
    static string Title(Element item) =>
        item.FindFirst(TreeScope.Descendants, Is(Element.ControlTypeProperty, ControlType.Text))?.Current.Name ?? item.Current.Name;

    Element? Sidebar(string? name = null)
    {
        name ??= plan.Link.Name;
        var host = Id("MenuItemsHost") ?? throw new IOException("The Apple Music sidebar is unavailable.");
        var entries = host.FindAll(TreeScope.Descendants, Is(Element.ControlTypeProperty, ControlType.ListItem))
            .Cast<Element>().Where(e => e.Current.AutomationId.StartsWith("DBID:", StringComparison.Ordinal)
                && Title(e).Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (entries.Count > 1 || entries.Count == 1 &&
            (!entries[0].Current.AutomationId.EndsWith("-IKIND:ePlaylist", StringComparison.Ordinal) ||
             plan.Link.AppleId != "" && entries[0].Current.AutomationId != plan.Link.AppleId))
            throw new IOException($"Another Apple Music playlist already uses the name “{name}”.");
        return entries.SingleOrDefault();
    }

    bool Selected()
    {
        if (Sidebar() is not { } entry || entry.Current.AutomationId != plan.Link.AppleId ||
            !Selection(entry).Current.IsSelected || Id("ContainerDetailHeaderLockupRegularContent") is not { } header)
            return false;
        return Title(header) == plan.Link.Name;
    }

    void Rename()
    {
        if (!Selected()) throw new IOException("Playlist selection changed.");
        Click(Wait(() => main.FindFirst(TreeScope.Descendants, Named(ControlType.Button, "Edit")), "Edit Playlist"));
        var dialog = Wait(() => main.FindFirst(TreeScope.Descendants, Named(ControlType.Window, "Edit Playlist")), "the playlist editor");
        var title = Wait(() => dialog.FindFirst(TreeScope.Descendants, Named(ControlType.Edit, "Playlist Title")), "the playlist title");
        var value = (ValuePattern)title.GetCurrentPattern(ValuePattern.Pattern);
        if (value.Current.Value != plan.Link.Name || !Selected())
            throw new IOException("The selected playlist title changed.");
        value.SetValue(plan.Name);
        if (value.Current.Value != plan.Name) throw new IOException("Apple Music rejected the playlist title.");
        Click(Wait(() => dialog.FindFirst(TreeScope.Descendants, Named(ControlType.Button, "Done")), "Done"));
        Wait(() => Sidebar(plan.Name) is { } item && Title(item) == plan.Name ? item : null, "the renamed playlist");
        plan.Remember(plan.Link.AppleId);
        SelectPlaylist();
    }

    void SelectPlaylist()
    {
        var entry = Wait(() => Sidebar(), "the managed playlist");
        if (plan.Link.AppleId == "") plan.Remember(entry.Current.AutomationId);
        Selection(entry).Select();
        Wait(() => Selected() ? main : null, "the selected playlist");
    }

    void CheckMissingPlaylist(Element all)
    {
        if (Id(plan.Link.AppleId) != null) return;
        // The sidebar can populate late on startup. Cross-check All Playlists before recreating.
        Selection(all).Select();
        Wait(() => main.FindFirst(TreeScope.Descendants, new AndCondition(
            Is(Element.ClassNameProperty, "LandmarkTarget"), Is(Element.NameProperty, "All Playlists"))), "All Playlists");
        long end = Environment.TickCount64 + 8000;
        do
        {
            ct.ThrowIfCancellationRequested();
            if (Id(plan.Link.AppleId) != null) return;
            Thread.Sleep(200);
        } while (Environment.TickCount64 < end);
        if (!Selection(all).Current.IsSelected || Id("Sidebar_AllPlaylists") == null ||
            Sidebar() != null || Sidebar(plan.Name) != null ||
            main.FindAll(TreeScope.Descendants, Is(Element.ClassNameProperty, "GridViewItem"))
                .Cast<Element>().Any(e => Title(e).Equals(plan.Link.Name, StringComparison.OrdinalIgnoreCase) ||
                                          Title(e).Equals(plan.Name, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Could not confirm the playlist was deleted. Check All Playlists in Apple Music.");
        if (plan.Link.Replacement is { AppleId.Length: > 0 } replacement && Id(replacement.AppleId) != null)
            plan.AdoptReplacement();
        else plan.Remember("");
    }

    static string Tag(Media m, string key) => m.Tags.GetValueOrDefault(key) ?? "";
    internal static bool Matches(string row, Media m, bool album = false)
    {
        string expected = album ? Tag(m, "title") : $"{Tag(m, "title")} {Tag(m, "artist")} {Tag(m, "album")}";
        if (row.StartsWith(expected + " ", StringComparison.OrdinalIgnoreCase)) return true;
        if (!row.StartsWith("Track ", StringComparison.Ordinal)) return false;
        int end = row.IndexOf(' ', 6);
        return end > 6 && int.TryParse(row.AsSpan(6, end - 6), out int number) &&
            (!int.TryParse(Tag(m, "track").Split('/')[0], out int tag) || tag == number) &&
            row.AsSpan(end + 1).StartsWith(expected + " ", StringComparison.OrdinalIgnoreCase);
    }

    internal sealed record Changes(List<Media> Keep, List<Media> Add, List<int> Remove)
    {
        internal bool Rebuild => Remove.Count >= 10;
    }

    internal static Changes Compare(IEnumerable<string> rows, List<Media> tracks, bool complete = true)
    {
        // Consume each occurrence once, regardless of how either app sorted the playlist.
        var changes = new Changes([], [.. tracks], []);
        int index = 0;
        foreach (string row in rows)
        {
            if (!Loaded(row)) throw new IOException("Could not read the Apple Music playlist.");
            int match = changes.Add.FindIndex(m => Matches(row, m));
            if (match < 0) changes.Remove.Add(index);
            else
            {
                changes.Keep.Add(changes.Add[match]);
                changes.Add.RemoveAt(match);
            }
            index++;
        }
        if (changes.Remove.Count > 0 && !complete)
            throw new IOException("Keeping the existing playlist until all source entries are verified.");
        return changes;
    }

    List<Element> Rows()
    {
        var view = main.FindFirst(TreeScope.Descendants, Is(Element.ClassNameProperty, "ListView"));
        if (view == null) throw new IOException("The playlist track list is unavailable.");
        var container = (ItemContainerPattern)view.GetCurrentPattern(ItemContainerPattern.Pattern);
        List<Element> rows = [];
        Element? last = null;
        while ((last = container.FindItemByProperty(last, null, null)) != null)
        {
            ct.ThrowIfCancellationRequested();
            rows.Add(last);
        }
        return rows;
    }

    internal static bool Loaded(string name) => !string.IsNullOrWhiteSpace(name) &&
        !name.StartsWith("AMP.Services.CommonModels.", StringComparison.Ordinal);

    string RowName(List<Element> rows, int i)
    {
        var row = rows[i];
        string Read()
        {
            try { return row.Current.Name; }
            catch (ElementNotAvailableException) { return ""; }
        }
        string name = Read();
        if (Loaded(name)) return name;
        // WinUI may return a model type name until the row is brought into view.
        // Load a screenful at a time, then target this row if the window is small.
        foreach (int target in new[] { Math.Min(i + 16, rows.Count - 1), i })
        {
            ((VirtualizedItemPattern)rows[target].GetCurrentPattern(VirtualizedItemPattern.Pattern)).Realize();
            for (int n = 0; n < (target == i ? 50 : 5); n++)
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(40);
                name = Read();
                if (Loaded(name)) return name;
            }
        }
        throw new IOException($"Could not read Apple Music row {i + 1}. No further changes were made.");
    }

    void More(Element row)
    {
        if (main.FindFirst(TreeScope.Descendants, Is(Element.ClassNameProperty, "MenuFlyout")) != null)
            throw new IOException("An Apple Music menu is already open.");
        ((ScrollItemPattern)row.GetCurrentPattern(ScrollItemPattern.Pattern)).ScrollIntoView();
        Click(Wait(() => row.FindFirst(TreeScope.Descendants, Named(ControlType.Button, "More")), "track actions"));
    }

    void Remove(Element row, string expected)
    {
        CheckDesktop();
        if (!Selected()) throw new IOException("Playlist selection changed.");
        More(row);
        var remove = Wait(() => Menu("Remove from Playlist"), "Remove from Playlist");
        if (!Selected() || row.Current.Name != expected) throw new IOException("Playlist selection changed.");
        Click(remove);
        var prompt = Wait(() => Id("AskUserExplanation"), "the playlist removal prompt");
        if (prompt.Current.Name != "Are you sure you want to remove this item from this playlist?" ||
            Id("PrimaryButton") is not { Current.Name: "Remove" } confirm || !Selected())
            throw new IOException("Unexpected playlist removal prompt.");
        Click(confirm);
        Wait(() => Id("AskUserExplanation") == null ? main : null, "playlist removal");
    }

    const string DeletePrompt = "Are you sure you want to delete this playlist from your library?";

    bool Prompt(string message) => Id("AskUserExplanation")?.Current.Name == message ||
        main.FindFirst(TreeScope.Descendants, Named(ControlType.Window, message)) != null;

    void Purge(Action<Media> verify)
    {
        // This newly verified, private playlist was built from the exact paths approved in the bin.
        var remaining = plan.Tracks.ToList();
        while (remaining.Count > 0)
        {
            CheckDesktop();
            var rows = Rows();
            if (!Selected() || rows.Count != remaining.Count || Id("PrimaryButton") != null ||
                Id("TransportControl_PlayPauseStop")?.Current.Name != "Play")
                throw new IOException("The playlist or playback state changed.");
            var row = rows[^1];
            string name = RowName(rows, rows.Count - 1);
            var media = remaining.SingleOrDefault(m => Matches(name, m)) ??
                throw new IOException("Could not identify the selected song.");
            verify(media);
            More(row);
            var delete = Wait(() => Menu("Delete from Library"), "the song delete action");
            if (!Selected() || row.Current.Name != name) throw new IOException("The selected song changed.");
            Click(delete);
            var confirm = Wait(() => Id("PrimaryButton"), "the song deletion prompt");
            if (confirm.Current.Name != "Delete" || !Selected() || row.Current.Name != name ||
                !Prompt("Are you sure you want to delete this item from your library?"))
                throw new IOException("Unexpected song deletion prompt.");
            verify(media);
            Click(confirm);
            var next = Wait(() => !File.Exists(media.Path) ? main :
                main.FindFirst(TreeScope.Descendants, Named(ControlType.Button, "Move to the Recycle Bin")), "a Recycle Bin choice");
            if (next != main)
            {
                if (!Selected() || !(Prompt("Do you want to move the selected item to the Recycle Bin or keep it in the Media folder?") ||
                    Prompt("Do you want to move the selected item to the Recycle Bin, or keep it in the Media folder?")))
                    throw new IOException("Unexpected file removal prompt.");
                verify(media);
                Click(next);
            }
            remaining.Remove(media);
            Wait(() => !File.Exists(media.Path) && Id("PrimaryButton") == null && Selected() && Rows().Count == remaining.Count
                ? main : null, "removal of the song and its file", 20);
        }
        Rebuild([]);
    }

    Changes ReadChanges(out List<Element> rows, out List<string> names)
    {
        var items = Rows();
        rows = items;
        names = items.Select((_, i) => RowName(items, i)).ToList();
        if (!Selected()) throw new IOException("Playlist selection changed.");
        return Compare(names, plan.Tracks, plan.Complete);
    }

    void Rebuild(List<Media> ordered)
    {
        if (ordered.Count > 0)
        {
            var temporary = plan.Replacement(ordered);
            var replacement = new ApplePlaylist(main, temporary, ct);
            if (replacement.Sidebar() == null)
            {
                temporary.Remember("");
                replacement.Append([], ordered);
            }
            else
            {
                replacement.SelectPlaylist();
                var pending = replacement.ReadChanges(out _, out _);
                if (pending.Remove.Count > 0)
                    throw new IOException($"The temporary playlist “{temporary.Name}” is out of date. Remove it and retry.");
                replacement.Append(pending.Keep, pending.Add);
            }
            replacement.Verify();
            SelectPlaylist();
        }

        CheckDesktop();
        bool SafeToDelete() => Selected() && (ordered.Count == 0 ||
            plan.Link.Replacement is { AppleId.Length: > 0 } staged && staged.AppleId != plan.Link.AppleId &&
            Id(staged.AppleId) is { } item && Title(item) == staged.Name);
        if (!SafeToDelete() || Id("ContainerDetailHeaderLockupRegularContent") is not { } header ||
            Id("PrimaryButton") != null || main.FindFirst(TreeScope.Descendants, Is(Element.ClassNameProperty, "MenuFlyout")) != null)
            throw new IOException("Playlist selection changed.");
        Click(Wait(() => header.FindFirst(TreeScope.Descendants, Named(ControlType.Button, "More")), "playlist actions"));
        var delete = Wait(() => Menu("Delete from Library"), "the playlist delete action");
        if (!SafeToDelete()) throw new IOException("Playlist selection changed.");
        Click(delete);
        var confirm = Wait(() => Id("PrimaryButton"), "the playlist deletion prompt");
        if (confirm.Current.Name != "Delete" || !SafeToDelete() || !Prompt(DeletePrompt))
            throw new IOException("Unexpected playlist deletion prompt.");
        Click(confirm);
        Wait(() => Id("PrimaryButton") == null && Id(plan.Link.AppleId) == null && Sidebar() == null ? main : null,
            "deletion of the old playlist");
        if (ordered.Count == 0)
        {
            plan.Link.Replacement = null;
            plan.Remember("");
            return;
        }
        plan.AdoptReplacement();
        SelectPlaylist();
        Rename();
        Verify();
    }

    void Repeat(Media media)
    {
        CheckDesktop();
        var rows = Rows();
        var existing = rows.Where((_, i) => Matches(RowName(rows, i), media)).FirstOrDefault();
        if (existing == null || !Selected())
            throw new IOException("Could not identify the repeated song.");
        More(existing);
        Click(Wait(() => Menu("Show Album in Library"), "Show Album in Library"));
        Wait(() => Id("ContainerDetailHeaderLockupRegularContent") is { } header &&
            header.Current.Name.StartsWith(Tag(media, "album") + " ", StringComparison.OrdinalIgnoreCase) ? header : null, "the song album");
        var album = Rows();
        var song = album.Where((e, i) => Matches(RowName(album, i), media, album: true)).SingleOrDefault();
        if (song == null) throw new IOException("The album track could not be identified.");
        More(song);
        Expand(Wait(() => Menu("Add to Playlist"), "Add to Playlist"));
        var target = Wait(() => main.FindFirst(TreeScope.Descendants, Named(ControlType.MenuItem, plan.Link.Name)), "the playlist destination");
        if (Sidebar() == null) throw new IOException("Playlist identity changed.");
        Click(target);
        var add = Wait(() => Id("PrimaryButton"), "the duplicate prompt");
        if (add.Current.Name != "Add" || Id("SecondaryButton")?.Current.Name != "Skip" ||
            main.FindFirst(TreeScope.Descendants, Named(ControlType.Window,
                "There are duplicates being added to the playlist. Would you like to add the duplicates or skip them?")) == null)
            throw new IOException("Unexpected duplicate prompt.");
        Click(add);
        Wait(() => Id("PrimaryButton") == null ? main : null, "adding a repeat");
        SelectPlaylist();
    }

    void Import(List<Media> batch)
    {
        CheckDesktop();
        if (Id("TransportControl_PlayPauseStop")?.Current.Name != "Play" ||
            main.FindFirst(TreeScope.Children, Is(Element.ClassNameProperty, "#32770")) != null)
            throw new IOException("Apple Music must be idle and in English.");
        if ((Sidebar() != null) != (plan.Link.AppleId != ""))
            throw new IOException("The playlist identity changed.");
        string path = plan.WriteBatch(batch);
        try
        {
            Click(Wait(() => Id("MoreButton") is { Current.IsEnabled: true, Current.IsOffscreen: false } button ? button : null,
                "sidebar actions", 20));
            Expand(Wait(() => Menu("Library"), "the Library menu"));
            Click(Wait(() => Menu("Add Files To Library"), "Add Files To Library"));
            var dialog = Wait(() => main.FindFirst(TreeScope.Children, new AndCondition(
                Is(Element.ClassNameProperty, "#32770"), Named(ControlType.Window, "Open"))), "the Open dialog");
            var edit = Wait(() => dialog.FindFirst(TreeScope.Descendants, new AndCondition(
                Is(Element.AutomationIdProperty, "1148"), Is(Element.ControlTypeProperty, ControlType.Edit))), "the file name");
            var value = (ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern);
            if (value.Current.Value.Length > 0) throw new IOException("File selection is already in progress.");
            value.SetValue(path);
            var open = GetDlgItem(dialog.Current.NativeWindowHandle, 1);
            if (open == 0 || value.Current.Value != path || !PostMessage(open, 0xf5, 0, 0))
                throw new IOException("Could not submit the playlist file.");
            // The Windows importer starts playback. Never send a system-wide play/pause key.
            var pause = Wait(() => Id("TransportControl_PlayPauseStop") is { Current.Name: "Pause" } p ? p : null, "import playback", 30);
            Click(pause);
            Wait(() => Id("TransportControl_PlayPauseStop") is { Current.Name: "Play" } p ? p : null, "paused playback");
            SelectPlaylist();
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);
        }
    }

    internal void Verify()
    {
        string detail = "Playlist selection changed.";
        Wait(() =>
        {
            if (!Selected()) return null;
            var rows = Rows();
            if (rows.Count != plan.Tracks.Count)
            {
                detail = $"Expected {plan.Tracks.Count} entries, found {rows.Count}.";
                return null;
            }
            var changes = Compare(rows.Select((_, i) => RowName(rows, i)), plan.Tracks);
            detail = $"{changes.Add.Count} expected entries are missing.";
            return changes.Add.Count == 0 && Selected() ? main : null;
        }, "the final playlist songs and count", 30, () => detail);
    }

    void Update()
    {
        var transport = Wait(() => Id("TransportControl_PlayPauseStop"), "playback controls", 20);
        if (transport.Current.Name != "Play" || Id("PrimaryButton") != null || Menu("Library") != null ||
            main.FindFirst(TreeScope.Children, Is(Element.ClassNameProperty, "#32770")) != null)
            throw new IOException("Apple Music must be idle and in English.");
        var playlists = Wait(() => Id("Sidebar_Header_Playlists"), "the Playlists sidebar");
        if (Id("Sidebar_AllPlaylists") == null) Expand(playlists);
        var all = Wait(() => Id("Sidebar_AllPlaylists"), "the expanded Playlists sidebar");
        if (plan.Link.AppleId != "") CheckMissingPlaylist(all);
        if (plan.Link.AppleId == "" && plan.Tracks.Count == 0) return;
        if (plan.Link.AppleId != "")
        {
            // Recover if the previous run stopped after Done but before saving the new title.
            if (plan.Link.Name != plan.Name && Sidebar(plan.Name) is { } renamed && Title(renamed) == plan.Name)
                plan.Remember(renamed.Current.AutomationId);
            SelectPlaylist();
            if (plan.Link.Name != plan.Name) Rename();
            var changes = ReadChanges(out var rows, out var names);
            if (changes.Remove.Count == 0 && changes.Add.Count == 0) return;
            if (changes.Rebuild)
            {
                Rebuild([.. changes.Keep, .. changes.Add]);
                return;
            }
            if (changes.Add.Count > 0)
            {
                Append(changes.Keep, changes.Add);
                if (changes.Remove.Count > 0)
                {
                    // Do not remove anything until Apple Music shows all requested songs.
                    int expected = changes.Remove.Count;
                    changes = ReadChanges(out rows, out names);
                    if (changes.Add.Count != 0 || changes.Remove.Count != expected)
                        throw new IOException("Could not verify the additions. No entries were removed.");
                }
            }
            foreach (int i in changes.Remove.AsEnumerable().Reverse())
            {
                ct.ThrowIfCancellationRequested();
                Remove(rows[i], names[i]);
            }
            if (changes.Remove.Count != 0)
            {
                // Large playlists can keep showing removed rows until the view is reopened.
                if (!Selected()) throw new IOException("Playlist selection changed.");
                Selection(all).Select();
                Wait(() => Selection(all).Current.IsSelected && Id("ContainerDetailHeaderLockupRegularContent") == null
                    ? all : null, "All Playlists");
                SelectPlaylist();
            }
        }
        else
        {
            if (Sidebar() != null) throw new IOException($"Another Apple Music playlist already uses the name “{plan.Name}”.");
            Append([], plan.Tracks);
        }
        Verify();
    }

    void Append(List<Media> kept, List<Media> tracks)
    {
        var seen = kept.Select(m => m.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int next = 0;
        while (next < tracks.Count)
        {
            ct.ThrowIfCancellationRequested();
            if (seen.Contains(tracks[next].Path))
            {
                Repeat(tracks[next++]);
                continue;
            }
            int start = next;
            while (next < tracks.Count && seen.Add(tracks[next].Path)) next++;
            Import(tracks.GetRange(start, next - start));
        }
    }
}
