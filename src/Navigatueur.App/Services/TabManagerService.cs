using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Navigatueur.App.Models;
using Navigatueur.App.ViewModels;
using Navigatueur.Core.Settings;
using Navigatueur.Core.Tabs;

namespace Navigatueur.App.Services;

public partial class TabManagerService : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly List<BrowserTabViewModel> _liveOrder = new();
    private readonly DispatcherTimer _idleTimer;
    private readonly DispatcherTimer _previewTimer;
    private readonly ClosedTabHistory _closedTabs = new();

    /// <summary>
    /// Memory limits are global preferences, read from the app-wide settings
    /// even for a private or secondary window whose own AppSettings is a
    /// throwaway copy.
    /// </summary>
    private static int MaxLiveTabs => Math.Max(1, AppServices.CurrentSettings.MaxLiveTabs);

    private static TimeSpan? IdleSuspendThreshold => AppServices.CurrentSettings.TabSuspendMinutes > 0
        ? TimeSpan.FromMinutes(AppServices.CurrentSettings.TabSuspendMinutes)
        : null;

    public ObservableCollection<BrowserTabViewModel> Tabs { get; } = new();

    public ObservableCollection<TabGroup> Groups { get; } = new();

    /// <summary>
    /// Flat, display-ready mix of <see cref="TabGroup"/> headers and their
    /// <see cref="BrowserTabViewModel"/> members, rebuilt wholesale on every
    /// change rather than diffed incrementally — tab counts are small enough
    /// for a personal browser that this stays cheap.
    /// </summary>
    public ObservableCollection<object> TabStripItems { get; } = new();

    /// <summary>Groups the user explicitly saved, reopenable on demand regardless of session restore.</summary>
    public ObservableCollection<SavedTabGroup> SavedGroups { get; } = new();

    /// <summary>"Ouvrir"/"Supprimer" entries for every saved group, for the toolbar's saved-groups menu.</summary>
    public ObservableCollection<TabContextMenuEntry> SavedGroupMenuItems { get; } = new();

    [ObservableProperty]
    private BrowserTabViewModel? activeTab;

    /// <summary>Which WebView2 profile this manager's tabs load into — a separate, throwaway one for private browsing.</summary>
    public WebView2EnvironmentService Environment { get; }

    /// <summary>True for the private-browsing window's manager: disables writing anything (saved groups, session state) to the shared settings.json, and also disables history recording/extension attachment.</summary>
    public bool IsPrivate { get; }

    /// <summary>
    /// False for a secondary "Nouvelle fenêtre" window's manager: unlike
    /// IsPrivate, history/extensions still work normally there (it's not a
    /// private session) — this only stops it from writing its own saved-group
    /// changes to the shared settings.json, which belongs to the primary
    /// window. Session (open tabs) persistence is a separate concern handled
    /// entirely by MainWindow, not here — this manager never writes it either way.
    /// </summary>
    public bool PersistsToSettings { get; }

    public TabManagerService(AppSettings settings, WebView2EnvironmentService? environment = null, bool isPrivate = false, bool persistsToSettings = true)
    {
        _settings = settings;
        Environment = environment ?? AppServices.WebView2Environment;
        IsPrivate = isPrivate;
        PersistsToSettings = persistsToSettings;

        Tabs.CollectionChanged += (_, _) => RebuildTabStripItems();
        Groups.CollectionChanged += (_, _) => RebuildTabStripItems();

        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _idleTimer.Tick += (_, _) => SuspendIdleTabs();
        _idleTimer.Start();

        // Keeps the visible tab's hover picture roughly current (scrolling, typing…) — a hidden page can't be pictured.
        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _previewTimer.Tick += (_, _) =>
        {
            if (AppServices.Interface.Current.AreTabPreviewsEnabled)
            {
                _ = ActiveTab?.CapturePreviewAsync();
            }
        };
        _previewTimer.Start();

        foreach (var saved in _settings.SavedGroups)
        {
            SavedGroups.Add(saved);
        }

        SavedGroups.CollectionChanged += (_, _) =>
        {
            RebuildSavedGroupMenuItems();
            foreach (var group in Groups)
            {
                RefreshGroupContextMenu(group);
            }
        };
        RebuildSavedGroupMenuItems();

        if (_settings.Tabs.Count > 0 && _settings.StartupBehavior != StartupBehaviors.HomePage)
        {
            RestoreSession(_settings.Groups, _settings.Tabs, _settings.ActiveTabIndex);
        }
        else
        {
            OpenTab();
        }
    }

    /// <summary>Raised whenever a genuinely new tab is created via <see cref="OpenTab"/> — not for tabs recreated during session restore or bulk-reopen of a saved group, which shouldn't steal focus.</summary>
    public event Action<BrowserTabViewModel>? TabOpened;

    public BrowserTabViewModel OpenTab(string? url = null)
    {
        var tab = new BrowserTabViewModel(url ?? HomePageUrl, this);
        AttachTabHandlers(tab);
        Tabs.Add(tab);
        ActivateTab(tab);
        TabOpened?.Invoke(tab);
        return tab;
    }

    /// <summary>
    /// Opens a link of <paramref name="opener"/>'s page that asked for a new
    /// tab (middle click, Ctrl+click, target="_blank") and switches to it. A
    /// page in a group keeps its links in that group, right after it.
    /// </summary>
    public BrowserTabViewModel OpenTabFrom(BrowserTabViewModel opener, string url)
    {
        if (GroupShowing(opener) is not { } group)
        {
            return OpenTab(url);
        }

        var tab = new BrowserTabViewModel(url, this) { GroupId = group.Id, OpenerId = opener.Id };
        AttachTabHandlers(tab);
        Tabs.Insert(TabPlacement.AfterOpener(Tabs.Select(t => t.OpenerId).ToList(), Tabs.IndexOf(opener), opener.Id), tab);

        // The new tab is the one shown: it must be visible in the column too.
        group.IsCollapsed = false;
        ActivateTab(tab);
        TabOpened?.Invoke(tab);
        return tab;
    }

    /// <summary>Opens a link next to the current tab, in its group, without switching to it (middle-click / Ctrl+click on a favorite or history entry).</summary>
    public BrowserTabViewModel OpenBackgroundTab(string url)
    {
        var tab = new BrowserTabViewModel(url, this) { IsSuspended = true, GroupId = ActiveTab is null ? null : GroupShowing(ActiveTab)?.Id };
        AttachTabHandlers(tab);
        var index = ActiveTab is null ? Tabs.Count : Tabs.IndexOf(ActiveTab) + 1;
        Tabs.Insert(Math.Clamp(index, 0, Tabs.Count), tab);
        return tab;
    }

    /// <summary>The group a tab is listed under, if any. A pinned tab sits with the pinned ones, whatever its group.</summary>
    private TabGroup? GroupShowing(BrowserTabViewModel tab) =>
        tab.IsPinned || !Tabs.Contains(tab) ? null : Groups.FirstOrDefault(g => g.Id == tab.GroupId);

    /// <summary>The home page everywhere, private windows included: the global setting, not this manager's (possibly throwaway) copy.</summary>
    private static string HomePageUrl =>
        string.IsNullOrWhiteSpace(AppServices.CurrentSettings.HomePageUrl)
            ? Core.InternalPages.NewTabUrl
            : AppServices.CurrentSettings.HomePageUrl;

    public bool CanReopenClosedTab => _closedTabs.Count > 0;

    /// <summary>Ctrl+Shift+T: brings back the most recently closed tab at its old position, in its old group if that still exists.</summary>
    public void ReopenClosedTab()
    {
        if (!_closedTabs.TryPop(out var record) || record is null)
        {
            return;
        }

        var tab = new BrowserTabViewModel(record.Url, this)
        {
            GroupId = record.GroupId is { } groupId && Groups.Any(g => g.Id == groupId) ? groupId : null,
        };
        tab.IsPinned = record.IsPinned;
        if (!string.IsNullOrWhiteSpace(record.Title))
        {
            tab.Title = record.Title;
        }

        AttachTabHandlers(tab);
        Tabs.Insert(Math.Clamp(record.Index, 0, Tabs.Count), tab);
        ActivateTab(tab);
        OnPropertyChanged(nameof(CanReopenClosedTab));
    }

    /// <summary>Cycles the active tab forward (+1) or backward (-1) through <see cref="Tabs"/>, wrapping around. Used by Ctrl+Tab / Ctrl+Shift+Tab.</summary>
    public void ActivateAdjacentTab(int direction)
    {
        if (Tabs.Count == 0)
        {
            return;
        }

        var currentIndex = ActiveTab is null ? -1 : Tabs.IndexOf(ActiveTab);
        var nextIndex = ((currentIndex + direction) % Tabs.Count + Tabs.Count) % Tabs.Count;
        ActivateTab(Tabs[nextIndex]);
    }

    /// <summary>Used by Ctrl+1..Ctrl+8 to jump straight to a tab by its position.</summary>
    public void ActivateTabAtIndex(int index)
    {
        if (index >= 0 && index < Tabs.Count)
        {
            ActivateTab(Tabs[index]);
        }
    }

    /// <summary>Used by Ctrl+9, matching the browser convention of always jumping to the last tab regardless of count.</summary>
    public void ActivateLastTab()
    {
        if (Tabs.Count > 0)
        {
            ActivateTab(Tabs[^1]);
        }
    }

    /// <summary>Pinning is toggled by the tab itself (context menu), so the strip needs to react even without going through a TabManagerService method.</summary>
    private void AttachTabHandlers(BrowserTabViewModel tab)
    {
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BrowserTabViewModel.IsPinned))
            {
                RebuildTabStripItems();
            }
        };
    }

    /// <summary>
    /// Reopens the tabs (and groups) that were open on the previous shutdown.
    /// Every restored tab starts suspended — except the one that was active —
    /// so reopening a big session doesn't spin up several WebView2 processes
    /// at once; the rest load lazily as the user clicks into them.
    /// </summary>
    private void RestoreSession(
        IReadOnlyList<SessionGroupState> groupStates,
        IReadOnlyList<SessionTabState> tabStates,
        int activeIndex)
    {
        var groupIdMap = new Dictionary<Guid, TabGroup>();
        foreach (var groupState in groupStates)
        {
            var group = CreateGroup(groupState.Name, groupState.ColorHex, groupState.Icon);
            group.IsCollapsed = groupState.IsCollapsed;
            groupIdMap[groupState.Id] = group;
        }

        var restoredTabs = new List<BrowserTabViewModel>();
        foreach (var tabState in tabStates)
        {
            var url = IsLegacyBingHomePage(tabState.Url) ? HomePageUrl : tabState.Url;
            var tab = new BrowserTabViewModel(url, this) { IsSuspended = true };
            if (tabState.GroupId is { } persistedGroupId && groupIdMap.TryGetValue(persistedGroupId, out var group))
            {
                tab.GroupId = group.Id;
            }

            tab.IsPinned = tabState.IsPinned;
            if (!string.IsNullOrWhiteSpace(tabState.Title))
            {
                tab.Title = tabState.Title;
            }

            AttachTabHandlers(tab);
            Tabs.Add(tab);
            restoredTabs.Add(tab);
        }

        if (restoredTabs.Count == 0)
        {
            OpenTab();
            return;
        }

        var indexToActivate = activeIndex >= 0 && activeIndex < restoredTabs.Count ? activeIndex : 0;
        ActivateTab(restoredTabs[indexToActivate]);
    }

    /// <summary>
    /// A tab persisted by an older build that still pointed at Bing (the old
    /// hardcoded default) was, in practice, just a homepage tab that had never
    /// been navigated away from — restore it to the current homepage instead
    /// of freezing it on the legacy URL forever.
    /// </summary>
    private static bool IsLegacyBingHomePage(string url) =>
        url.Equals("https://www.bing.com", StringComparison.OrdinalIgnoreCase) ||
        url.Equals("https://www.bing.com/", StringComparison.OrdinalIgnoreCase);

    public void ActivateTab(BrowserTabViewModel tab)
    {
        var previous = ActiveTab;
        if (previous is not null)
        {
            previous.IsActive = false;
        }

        ActiveTab = tab;
        tab.IsActive = true;
        MarkLive(tab);

        if (previous is not null && previous != tab && Tabs.Contains(previous))
        {
            previous.OnLeftForAnotherTab();
        }

        tab.OnReturnedTo();
    }

    public void CloseTab(BrowserTabViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        _closedTabs.Push(new ClosedTabRecord(tab.AddressBarText, tab.Title, index, tab.GroupId, tab.IsPinned));
        OnPropertyChanged(nameof(CanReopenClosedTab));

        // Shuts its engine down now. Merely taking the page out of the window
        // doesn't: it would go on running (and playing) out of sight.
        tab.IsSuspended = true;

        Tabs.RemoveAt(index);
        _liveOrder.Remove(tab);

        if (Tabs.Count == 0)
        {
            OpenTab();
            return;
        }

        if (ActiveTab == tab)
        {
            var nextIndex = Math.Min(index, Tabs.Count - 1);
            ActivateTab(Tabs[nextIndex]);
        }
    }

    public TabGroup CreateGroup(string name, string colorHex, string? icon = null)
    {
        var group = new TabGroup(name, colorHex, icon);
        group.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TabGroup.IsCollapsed))
            {
                RebuildTabStripItems();
            }
            else if (e.PropertyName == nameof(TabGroup.ColorHex))
            {
                RefreshGroupContextMenu(group); // so the picker stops offering the color that's now already active
            }
        };
        Groups.Add(group);
        RefreshGroupContextMenu(group);
        return group;
    }

    /// <summary>Ungroups every member tab (they stay open) and removes the group itself. Any saved snapshot is untouched — it's independent on purpose.</summary>
    public void DeleteGroup(TabGroup group)
    {
        foreach (var tab in Tabs.Where(t => t.GroupId == group.Id).ToList())
        {
            tab.GroupId = null;
        }

        Groups.Remove(group);
    }

    private static readonly (string Name, string Hex)[] GroupColorChoices =
    {
        ("Bleu", "#4C8DFF"), ("Vert", "#4FE0A0"), ("Ambre", "#E0A52A"),
        ("Rouge", "#E04F4F"), ("Violet", "#B14FE0"), ("Cyan", "#4FD1E0"),
    };

    private void RefreshGroupContextMenu(TabGroup group)
    {
        group.ContextMenuItems.Clear();

        group.ContextMenuItems.Add(new TabContextMenuEntry(
            "Renommer...",
            new RelayCommand(() => group.IsEditingName = true)));

        // Opened once the context menu has finished closing: while it still holds the
        // mouse capture, handing it back would immediately close the picker again.
        group.ContextMenuItems.Add(new TabContextMenuEntry(
            "Changer l'icône...",
            new RelayCommand(() => Dispatcher.CurrentDispatcher.BeginInvoke(
                new Action(() => group.IsPickingIcon = true), DispatcherPriority.ApplicationIdle))));

        foreach (var (name, hex) in GroupColorChoices)
        {
            if (string.Equals(group.ColorHex, hex, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            group.ContextMenuItems.Add(new TabContextMenuEntry(
                $"Couleur : {name}",
                new RelayCommand(() => group.ColorHex = hex)));
        }

        group.ContextMenuItems.Add(new TabContextMenuEntry(
            "Enregistrer le groupe",
            new RelayCommand(() => SaveGroup(group))));

        var saved = SavedGroups.FirstOrDefault(g => g.Id == group.Id);
        if (saved is not null)
        {
            group.ContextMenuItems.Add(new TabContextMenuEntry(
                "Supprimer la sauvegarde",
                new RelayCommand(() => DeleteSavedGroup(saved))));
        }

        group.ContextMenuItems.Add(new TabContextMenuEntry(
            "Supprimer le groupe",
            new RelayCommand(() => DeleteGroup(group))));
    }

    private void RebuildSavedGroupMenuItems()
    {
        SavedGroupMenuItems.Clear();

        foreach (var saved in SavedGroups)
        {
            var capturedSaved = saved;
            SavedGroupMenuItems.Add(new TabContextMenuEntry(
                $"Ouvrir « {saved.Name} »",
                new RelayCommand(() => OpenSavedGroup(capturedSaved))));
            SavedGroupMenuItems.Add(new TabContextMenuEntry(
                $"Supprimer « {saved.Name} »",
                new RelayCommand(() => DeleteSavedGroup(capturedSaved))));
        }
    }

    public void CreateGroupForTab(BrowserTabViewModel tab)
    {
        var color = GroupColorChoices[Groups.Count % GroupColorChoices.Length].Hex;
        var group = CreateGroup($"Groupe {Groups.Count + 1}", color);
        AssignToGroup(tab, group);
    }

    public void AssignToGroup(BrowserTabViewModel tab, TabGroup group)
    {
        tab.GroupId = group.Id;
        RebuildTabStripItems();
    }

    public void RemoveFromGroup(BrowserTabViewModel tab)
    {
        tab.GroupId = null;
        RebuildTabStripItems();
    }

    public void ToggleGroupCollapsed(TabGroup group) => group.IsCollapsed = !group.IsCollapsed;

    /// <summary>Moves <paramref name="source"/> to just before (or after) <paramref name="target"/> in the tab strip, adopting the target's group if different.</summary>
    public void ReorderTab(BrowserTabViewModel source, BrowserTabViewModel target, bool insertAfter = false)
    {
        if (source == target || !Tabs.Contains(source) || !Tabs.Contains(target))
        {
            return;
        }

        Tabs.Remove(source);
        var targetIndex = Tabs.IndexOf(target);
        source.GroupId = target.GroupId;
        Tabs.Insert(insertAfter ? targetIndex + 1 : targetIndex, source);
        RebuildTabStripItems();
    }

    /// <summary>
    /// Dropping one tab onto another (center of the row, not the edge) groups
    /// them, matching Chrome/Edge tab-group UX. If the target is already in a
    /// group, the source joins that group; otherwise a fresh group is created
    /// for both.
    /// </summary>
    public void GroupTabs(BrowserTabViewModel source, BrowserTabViewModel target)
    {
        if (source == target || !Tabs.Contains(source) || !Tabs.Contains(target))
        {
            return;
        }

        TabGroup group;
        if (target.GroupId is { } existingGroupId && Groups.FirstOrDefault(g => g.Id == existingGroupId) is { } existingGroup)
        {
            group = existingGroup;
        }
        else
        {
            var color = GroupColorChoices[Groups.Count % GroupColorChoices.Length].Hex;
            group = CreateGroup($"Groupe {Groups.Count + 1}", color);
            target.GroupId = group.Id;
        }

        source.GroupId = group.Id;

        Tabs.Remove(source);
        var targetIndex = Tabs.IndexOf(target);
        Tabs.Insert(targetIndex + 1, source);
        RebuildTabStripItems();
    }

    /// <summary>
    /// Drag-and-drop of a whole group: moves <paramref name="source"/> (with all
    /// its tabs, which follow their group in the strip) just before or after
    /// <paramref name="target"/>. Groups always sit below ungrouped tabs, so they
    /// only ever reorder among themselves; the order is what the session saves.
    /// </summary>
    public void MoveGroup(TabGroup source, TabGroup target, bool after)
    {
        var from = Groups.IndexOf(source);
        if (ListReorder.MoveDestination(from, Groups.IndexOf(target), after, Groups.Count) is { } destination)
        {
            Groups.Move(from, destination);
        }
    }

    /// <summary>A tab dropped on a group's header joins that group, at its end.</summary>
    public void MoveTabToGroup(BrowserTabViewModel tab, TabGroup group)
    {
        if (!Tabs.Contains(tab) || !Groups.Contains(group))
        {
            return;
        }

        tab.IsPinned = false;
        tab.GroupId = group.Id;

        var lastMember = Tabs.LastOrDefault(t => t != tab && t.GroupId == group.Id);
        if (lastMember is not null)
        {
            Tabs.Remove(tab);
            Tabs.Insert(Tabs.IndexOf(lastMember) + 1, tab);
        }

        group.IsCollapsed = false;
        RebuildTabStripItems();
    }

    /// <summary>Persists <paramref name="group"/> and its current tabs' URLs so it can be reopened later via <see cref="OpenSavedGroup"/>.</summary>
    public void SaveGroup(TabGroup group)
    {
        var urls = Tabs.Where(t => t.GroupId == group.Id).Select(t => t.AddressBarText).ToList();
        if (urls.Count == 0)
        {
            return;
        }

        var existing = SavedGroups.FirstOrDefault(g => g.Id == group.Id);
        if (existing is not null)
        {
            SavedGroups.Remove(existing);
        }

        SavedGroups.Add(new SavedTabGroup { Id = group.Id, Name = group.Name, ColorHex = group.ColorHex, Icon = group.Icon, Urls = urls });
        PersistSavedGroups();
    }

    public void DeleteSavedGroup(SavedTabGroup saved)
    {
        SavedGroups.Remove(saved);
        PersistSavedGroups();
    }

    /// <summary>Reopens a saved group as a new live group, all tabs suspended except the first — same lazy-load approach as session restore.</summary>
    public void OpenSavedGroup(SavedTabGroup saved)
    {
        var group = CreateGroup(saved.Name, saved.ColorHex, saved.Icon);

        BrowserTabViewModel? firstTab = null;
        foreach (var url in saved.Urls)
        {
            var tab = new BrowserTabViewModel(url, this) { IsSuspended = true, GroupId = group.Id };
            AttachTabHandlers(tab);
            Tabs.Add(tab);
            firstTab ??= tab;
        }

        if (firstTab is not null)
        {
            ActivateTab(firstTab);
        }
    }

    private void PersistSavedGroups()
    {
        if (IsPrivate || !PersistsToSettings)
        {
            return; // Never let a private (or secondary-window) throwaway AppSettings overwrite the real settings.json.
        }

        _settings.SavedGroups = SavedGroups.ToList();
        AppServices.Settings.Save(_settings);
    }

    private void MarkLive(BrowserTabViewModel tab)
    {
        tab.IsSuspended = false;
        tab.LastActivatedAt = DateTimeOffset.Now;

        if (tab.IsPinned)
        {
            return; // pinned tabs stay outside the LRU live-set — always live, never evicted.
        }

        _liveOrder.Remove(tab);
        _liveOrder.Insert(0, tab);

        while (_liveOrder.Count > MaxLiveTabs)
        {
            var evictIndex = -1;
            for (var i = _liveOrder.Count - 1; i >= 0; i--)
            {
                if (!_liveOrder[i].IsPlayingAudio && !_liveOrder[i].IsInAutoPictureInPicture)
                {
                    evictIndex = i;
                    break;
                }
            }

            if (evictIndex < 0)
            {
                break; // every live tab is currently playing audio — exceed the cap rather than cut one off.
            }

            var evicted = _liveOrder[evictIndex];
            _liveOrder.RemoveAt(evictIndex);
            evicted.IsSuspended = true;
        }
    }

    private void SuspendIdleTabs()
    {
        var now = DateTimeOffset.Now;
        for (var i = _liveOrder.Count - 1; i >= 0; i--)
        {
            var tab = _liveOrder[i];
            if (tab == ActiveTab || tab.IsPinned || tab.IsPlayingAudio || tab.IsInAutoPictureInPicture)
            {
                continue;
            }

            if (IdleSuspendThreshold is { } threshold && now - tab.LastActivatedAt > threshold)
            {
                _liveOrder.RemoveAt(i);
                tab.IsSuspended = true;
            }
        }
    }

    private void RebuildTabStripItems()
    {
        TabStripItems.Clear();

        foreach (var tab in Tabs.Where(t => t.IsPinned))
        {
            TabStripItems.Add(tab);
        }

        foreach (var tab in Tabs.Where(t => !t.IsPinned && t.GroupId is null))
        {
            TabStripItems.Add(tab);
        }

        foreach (var group in Groups)
        {
            TabStripItems.Add(group);

            if (group.IsCollapsed)
            {
                continue;
            }

            foreach (var tab in Tabs.Where(t => !t.IsPinned && t.GroupId == group.Id))
            {
                TabStripItems.Add(tab);
            }
        }
    }
}
