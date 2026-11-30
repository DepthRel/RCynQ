using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RCynQ.Localization;

namespace RCynQ.UI.ViewModels.Dialogs;

/// <summary>
/// The dialog shown when a Workstation switches to a repository it does not keep yet: download it into the suggested
/// folder, pick another folder, or cancel the switch.
/// </summary>
/// <remarks>
/// Another folder is picked while the dialog stays open: giving the picker up leads back here with the folder unchanged,
/// and only Cancel gives the switch up.
/// </remarks>
public sealed partial class DownloadRepositoryDialogViewModel : DialogViewModelBase
{
    /// <summary>Asks for another folder; gives <see langword="null"/> when the user gave up.</summary>
    private readonly Func<Task<string?>> _pickFolder;

    /// <summary>The folder the repository is downloaded into.</summary>
    [ObservableProperty]
    private string _folder;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadRepositoryDialogViewModel"/> class.
    /// </summary>
    /// <param name="localizer">The localizer of the texts.</param>
    /// <param name="name">The repository name.</param>
    /// <param name="suggestedFolder">The folder suggested at first.</param>
    /// <param name="pickFolder">Asks for another folder; gives <see langword="null"/> when the user gave up.</param>
    public DownloadRepositoryDialogViewModel(ILocalizer localizer, string name, string suggestedFolder, Func<Task<string?>> pickFolder)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(suggestedFolder);

        _pickFolder = pickFolder ?? throw new ArgumentNullException(nameof(pickFolder));
        _folder = suggestedFolder;
        Name = name;
        TitleText = localizer.Format("Repos.DownloadTitle", name);
        HintText = localizer.Format("Repos.Download.Hint", name);
    }

    /// <summary>Gets the repository name.</summary>
    public string Name { get; }

    /// <summary>Gets the title of the dialog.</summary>
    public string TitleText { get; }

    /// <summary>Gets the explanation above the folder.</summary>
    public string HintText { get; }

    /// <summary>
    /// Asks for another folder; the dialog stays open and keeps the folder it had when the user gives the picker up.
    /// </summary>
    /// <returns>A task representing the operation.</returns>
    [RelayCommand]
    private async Task ChangeFolderAsync()
    {
        var folder = await _pickFolder();
        if (!string.IsNullOrWhiteSpace(folder))
        {
            Folder = folder;
        }
    }

    /// <summary>
    /// Downloads the repository into the shown folder.
    /// </summary>
    [RelayCommand]
    private void Download() => Close(true);

    /// <summary>
    /// Gives the switch up.
    /// </summary>
    [RelayCommand]
    private void Cancel() => Close(false);
}
