using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RCynQ.Core.Api;
using RCynQ.Core.Enums;
using RCynQ.Core.Exceptions;
using RCynQ.Core.State;
using RCynQ.Localization;
using RCynQ.MergeTools;
using RCynQ.UI.Enums;
using RCynQ.UI.Services.Api;
using RCynQ.UI.Services.Configuration;
using RCynQ.UI.Services.Dialogs;
using RCynQ.UI.Services.Merging;
using RCynQ.UI.ViewModels.Commits;
using RCynQ.UI.ViewModels.Dialogs;
using RCynQ.UI.ViewModels.Formatting;
using RCynQ.UI.ViewModels.Items;

namespace RCynQ.UI.ViewModels.Pages;

/// <summary>
/// The synchronization tab: pending files, sending, patch history, diff viewing and conflict resolution.
/// </summary>
public sealed partial class SyncViewModel : PageViewModelBase, IChangedFolderOwner, IChangedFileActions
{
    /// <summary>The number of patches the history loads at a time.</summary>
    public const int HISTORY_PAGE_SIZE = 20;

    /// <summary>The number of patches the collapsed history shows.</summary>
    public const int COLLAPSED_HISTORY_ROWS = 3;

    /// <summary>The name the file picker suggests for a patch.</summary>
    public const string PATCH_FILE_NAME = "changes.patch";

    /// <summary>The API client.</summary>
    private readonly IServiceApiClient _api;

    /// <summary>The dialog service.</summary>
    private readonly IDialogService _dialogs;

    /// <summary>The store of the interface settings, or <see langword="null"/> when the choices are not kept.</summary>
    private readonly IUiSettingsStore? _uiSettings;

    /// <summary>The merge tools of the machine, or <see langword="null"/> when merging in a tool is not offered.</summary>
    private readonly IMergeToolPreferences? _mergeTools;

    /// <summary>Runs a merge in a merge tool, or <see langword="null"/> when merging in a tool is not offered.</summary>
    private readonly ExternalMergeCoordinator? _merges;

    /// <summary>Where the diff of a changed file is shown, or <see langword="null"/> for the window of RCynQ.</summary>
    private readonly IChangesViewPreferences? _changesView;

    /// <summary>Shows a diff in a merge tool, or <see langword="null"/> when a diff is shown only in RCynQ.</summary>
    private readonly ExternalDiffCoordinator? _diffs;

    /// <summary>The files whose changes are being chosen in a merge tool now, by path.</summary>
    private readonly HashSet<string> _choosing = new(StringComparer.Ordinal);

    /// <summary>
    /// The files something is being done with now (a diff, a choice of changes, a revert), by path, with how many such
    /// works each one has; their rows show it and keep the other actions closed until the work ends.
    /// </summary>
    private readonly Dictionary<string, int> _working = new(StringComparer.Ordinal);

    /// <summary>The folders the user closed in the tree, by path.</summary>
    private readonly HashSet<string> _collapsedFolders = new(StringComparer.Ordinal);

    /// <summary>
    /// The folders the user closed while a filter is typed; forgotten when the filter changes, so every folder with a
    /// match opens.
    /// </summary>
    private readonly HashSet<string> _collapsedWhileFiltering = new(StringComparer.Ordinal);

    /// <summary>The role badge text.</summary>
    [ObservableProperty]
    private string _roleText = "—";

    /// <summary>The last synchronization time, or <see langword="null"/> when there was none.</summary>
    private DateTimeOffset? _lastSync;

    /// <summary>The sync base of the node; <see langword="null"/> until the first refresh.</summary>
    private SyncBaseStatus? _syncBase;

    /// <summary>The role of the node; <see langword="null"/> until the first refresh.</summary>
    private NodeRole? _role;

    /// <summary>
    /// Whether the full state was asked for since the last load, so the next load asks the node to look at the working tree
    /// instead of reading the state it has just captured; see <see cref="ShowCapturedAsync"/>.
    /// </summary>
    private bool _fullWanted;

    /// <summary>Whether the rows of the changed files were made with the changes revertible, to make them again when that changes.</summary>
    private bool _listedRevertible;

    /// <summary>Whether many files are checked at once, so what depends on the check marks is updated once at the end.</summary>
    private bool _isBatchSelecting;

    /// <summary>Grows each time a refresh replaces the history, so a page loaded meanwhile is not added to the new list.</summary>
    private int _historyVersion;

    /// <summary>The number of conflicting incoming patches.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflicts))]
    private int _conflictCount;

