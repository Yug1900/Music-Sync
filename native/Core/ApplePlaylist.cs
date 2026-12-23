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

    internal static Task UpdateAsync(PlaylistSync plan, CancellationToken ct) => Task.Run(() =>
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
            if (app == null || app.MainWindowHandle == 0) throw new IOException("Apple Music is unavailable.");
            var window = app.MainWindowHandle;
            bool minimized = IsIconic(window);
            try
            {
                if (minimized)
                {
                    ShowWindowAsync(window, 9); // WinUI flyouts cannot open while minimized.
                    for (int i = 0; i < 50 && IsIconic(window); i++) Thread.Sleep(100);
                    if (IsIconic(window)) throw new IOException("Could not restore Apple Music.");
                }
                new ApplePlaylist(Element.FromHandle(window), plan, ct).Update();
            }
            finally { if (minimized && !app.HasExited) ShowWindowAsync(window, 7); }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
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

    Element Wait(Func<Element?> find, string target, int seconds = 8)
    {
        long end = Environment.TickCount64 + seconds * 1000L;
        do
        {
            ct.ThrowIfCancellationRequested();
            try { if (find() is { } e) return e; }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(80);
        } while (Environment.TickCount64 < end);
        throw new IOException($"Could not verify {target} in Apple Music.");
    }

    Element? Sidebar()
    {
        var entries = main.FindAll(TreeScope.Descendants, Named(ControlType.ListItem, plan.Link.Name))
            .Cast<Element>().Where(e => e.Current.AutomationId.EndsWith("-IKIND:ePlaylist", StringComparison.Ordinal)).ToList();
        if (entries.Count > 1 || entries.Count == 1 && plan.Link.AppleId != "" && entries[0].Current.AutomationId != plan.Link.AppleId)
            throw new IOException("The managed playlist name or identity conflicts with another playlist.");
        return entries.SingleOrDefault();
    }

    bool Selected() => Sidebar() is { } e && e.Current.AutomationId == plan.Link.AppleId && Selection(e).Current.IsSelected &&
        Id("ContainerDetailHeaderLockupRegularContent")?.Current.Name == plan.Link.Name;

    void SelectPlaylist()
    {
        var entry = Wait(Sidebar, "the managed playlist");
        if (plan.Link.AppleId == "") plan.Remember(entry.Current.AutomationId);
        Selection(entry).Select();
        Wait(() => Selected() ? main : null, "the selected playlist");
    }

    static string Tag(Media m, string key) => m.Tags.GetValueOrDefault(key) ?? "";
    static bool Matches(string row, Media m) =>
        row.StartsWith($"{Tag(m, "title")} {Tag(m, "artist")} {Tag(m, "album")} ", StringComparison.OrdinalIgnoreCase);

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

    static string RowName(Element row)
    {
        try { return row.Current.Name; }
        catch (ElementNotAvailableException)
        {
            ((VirtualizedItemPattern)row.GetCurrentPattern(VirtualizedItemPattern.Pattern)).Realize();
            return row.Current.Name;
        }
    }

    void More(Element row)
    {
        if (main.FindFirst(TreeScope.Descendants, Is(Element.ClassNameProperty, "MenuFlyout")) != null)
            throw new IOException("An Apple Music menu is already open.");
        ((ScrollItemPattern)row.GetCurrentPattern(ScrollItemPattern.Pattern)).ScrollIntoView();
        Click(Wait(() => row.FindFirst(TreeScope.Descendants, Named(ControlType.Button, "More")), "track actions"));
    }

    void Remove(Element row)
    {
        CheckDesktop();
        if (!Selected()) throw new IOException("Playlist selection changed.");
        More(row);
        var remove = Wait(() => Menu("Remove from Playlist"), "Remove from Playlist");
        if (!Selected()) throw new IOException("Playlist selection changed.");
        Click(remove);
        var prompt = Wait(() => Id("AskUserExplanation"), "the playlist removal prompt");
        if (prompt.Current.Name != "Are you sure you want to remove this item from this playlist?" ||
            Id("PrimaryButton") is not { Current.Name: "Remove" } confirm || !Selected())
            throw new IOException("Unexpected playlist removal prompt.");
        Click(confirm);
        Wait(() => Id("AskUserExplanation") == null ? main : null, "playlist removal");
    }

    void Repeat(int position, Media media)
    {
        CheckDesktop();
        var rows = Rows();
        if (!Selected() || position >= rows.Count || !Matches(RowName(rows[position]), media))
            throw new IOException("Could not identify the repeated song.");
        More(rows[position]);
        Click(Wait(() => Menu("Show Album in Library"), "Show Album in Library"));
        Wait(() => Id("ContainerDetailHeaderLockupRegularContent") is { } header &&
            header.Current.Name.StartsWith(Tag(media, "album") + " ", StringComparison.OrdinalIgnoreCase) ? header : null, "the song album");
        var song = Rows().SingleOrDefault(e => RowName(e).StartsWith(Tag(media, "title") + " ", StringComparison.OrdinalIgnoreCase));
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
            Click(Wait(() => Id("MoreButton"), "sidebar actions"));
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

    void Update()
    {
        var transport = Wait(() => Id("TransportControl_PlayPauseStop"), "playback controls");
        if (transport.Current.Name != "Play" || Id("PrimaryButton") != null || Menu("Library") != null ||
            main.FindFirst(TreeScope.Children, Is(Element.ClassNameProperty, "#32770")) != null)
            throw new IOException("Apple Music must be idle and in English.");
        var playlists = Wait(() => Id("Sidebar_Header_Playlists"), "the Playlists sidebar");
        if (Id("Sidebar_AllPlaylists") == null) Expand(playlists);
        Wait(() => Id("Sidebar_AllPlaylists"), "the expanded Playlists sidebar");
        int next = 0;
        if (plan.Link.AppleId != "")
        {
            SelectPlaylist();
            var rows = Rows();
            List<Element> remove = [];
            foreach (var row in rows)
            {
                if (next < plan.Tracks.Count && Matches(RowName(row), plan.Tracks[next])) next++;
                else remove.Add(row);
            }
            // Keep the longest prefix already present in order. Removing a row never removes a library file.
            foreach (var row in remove.AsEnumerable().Reverse())
            {
                ct.ThrowIfCancellationRequested();
                Remove(row);
            }
        }
        else if (Sidebar() != null) throw new IOException("A playlist with the generated name already exists.");

        var seen = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < next; i++) seen.TryAdd(plan.Tracks[i].Path, i);
        while (next < plan.Tracks.Count)
        {
            ct.ThrowIfCancellationRequested();
            if (seen.TryGetValue(plan.Tracks[next].Path, out int position))
            {
                Repeat(position, plan.Tracks[next++]);
                continue;
            }
            int start = next;
            while (next < plan.Tracks.Count && seen.TryAdd(plan.Tracks[next].Path, next)) next++;
            Import(plan.Tracks.GetRange(start, next - start));
        }
        Wait(() =>
        {
            if (!Selected()) return null;
            var rows = Rows();
            return rows.Count == plan.Tracks.Count && rows.Select((row, i) => Matches(RowName(row), plan.Tracks[i])).All(match => match)
                ? main : null;
        }, "the final playlist order and count", 30);
    }
}