    /// <summary>Whether the user picks the files to send or to save by check marks; otherwise every changed file goes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChosenFiles))]
    [NotifyPropertyChangedFor(nameof(CountText))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    [NotifyCanExecuteChangedFor(nameof(SavePatchCommand))]
    private bool _isSelectionMode;

    /// <summary>Whether the changed files are shown as a tree of folders; otherwise as a flat list of paths.</summary>
    [ObservableProperty]
    private bool _isTreeView;

    /// <summary>Whether the search line under the title of the changed files is shown.</summary>
    [ObservableProperty]
    private bool _isSearchOpen;

    /// <summary>The text the paths of the shown files contain.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFiltering))]
    [NotifyPropertyChangedFor(nameof(CountText))]
    [NotifyPropertyChangedFor(nameof(NoMatchesText))]
    private string _filterText = string.Empty;

    /// <summary>Whether the whole loaded history is shown; otherwise only its newest rows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMoreHistory))]
    [NotifyPropertyChangedFor(nameof(HistoryToggleTip))]
    private bool _isHistoryExpanded;

    /// <summary>Whether the service has older patches than the loaded ones.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMoreHistory))]
    [NotifyPropertyChangedFor(nameof(CanToggleHistory))]
    private bool _hasMoreHistory;

    /// <summary>Whether older patches are being loaded.</summary>
    [ObservableProperty]
    private bool _isLoadingMoreHistory;

    /// <summary>
    /// Initializes a new instance of the <see cref="SyncViewModel"/> class.
    /// </summary>
    /// <param name="localizer">The localizer of the texts.</param>
    /// <param name="api">The API client.</param>
    /// <param name="dialogs">The dialog service.</param>
    /// <param name="uiSettings">The store that keeps how the changed files are laid out, or <see langword="null"/>.</param>
    /// <param name="mergeTools">The merge tools of the machine, or <see langword="null"/> when merging in a tool is not offered.</param>
    /// <param name="merges">Runs a merge in a merge tool, or <see langword="null"/> when merging in a tool is not offered.</param>
    /// <param name="changesView">Where the diff of a changed file is shown, or <see langword="null"/> for the window of RCynQ.</param>
    /// <param name="diffs">Shows a diff in a merge tool, or <see langword="null"/> when a diff is shown only in RCynQ.</param>
    public SyncViewModel(
        ILocalizer localizer,
        IServiceApiClient api,
        IDialogService dialogs,
        IUiSettingsStore? uiSettings = null,
        IMergeToolPreferences? mergeTools = null,
        ExternalMergeCoordinator? merges = null,
        IChangesViewPreferences? changesView = null,
        ExternalDiffCoordinator? diffs = null)
        : base(localizer)
    {
        _api = api;
        _dialogs = dialogs;
        _uiSettings = uiSettings;
        _mergeTools = mergeTools;
        _merges = merges;
        _changesView = changesView;
        _diffs = diffs;
        _isTreeView = ChangedFilesLayoutSetting.IsTree(uiSettings);
        ChangedFiles.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasNoChangedFiles));
            OnPropertyChanged(nameof(CountText));
        };
        Rows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoMatches));
        History.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasNoHistory));
            OnPropertyChanged(nameof(CanToggleHistory));
        };
        Commits = new UnsentCommitListViewModel(localizer);
        Commits.SelectionChanged += (_, _) =>
        {
            SendCommitsCommand.NotifyCanExecuteChanged();
            RollBackCommitsCommand.NotifyCanExecuteChanged();
        };
    }

    /// <summary>Gets the commits of the current branch the Origin does not have yet (Workstation).</summary>
    public UnsentCommitListViewModel Commits { get; }

    /// <summary>Gets the received delivery of commits that waits to be applied on this node, or <see langword="null"/>.</summary>
    public PatchHistoryItemViewModel? WaitingCommits => History.FirstOrDefault(item => item.CanApplyCommits);

    /// <summary>Gets a value indicating whether received commits wait to be applied on this node.</summary>
    public bool HasWaitingCommits => WaitingCommits is not null;

    /// <summary>Gets the banner text about the received commits that wait.</summary>
    public string WaitingCommitsText => WaitingCommits?.Patch.Commits is { } commits
        ? Localizer.Format("Commits.WaitingBanner", commits.Commits.Count, commits.Branch, LocalizedText.Render(WaitingCommits.Patch.Error, Localizer) ?? string.Empty)
        : string.Empty;

    /// <summary>Gets the files that differ from the Git commit: the ones waiting to be sent and the ones the neighbour already has.</summary>
    public ObservableCollection<ChangedFileItemViewModel> ChangedFiles { get; } = new();

    /// <summary>Gets the rows on screen: the files that pass the filter, as a flat list or as a tree with folder rows.</summary>
    public ObservableCollection<ChangedRowViewModel> Rows { get; } = new();

    /// <summary>Gets the loaded part of the patch history, newest first.</summary>
    public ObservableCollection<PatchHistoryItemViewModel> History { get; } = new();

    /// <summary>Gets the patches on screen: the newest ones while the history is collapsed, all the loaded ones otherwise.</summary>
    public ObservableCollection<PatchHistoryItemViewModel> ShownHistory { get; } = new();

    /// <summary>Gets the last synchronization time in the language of the user.</summary>
    public string LastSyncText => DisplayText.Time(Localizer, _lastSync);

    /// <summary>Gets a value indicating whether there are no local changes.</summary>
    public bool HasNoChangedFiles => ChangedFiles.Count == 0;

    /// <summary>Gets a value indicating whether the list is narrowed by a filter.</summary>
    public bool IsFiltering => ChangedFileRows.Normalize(FilterText).Length > 0;

    /// <summary>Gets a value indicating whether there are changed files, but none of them passes the filter.</summary>
    public bool HasNoMatches => ChangedFiles.Count > 0 && Rows.Count == 0;

    /// <summary>Gets the text shown when no file passes the filter.</summary>
    public string NoMatchesText => Localizer.Format("Sync.NoMatches", ChangedFileRows.Normalize(FilterText));

    /// <summary>Gets the number of files checked to be sent.</summary>
    public int SelectedCount => ChangedFiles.Count(file => file.IsSelected);

    /// <summary>Gets a value indicating whether there is something to send or to save: a changed file, and with check marks a checked one.</summary>
    public bool HasChosenFiles => ChangedFiles.Count > 0 && (!IsSelectionMode || SelectedCount > 0);

    /// <summary>Gets the number of files next to the title of the list, or an empty text when there are none.</summary>
    public string CountText
    {
        get
        {
            if (ChangedFiles.Count == 0)
            {
                return string.Empty;
            }

            if (IsSelectionMode)
            {
                return $"({Localizer.Format("Sync.SelectedOf", SelectedCount, ChangedFiles.Count)})";
            }

            return IsFiltering
                ? $"({Localizer.Format("Sync.FoundOf", VisibleFiles().Count(), ChangedFiles.Count)})"
                : $"({DisplayText.Count(Localizer, "Sync.FileCount", ChangedFiles.Count)})";
        }
    }

    /// <summary>Gets a value indicating whether the history is empty.</summary>
    public bool HasNoHistory => History.Count == 0;

    /// <summary>Gets a value indicating whether the history has more rows than the collapsed one shows.</summary>
    public bool CanToggleHistory => History.Count > COLLAPSED_HISTORY_ROWS || HasMoreHistory;

    /// <summary>Gets a value indicating whether older patches can be loaded below the shown ones.</summary>
    public bool CanLoadMoreHistory => IsHistoryExpanded && HasMoreHistory;

    /// <summary>Gets the tool tip of the button that expands or collapses the history.</summary>
    public string HistoryToggleTip => Localizer.Get(IsHistoryExpanded ? "Sync.HistoryCollapse" : "Sync.HistoryExpand");

    /// <summary>Gets a value indicating whether conflicting patches wait for a decision.</summary>
    public bool HasConflicts => ConflictCount > 0;

    /// <summary>Gets a value indicating whether patches cannot be exchanged yet because there is no sync base.</summary>
    public bool NeedsSyncBase => _syncBase is { IsReady: false };

    /// <summary>Gets why there is no sync base, in the language of the service.</summary>
    public string SyncBaseProblem => _syncBase?.Problem ?? string.Empty;

    /// <summary>Gets a value indicating whether a manual snapshot may be taken, because the working tree has no Git.</summary>
    public bool CanCreateManualBaseline => _syncBase is { CanCreateManual: true };

    /// <summary>Gets a value indicating whether the sync base may be rebuilt: from the Git commit, or as a new manual snapshot.</summary>
    public bool CanRebuildBaseline => _syncBase is { IsReady: true };

    /// <summary>Gets the name of the rebuild action, the title of the tool tip of its button.</summary>
    public string RebuildButtonText => Localizer.Get(_syncBase is { Mode: SyncBaseMode.Git } ? "Sync.RebuildBase" : "Sync.RecreateBaseline");

    /// <inheritdoc />
    public bool CanRevertChanges => _role == NodeRole.Workstation && _syncBase is { Mode: SyncBaseMode.Git };

    /// <summary>Gets the role of the node the changes go to: the Origin of a Workstation, the Workstation of an Origin.</summary>
    private NodeRole PeerRole => _role == NodeRole.Origin ? NodeRole.Workstation : NodeRole.Origin;

    /// <summary>Gets where the sync base comes from, for the header.</summary>
    public string SyncBaseText => _syncBase switch
    {
        { Mode: SyncBaseMode.Git } git => Localizer.Format("Sync.BaseGit", git.Branch ?? "HEAD", ShortCommit(git.Commit)),
        { Mode: SyncBaseMode.Manual } => Localizer.Get("Sync.BaseManual"),
        { } => Localizer.Get("Sync.BaseNone"),
        null => "—"
    };

    /// <summary>
    /// Shows the state the node has just captured (it watches the working tree and tells when it looked at it), without
    /// asking it to look again; a full refresh asked for meanwhile still looks.
    /// </summary>
    /// <remarks>
    /// Never asks for the full state by itself: that look would be told as captured too, and the page would ask again and
    /// again.
    /// </remarks>
    /// <returns>A task that completes when the page shows that state.</returns>
    public Task ShowCapturedAsync() => ScheduleRefreshAsync();

    /// <inheritdoc />
    protected override void OnRefreshRequested() => _fullWanted = true;

    /// <inheritdoc />
    protected override Task<bool> LoadAsync() => RunQuietAsync(async () =>
    {
        // Taken before the first request: a refresh asked for meanwhile decides for itself in the next round.
        var full = _fullWanted;
        _fullWanted = false;

        var status = full ? await _api.GetStateAsync() : await _api.GetStateSummaryAsync();
        if (status.IsPreliminary)
        {
            // The node has not looked at this working tree yet (a repository was just switched to); it looks now and tells
            // when it is done, so the page keeps what it shows until then.
            return;
        }

        _role = status.Role;
        RoleText = status.Role.ToString();
        _lastSync = new[] { status.State.LastSentAtUtc, status.State.LastReceivedAtUtc }.Max();
        OnPropertyChanged(nameof(LastSyncText));
        ApplySyncBase(status.SyncBase);
        ConflictCount = status.ConflictPendingCount;

        // A service of an older version reports only what is pending.
        var files = status.ChangedFiles ?? status.PendingChanges.Select(change => new ChangedFile(change.Kind, change.Path, false)).ToArray();
        ShowChangedFiles(files);

        // A choice of changes made on a version the other node no longer has was dropped by the service: the user hears of it once.
        if (status.ResetPartials is { Count: > 0 } resets)
        {
            InfoMessage = Localizer.Format("Sync.PartialsReset", string.Join(", ", resets), PeerRole);
        }

        OnSelectionChanged();

        // As many patches as are on screen are asked for again, so a refresh keeps the pages the user loaded; one more
        // than that tells whether older ones exist.
        var shown = Math.Clamp(History.Count, HISTORY_PAGE_SIZE, ApiLimits.MAX_PATCHES_PAGE - 1);

        // Fetched first, then replaced in one go. Two refreshes often overlap (a patch event arrives while the page is
        // refreshed after a send); clearing before the request would let both clear and then both add, doubling the list.
        var patches = await _api.GetPatchesAsync(0, shown + 1);
        _historyVersion++;
        History.Clear();
        foreach (var patch in patches.Take(shown))
        {
            History.Add(new PatchHistoryItemViewModel(Localizer, patch));
        }

        HasMoreHistory = patches.Count > shown;
        UpdateShownHistory();
        OnWaitingCommitsChanged();

        // Only a Workstation sends its commits; the answer says whether there are any and whether they can go.
        if (status.Role == NodeRole.Workstation)
        {
            Commits.Load(await _api.GetUnsentCommitsAsync());
        }
    });

    /// <inheritdoc />
    public override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(SyncBaseText));
        OnPropertyChanged(nameof(RebuildButtonText));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(NoMatchesText));
        OnPropertyChanged(nameof(HistoryToggleTip));
        OnPropertyChanged(nameof(WaitingCommitsText));
        Commits.RefreshTexts();
        foreach (var item in History)
        {
            item.RefreshTexts();
        }
    }

    /// <inheritdoc />
    public bool IsFolderExpanded(string path) => !CollapsedFolders().Contains(path);

    /// <inheritdoc />
    public void ToggleFolder(ChangedFolderItemViewModel folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        var collapsed = CollapsedFolders();
        if (!collapsed.Remove(folder.Path))
        {
            collapsed.Add(folder.Path);
        }

        RebuildRows();
    }

    /// <inheritdoc />
    public void SetSelected(IReadOnlyList<ChangedFileItemViewModel> files, bool selected)
    {
        ArgumentNullException.ThrowIfNull(files);

        _isBatchSelecting = true;
        try
        {
            foreach (var file in files)
            {
                file.IsSelected = selected;
            }
        }
        finally
        {
            _isBatchSelecting = false;
        }

        OnSelectionChanged();
    }

    /// <summary>
    /// Sends the changed files: the checked ones in selection mode, all of them otherwise.
    /// </summary>
    /// <returns>A task representing the operation.</returns>
    [RelayCommand(CanExecute = nameof(HasChosenFiles))]
    private async Task SendAsync()
    {
        var paths = ChosenPaths();
        if (await RunSafeAsync(async () => InfoMessage = (await _api.SendPatchAsync(paths)).Message))
        {
            SetSelected(ChangedFiles, false);
            NotifyDataChanged();
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Asks how to save the changes and saves them to a patch file; the dialog is gone by the time the work starts.
    /// </summary>
    /// <returns>A task that completes when the patch is saved or the user gave up.</returns>
    [RelayCommand(CanExecute = nameof(HasChosenFiles))]
    private async Task SavePatchAsync()
    {
        var dialog = new SavePatchDialogViewModel(() => _dialogs.PickPatchToSaveAsync(Localizer.Get("SavePatch.Title"), PATCH_FILE_NAME, Localizer.Get("PatchFile.FileType")));
        if (await _dialogs.ShowSavePatchDialogAsync(dialog) && dialog.PatchPath is { } file)
        {
            await WritePatchAsync(file, dialog.KeepChanges);
        }
    }

    /// <summary>
    /// Writes the patch of the chosen files. The changes leave the working branch only after the file is written.
    /// </summary>
    /// <param name="file">The file the patch goes to.</param>
    /// <param name="keepChanges">Whether the changes stay in the working branch.</param>
    /// <returns>A task representing the operation.</returns>
    private async Task WritePatchAsync(string file, bool keepChanges)
    {
        var paths = ChosenPaths();
        var saved = await RunSafeAsync(async () =>
        {
            var patch = await _api.BuildPatchFileAsync(paths);
            if (patch.Length == 0)
            {
                InfoMessage = Localizer.Get("SavePatch.Nothing");
                return;
            }

            await File.WriteAllBytesAsync(file, patch);
            if (keepChanges)
            {
                SuccessMessage = Localizer.Format("SavePatch.Saved", file);
                return;
            }

            var removed = await _api.ApplyPatchFileAsync(patch, null, reverse: true);
            if (removed.Succeeded)
            {
                SuccessMessage = Localizer.Format("SavePatch.SavedAndRemoved", file);
            }
            else
            {
                ErrorMessage = Localizer.Format("SavePatch.SavedNotRemoved", file, removed.Message);
            }
        });

        if (saved)
        {
            NotifyDataChanged();
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Switches the check marks in front of the files on or off; switching them off forgets the choice, so everything is sent again.
    /// </summary>
    [RelayCommand]
    private void ToggleSelectionMode()
    {
        IsSelectionMode = !IsSelectionMode;
        if (!IsSelectionMode)
        {
            SetSelected(ChangedFiles, false);
        }
    }

    /// <summary>
    /// Checks every file that passes the filter.
    /// </summary>
    [RelayCommand]
    private void SelectAll() => SetSelected(VisibleFiles().ToArray(), true);

    /// <summary>
    /// Unchecks every file that passes the filter.
    /// </summary>
    [RelayCommand]
    private void ClearSelection() => SetSelected(VisibleFiles().ToArray(), false);

    /// <summary>
    /// Shows the changed files as a flat list of paths.
    /// </summary>
    [RelayCommand]
    private void ShowFlat() => IsTreeView = false;

    /// <summary>
    /// Shows the changed files as a tree of folders.
    /// </summary>
    [RelayCommand]
    private void ShowTree() => IsTreeView = true;

    /// <summary>
    /// Shows the search line, or hides it and drops the filter.
    /// </summary>
    [RelayCommand]
    private void ToggleSearch() => IsSearchOpen = !IsSearchOpen;

    /// <summary>
    /// Hides the search line and drops the filter.
    /// </summary>
    [RelayCommand]
    private void CloseSearch() => IsSearchOpen = false;

    /// <summary>
    /// Drops the filter, keeping the search line open.
    /// </summary>
    [RelayCommand]
    private void ClearFilter() => FilterText = string.Empty;

    /// <summary>
    /// Expands the history to every loaded patch, or collapses it to the newest ones.
    /// </summary>
    [RelayCommand]
    private void ToggleHistory() => IsHistoryExpanded = !IsHistoryExpanded;

    /// <summary>
    /// Loads the next page of older patches below the shown ones.
    /// </summary>
    /// <returns>A task representing the operation.</returns>
    [RelayCommand]
    private async Task LoadMoreHistoryAsync()
    {
        if (!CanLoadMoreHistory || IsLoadingMoreHistory)
        {
            return;
        }

        IsLoadingMoreHistory = true;
        try
        {
            var version = _historyVersion;
            await RunQuietAsync(async () =>
            {
                var patches = await _api.GetPatchesAsync(History.Count, HISTORY_PAGE_SIZE + 1);

                // A refresh replaced the list meanwhile: the page no longer follows it.
                if (version != _historyVersion)
                {
                    return;
                }

                // A patch that arrived meanwhile moves the older ones down, so a row of the page may already be shown.
                var known = History.Select(item => item.Id).ToHashSet();
                foreach (var patch in patches.Take(HISTORY_PAGE_SIZE).Where(patch => !known.Contains(patch.Id)))
                {
                    History.Add(new PatchHistoryItemViewModel(Localizer, patch));
                }

                HasMoreHistory = patches.Count > HISTORY_PAGE_SIZE;
                UpdateShownHistory();
            });
        }
        finally
        {
            IsLoadingMoreHistory = false;
        }
    }

    /// <summary>
    /// Shows or hides the check marks of the rows.
    /// </summary>
    /// <param name="value">Whether the user picks the files to send.</param>
    partial void OnIsSelectionModeChanged(bool value)
    {
        foreach (var file in ChangedFiles)
        {
            file.IsSelectable = value;
        }

        foreach (var folder in Rows.OfType<ChangedFolderItemViewModel>())
        {
            folder.IsSelectable = value;
        }
    }

    /// <summary>
    /// Lays the rows out again in the chosen way and keeps the choice for the next start.
    /// </summary>
    /// <param name="value">Whether the files are shown as a tree.</param>
    partial void OnIsTreeViewChanged(bool value)
    {
        RebuildRows();
        ChangedFilesLayoutSetting.Save(_uiSettings, value);
    }

    /// <summary>
    /// Drops the filter when the search line is hidden, so no file stays hidden without a visible reason.
    /// </summary>
    /// <param name="value">Whether the search line is shown.</param>
    partial void OnIsSearchOpenChanged(bool value)
    {
        if (!value)
        {
            FilterText = string.Empty;
        }
    }

    /// <summary>
    /// Shows the files that pass the new filter, with every folder that holds one of them open.
    /// </summary>
    /// <param name="value">The text of the filter.</param>
    partial void OnFilterTextChanged(string value)
    {
        _collapsedWhileFiltering.Clear();
        RebuildRows();
    }

    /// <summary>
    /// Shows the newest patches or all the loaded ones.
    /// </summary>
    /// <param name="value">Whether the history is expanded.</param>
    partial void OnIsHistoryExpandedChanged(bool value) => UpdateShownHistory();

    /// <summary>
    /// Lists the files that pass the filter, in the order of the service.
    /// </summary>
    /// <returns>The files.</returns>
    private IEnumerable<ChangedFileItemViewModel> VisibleFiles()
    {
        var filter = FilterText;
        return ChangedFiles.Where(file => ChangedFileRows.Matches(file.Path, filter));
    }

    /// <summary>
    /// Gets the set of closed folders that applies now: the one of the filter while a filter is typed.
    /// </summary>
    /// <returns>The set of paths.</returns>
    private HashSet<string> CollapsedFolders() => IsFiltering ? _collapsedWhileFiltering : _collapsedFolders;

    /// <summary>
    /// Shows the changed files the service reported, keeping the check marks. When nothing changed since the last refresh
    /// the rows stay as they are: making them again would close a menu the user opened on a file, and a refresh comes
    /// often (each time the window is activated, for example after a dialog closes).
    /// </summary>
    /// <param name="files">The changed files.</param>
    private void ShowChangedFiles(IReadOnlyList<ChangedFile> files)
    {
        var revertible = CanRevertChanges;
        if (revertible == _listedRevertible && ChangedFiles.Select(file => file.File).SequenceEqual(files))
        {
            return;
        }

        var selected = ChangedFiles.Where(file => file.IsSelected).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        ChangedFiles.Clear();
        foreach (var file in files)
        {
            ChangedFiles.Add(new ChangedFileItemViewModel(file, OnSelectionChanged, this)
            {
                IsSelectable = IsSelectionMode,
                IsSelected = selected.Contains(file.Path),
                IsWorking = _working.ContainsKey(file.Path)
            });
        }

        _listedRevertible = revertible;
        RebuildRows();
    }

    /// <summary>
    /// Lays the rows out again from the changed files, the filter, the chosen layout and the closed folders.
    /// </summary>
    private void RebuildRows()
    {
        var rows = IsTreeView ? ChangedFileRows.Tree(VisibleFiles(), this) : ChangedFileRows.Flat(VisibleFiles());

        Rows.Clear();
        foreach (var row in rows)
        {
            row.IsSelectable = IsSelectionMode;
            Rows.Add(row);
        }

        OnPropertyChanged(nameof(CountText));
    }

    /// <summary>
    /// Fills the shown history from the loaded one.
    /// </summary>
    private void UpdateShownHistory()
    {
        var shown = IsHistoryExpanded ? History.ToArray() : History.Take(COLLAPSED_HISTORY_ROWS).ToArray();

        ShownHistory.Clear();
        foreach (var item in shown)
        {
            ShownHistory.Add(item);
        }
    }

    /// <inheritdoc />
    public Task ShowDiffAsync(ChangedFileItemViewModel file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return WorkOnAsync(file.Path, async () =>
        {
            if (await DiffToolAsync() is { } tool)
            {
                await RunSafeAsync(() => StartToolAsync(() => _diffs!.ShowAsync(file.Path, tool, PeerRole)));
                return;
            }

            await ShowDiffInWindowAsync(file);
        });
    }

    /// <inheritdoc />
    public Task ChooseChangesAsync(ChangedFileItemViewModel file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return WorkOnAsync(file.Path, async () =>
        {
            if (await DiffToolAsync() is { } tool)
            {
                await ChooseInToolAsync(file, tool);
                return;
            }

            await ShowDiffInWindowAsync(file);
        });
    }

    /// <inheritdoc />
    public Task ChooseAllChangesAsync(ChangedFileItemViewModel file)
    {
        ArgumentNullException.ThrowIfNull(file);

        return WorkOnAsync(file.Path, async () =>
        {
            if (await RunSafeAsync(() => _api.ResetPartialAsync(file.Path)))
            {
                TakeIn(file.Path);
                await RefreshAsync();
            }
        });
    }

    /// <inheritdoc />
    public async Task RevertChangesAsync(ChangedFileItemViewModel file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!CanRevertChanges)
        {
            return;
        }

        var dialog = new DangerConfirmDialogViewModel(
            Localizer.Get("Sync.RevertTitle"),
            Localizer.Format("Sync.RevertMessage", file.Path),
            Localizer.Get("Sync.RevertIrreversible"),
            Localizer.Get("Sync.RevertConfirm"));
        if (!await _dialogs.ConfirmDangerAsync(dialog))
        {
            return;
        }

        await WorkOnAsync(file.Path, async () =>
        {
            RevertChangesResult? result = null;
            if (!await RunSafeAsync(async () => result = await _api.RevertChangesAsync(file.Path)))
            {
                return;
            }

            InfoMessage = result!.Outcome switch
            {
                WorkingTreeRevertOutcome.Deleted => Localizer.Format("Sync.RevertDeleted", result.Path),
                WorkingTreeRevertOutcome.NothingToRevert => Localizer.Format("Sync.RevertNothing", result.Path),
                _ => Localizer.Format("Sync.Reverted", result.Path)
            };
            await RefreshAsync();
        });
    }

    /// <summary>
    /// Does something with a file and marks its row as busy until it is done, also when the list is made again
    /// meanwhile.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="work">The work.</param>
    /// <returns>A task that completes when the work is done.</returns>
    private async Task WorkOnAsync(string path, Func<Task> work)
    {
        _working[path] = _working.GetValueOrDefault(path) + 1;
        MarkWorking(path);

        try
        {
            await work();
        }
        finally
        {
            if (--_working[path] == 0)
            {
                _working.Remove(path);
            }

            MarkWorking(path);
        }
    }

    /// <summary>
    /// Shows on the row of a file whether something is being done with it.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    private void MarkWorking(string path)
    {
        var working = _working.ContainsKey(path);
        foreach (var file in ChangedFiles.Where(file => file.Path == path))
        {
            file.IsWorking = working;
        }
    }

    /// <summary>
    /// Shows the diff of a file in the window of RCynQ and keeps the changes the user chose there.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <returns>A task that completes when the window is closed and the choice is kept.</returns>
    private async Task ShowDiffInWindowAsync(ChangedFileItemViewModel file)
    {
        FileDiffResponse? diff = null;
        if (!await RunSafeAsync(async () => diff = await _api.GetFileDiffAsync(file.Path)))
        {
            return;
        }

        // A file left out of the patch sends nothing: its window opens with no change checked.
        var leftOut = IsSelectionMode && !file.IsSelected;
        var dialog = new FileDiffDialogViewModel(Localizer, diff!, PeerRole, leftOut);
        if (!await _dialogs.ShowFileDiffAsync(dialog) || !dialog.CanChoose || !dialog.HasNewChoice)
        {
            return;
        }

        PartialChoiceResult? result = null;
        if (await RunSafeAsync(async () => result = await _api.ChooseChangesAsync(new ChooseChangesRequest(diff!.Path, diff.BaseSha256, diff.WorkdirSha256, dialog.ChosenBlocks))))
        {
            await AfterChoiceAsync(file, result!);
        }
    }

    /// <summary>
    /// Lets the user choose the changes of a file in a merge tool. The page stays usable while the tool is open; the
    /// choice is kept when the tool is closed.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="tool">The tool.</param>
    /// <returns>A task that completes when the tool is closed and the choice is kept.</returns>
    private async Task ChooseInToolAsync(ChangedFileItemViewModel file, MergeTool tool)
    {
        if (!_choosing.Add(file.Path))
        {
            return;
        }

        try
        {
            var waiting = Localizer.Format("Sync.ChooseWaiting", tool.Name, file.Path);
            InfoMessage = waiting;
            PartialChoiceResult? result = null;
            var chosen = await RunToolAsync(async () => result = await _diffs!.ChooseAsync(file.Path, tool, PeerRole, AskOpenAgainAsync));
            if (InfoMessage == waiting)
            {
                // The tool is closed: the note about it goes, any other message stays.
                InfoMessage = null;
            }

            if (chosen && result is not null)
            {
                await AfterChoiceAsync(file, result);
            }
        }
        finally
        {
            _choosing.Remove(file.Path);
        }

        Task<bool> AskOpenAgainAsync() => _dialogs.ConfirmAsync(Localizer.Get("Sync.ChooseUnchangedTitle"), Localizer.Format("Sync.ChooseUnchanged", file.Path, tool.Name));
    }

    /// <summary>
    /// Makes the check mark of a file follow a choice of its changes and refreshes the list: a file with nothing chosen
    /// is left out of the next patch, a file with something chosen goes with it.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="result">What the choice came to.</param>
    /// <returns>A task that completes when the list is refreshed.</returns>
    private async Task AfterChoiceAsync(ChangedFileItemViewModel file, PartialChoiceResult result)
    {
        if (result.Outcome == PartialChoiceOutcome.Nothing)
        {
            LeaveOut(file.Path);
        }
        else
        {
            TakeIn(file.Path);
        }

        await RefreshAsync();
    }

    /// <summary>
    /// Puts the check mark back on a file left out of the next patch, so it goes with it. Without check marks every
    /// file goes already.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    private void TakeIn(string path)
    {
        if (!IsSelectionMode)
        {
            return;
        }

        foreach (var file in ChangedFiles.Where(file => file.Path == path))
        {
            file.IsSelected = true;
        }
    }

    /// <summary>
    /// Takes the check mark off a file, turning check marks on with every other file checked when they were off, so the
    /// file stays out of the next patch.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    private void LeaveOut(string path)
    {
        if (!IsSelectionMode)
        {
            IsSelectionMode = true;
            SetSelected(ChangedFiles, true);
        }

        foreach (var file in ChangedFiles.Where(file => file.Path == path))
        {
            file.IsSelected = false;
        }
    }

    /// <summary>
    /// Finds the merge tool a diff is shown in, when the settings ask for one.
    /// </summary>
    /// <returns>The tool, or <see langword="null"/> for the window of RCynQ.</returns>
    private async Task<MergeTool?> DiffToolAsync()
    {
        if (_changesView?.Mode != ChangesViewMode.ExternalTool || _diffs is null || _mergeTools is null)
        {
            return null;
        }

        MergeTool? tool = null;
        try
        {
            tool = await _mergeTools.GetDefaultAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The search failed: the diff opens in RCynQ.
        }

        if (tool?.DiffArguments is null)
        {
            InfoMessage = Localizer.Get("Sync.NoDiffTool");
            return null;
        }

        return tool;
    }

    /// <summary>
    /// Starts a merge tool, turning a failure to start it into the error message of the page.
    /// </summary>
    /// <param name="start">Starts the tool.</param>
    /// <returns>A task that completes when the tool is started.</returns>
    private async Task StartToolAsync(Func<Task> start)
    {
        try
        {
            await start();
        }
        catch (SyncBridgeException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    /// <summary>
    /// Runs a choice in a merge tool without keeping the page busy while the tool is open.
    /// </summary>
    /// <param name="work">The choice.</param>
    /// <returns><see langword="true"/> when it ended without an error.</returns>
    private async Task<bool> RunToolAsync(Func<Task> work)
    {
        try
        {
            await work();
            return true;
        }
        catch (SyncBridgeException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (ServiceApiException ex)
        {
            ErrorMessage = Localizer.Describe(ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            ErrorMessage = Localizer.Describe(ex);
        }

        return false;
    }

    /// <summary>
    /// Collects the files that go out.
    /// </summary>
    /// <returns>The checked files in selection mode; otherwise <see langword="null"/>, which means every changed file.</returns>
    private string[]? ChosenPaths()
        => IsSelectionMode ? ChangedFiles.Where(file => file.IsSelected).Select(file => file.Path).ToArray() : null;

    /// <summary>
    /// Updates what depends on the check marks.
    /// </summary>
    private void OnSelectionChanged()
    {
        if (_isBatchSelecting)
        {
            return;
        }

        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasChosenFiles));
        OnPropertyChanged(nameof(CountText));
        SendCommand.NotifyCanExecuteChanged();
        SavePatchCommand.NotifyCanExecuteChanged();
        foreach (var folder in Rows.OfType<ChangedFolderItemViewModel>())
        {
            folder.RefreshSelection();
        }
    }

    /// <summary>
    /// Forces a fresh check of what is pending, without waiting for the next tab switch or server event.
    /// </summary>
    /// <returns>A task representing the operation.</returns>
    [RelayCommand]
    private Task ScanAsync() => ReloadAsync();

    /// <summary>
    /// Rebuilds the sync base after confirmation: from the Git commit, or as a manual snapshot for a working tree without Git.
    /// </summary>
    /// <remarks>
    /// The confirmation text and the result message differ depending on whether a snapshot already exists: replacing one is a
    /// materially different action (it can quietly hide already-differing files from future sends) and gets a stronger warning.
    /// </remarks>
    /// <returns>A task representing the operation.</returns>
    [RelayCommand]
    private async Task CreateBaselineAsync()
    {
        var isGit = _syncBase is { Mode: SyncBaseMode.Git };
        var wasInitialized = _syncBase is { IsReady: true };
        var confirmText = Localizer.Get(isGit ? "Sync.RebuildConfirm" : wasInitialized ? "Sync.BaselineRecreateConfirm" : "Sync.BaselineConfirm");
        if (!await _dialogs.ConfirmAsync(Localizer.Get(isGit ? "Sync.RebuildTitle" : "Sync.BaselineTitle"), confirmText))
        {
            return;
        }

        if (await RunSafeAsync(async () => await _api.CreateBaselineAsync()))
        {
            InfoMessage = Localizer.Get(isGit ? "Sync.Rebuilt" : wasInitialized ? "Sync.BaselineRecreated" : "Sync.BaselineCreated");
            NotifyDataChanged();
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Opens the conflict dialog and applies the chosen policy.
    /// </summary>
    /// <param name="item">The patch.</param>
    /// <returns>A task representing the operation.</returns>
    [RelayCommand]
    private async Task ResolveAsync(PatchHistoryItemViewModel? item)
    {
        if (item is null || !item.CanResolve)
        {
            return;
        }

        var (tools, preferred) = await FindMergeToolsAsync();
        var dialog = new ConflictDialogViewModel(Localizer, item.Id, item.Patch.SourceNode.Value, item.Patch.Conflicts, tools, preferred);
        var choice = await _dialogs.ShowConflictDialogAsync(dialog);
        if (choice?.Tool is { } tool)
        {
            await MergeInToolAsync(item, tool);
            return;
        }

        if (choice?.Policy is not { } policy)
        {
            return;
        }

        if (await RunSafeAsync(async () =>
        {
            var result = await _api.ResolvePatchAsync(item.Id, policy);
            InfoMessage = result.Status switch
            {
                // A merge that left conflict markers is done, but the files it names still need an edit.
                PatchStatus.ConflictResolved when result.Conflicts.Count > 0 => Localizer.Format(
                    "Sync.ResolvedWithMarkers", result.Conflicts.Count, string.Join(", ", result.Conflicts.Select(conflict => conflict.Path))),
                PatchStatus.ConflictResolved => Localizer.Get("Sync.Resolved"),
                PatchStatus.Rejected => Localizer.Get("Sync.PatchRejected"),
                PatchStatus.ConflictPending => Localizer.Format("Sync.ConflictsLeft", result.Conflicts.Count),
                _ => LocalizedText.Render(result.Error, Localizer) ?? result.Status.ToString()
            };
        }))
        {
            NotifyDataChanged();
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Finds the merge tools the conflict dialog offers, and the one of the settings.
    /// </summary>
    /// <returns>The tools and the preferred one; none when merging in a tool is not available.</returns>
    private async Task<(IReadOnlyList<MergeTool> Tools, MergeTool? Preferred)> FindMergeToolsAsync()
    {
        if (_mergeTools is null || _merges is null)
        {
            return (Array.Empty<MergeTool>(), null);
        }

        try
        {
            return (await _mergeTools.GetToolsAsync(), await _mergeTools.GetDefaultAsync());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The search failed: the conflict is still resolved with the other choices.
            return (Array.Empty<MergeTool>(), null);
        }
    }

    /// <summary>
    /// Merges a conflicting patch in a merge tool, in the window of the merge, and reports how it ended.
    /// </summary>
    /// <param name="item">The patch.</param>
    /// <param name="tool">The merge tool.</param>
    /// <returns>A task that completes when the merge has ended.</returns>
    private async Task MergeInToolAsync(PatchHistoryItemViewModel item, MergeTool tool)
    {
        var merges = _merges!;
        var progress = new MergeProgressDialogViewModel(Localizer, tool.Name, (sink, token) => merges.RunAsync(item.Id, tool, sink, token));
        var outcome = await _dialogs.ShowMergeProgressAsync(progress);
        if (outcome is null)
        {
            return;
        }

        switch (outcome.Kind)
        {
            case ExternalMergeOutcomeKind.Completed when outcome.Result is { Status: PatchStatus.ConflictResolved }:
                if (outcome.FilesWithMarkers.Count > 0)
                {
                    InfoMessage = Localizer.Format("Sync.ResolvedWithMarkers", outcome.FilesWithMarkers.Count, string.Join(", ", outcome.FilesWithMarkers));
                }
                else
                {
                    SuccessMessage = Localizer.Format("Sync.ResolvedInTool", tool.Name);
                }

                break;
            case ExternalMergeOutcomeKind.Completed:
                ErrorMessage = LocalizedText.Render(outcome.Result?.Error, Localizer) ?? outcome.Result?.Status.ToString();
                break;
            case ExternalMergeOutcomeKind.Unmergeable:
                ErrorMessage = Localizer.Format("MergeTool.Unmergeable", outcome.Unmergeable.Count, string.Join(", ", outcome.Unmergeable.Select(file => file.Path)));
                break;
            case ExternalMergeOutcomeKind.Cancelled:
                InfoMessage = Localizer.Get("MergeTool.Cancelled");
                break;
            default:
                ErrorMessage = outcome.Message;
                break;
        }

        NotifyDataChanged();
        await RefreshAsync();
    }

    /// <summary>
    /// Sends the chosen commits, from the oldest unsent one up to the newest chosen one, to the Origin.
    /// </summary>
    /// <returns>A task representing the operation.</returns>
    [RelayCommand(CanExecute = nameof(CanSendCommits))]
    private async Task SendCommitsAsync()
    {
        var upTo = Commits.SelectedTip;
        if (upTo is null)
        {
            return;
        }

        if (await RunSafeAsync(async () =>
        {
            var result = await _api.SendCommitsAsync(upTo);
            switch (result.Result?.Status)
            {
                case PatchStatus.Applied:
                    SuccessMessage = result.Message;
                    break;
                case PatchStatus.Waiting or PatchStatus.Pending:
                    InfoMessage = result.Message;
                    break;
                default:
                    ErrorMessage = result.Message;
                    break;
            }
        }))
        {
            Commits.ClearSelection();
            NotifyDataChanged();
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Gets a value indicating whether chosen commits can be sent.
    /// </summary>
    /// <returns><see langword="true"/> when at least one commit is chosen and the branch allows it.</returns>
    private bool CanSendCommits() => Commits.CanSend;

    /// <summary>
    /// Asks how far and how to roll back unsent commits, then rolls them back; the service refuses while the working tree has changes.
    /// </summary>
    /// <returns>A task representing the operation.</returns>
    [RelayCommand(CanExecute = nameof(CanRollBackCommits))]
    private async Task RollBackCommitsAsync()
    {
        if (Commits.OriginCommit is not { } origin || Commits.HeadCommit is not { } head)
        {
            return;
        }

        var dialog = new RollbackCommitsDialogViewModel(Localizer, Commits.Items.Select(item => item.Commit).ToArray(), origin);
        if (await _dialogs.ShowRollbackCommitsDialogAsync(dialog) is not { } choice)
        {
            return;
        }

        if (await RunSafeAsync(async () =>
        {
            var result = await _api.ResetCommitsAsync(new ResetCommitsRequest(choice.Target, choice.Mode, head));
            if (result.Succeeded)
            {
                SuccessMessage = result.Output;
            }
            else
            {
                ErrorMessage = result.Output;
            }
        }))
        {
            NotifyDataChanged();
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Gets a value indicating whether unsent commits can be rolled back.
    /// </summary>
    /// <returns><see langword="true"/> when there are unsent commits and the branch allows it.</returns>
    private bool CanRollBackCommits() => Commits.CanRollBack;

    /// <summary>
    /// Applies received commits that wait, after the service checked everything again; they keep waiting when it still cannot.
    /// </summary>
    /// <param name="item">The delivery.</param>
    /// <returns>A task representing the operation.</returns>
    [RelayCommand]
    private async Task ApplyWaitingCommitsAsync(PatchHistoryItemViewModel? item)
    {
        if (item is not { CanApplyCommits: true } || item.Patch.Commits is not { } commits)
        {
            return;
        }

        if (await RunSafeAsync(async () =>
        {
            var result = await _api.ApplyWaitingCommitsAsync(item.Id);
            if (result.Status == PatchStatus.Applied)
            {
                SuccessMessage = Localizer.Format("Commits.AppliedHere", commits.Commits.Count, commits.Branch);
            }
            else
            {
                ErrorMessage = LocalizedText.Render(result.Error, Localizer) ?? DisplayText.Patch(Localizer, result.Status);
            }
        }))
        {
            NotifyDataChanged();
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Declines received commits that wait, after confirmation; their bundle is dropped.
    /// </summary>
    /// <param name="item">The delivery.</param>
    /// <returns>A task representing the operation.</returns>
    [RelayCommand]
    private async Task DeclineWaitingCommitsAsync(PatchHistoryItemViewModel? item)
    {
        if (item is not { CanApplyCommits: true } ||
            !await _dialogs.ConfirmAsync(Localizer.Get("Commits.Decline"), Localizer.Get("Commits.DeclineConfirm")))
        {
            return;
        }

        if (await RunSafeAsync(async () =>
        {
            await _api.DeclineWaitingCommitsAsync(item.Id);
            InfoMessage = Localizer.Get("Commits.DeclinedHere");
        }))
        {
            NotifyDataChanged();
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Tells the bindings that the received commits that wait may have changed.
    /// </summary>
    private void OnWaitingCommitsChanged()
    {
        OnPropertyChanged(nameof(WaitingCommits));
        OnPropertyChanged(nameof(HasWaitingCommits));
        OnPropertyChanged(nameof(WaitingCommitsText));
    }

    /// <summary>
    /// Shows the diff of a patch, or the list of the commits a delivery of commits carried.
    /// </summary>
    /// <param name="item">The patch.</param>
    /// <returns>A task representing the operation.</returns>
    [RelayCommand]
    private async Task ViewDiffAsync(PatchHistoryItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (item.Patch.Commits is { } commits)
        {
            var lines = commits.Commits.Reverse().Select(commit =>
                $"{commit.ShortHash}  {DisplayText.Time(Localizer, commit.AuthoredAtUtc)}  {commit.Author}\n    {commit.Subject}");
            await _dialogs.ShowTextAsync(Localizer.Format("Commits.ListTitle", commits.Commits.Count, commits.Branch), string.Join("\n", lines));
            return;
        }

        string? diff = null;
        if (await RunSafeAsync(async () => diff = await _api.GetPatchDiffAsync(item.Id)))
        {
            await _dialogs.ShowTextAsync(Localizer.Format("Sync.DiffTitle", item.Id), string.IsNullOrEmpty(diff) ? Localizer.Get("Sync.EmptyDiff") : diff!);
        }
    }

    /// <summary>
    /// Shows the sync base reported by the service.
    /// </summary>
    /// <param name="syncBase">The sync base status.</param>
    public void ApplySyncBase(SyncBaseStatus syncBase)
    {
        ArgumentNullException.ThrowIfNull(syncBase);
        _syncBase = syncBase;
        OnPropertyChanged(nameof(NeedsSyncBase));
        OnPropertyChanged(nameof(SyncBaseProblem));
        OnPropertyChanged(nameof(CanCreateManualBaseline));
        OnPropertyChanged(nameof(CanRebuildBaseline));
        OnPropertyChanged(nameof(RebuildButtonText));
        OnPropertyChanged(nameof(SyncBaseText));
    }

    /// <summary>
    /// Shortens a commit name for display.
    /// </summary>
    /// <param name="commit">The full commit name, or <see langword="null"/>.</param>
    /// <returns>The first characters of the name, or a dash.</returns>
    private static string ShortCommit(string? commit) => string.IsNullOrEmpty(commit) ? "—" : commit[..Math.Min(8, commit.Length)];
}
