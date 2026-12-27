using Beutl.Extensions.YtDlp.Resources;
using Beutl.Extensions.YtDlp.Services;
using Beutl.RuntimeComponents;
using Reactive.Bindings;

namespace Beutl.Extensions.YtDlp.ViewModels;

// Shows what the installer of yt-dlp does. Beutl's settings and its title bar show the same installation.
public sealed class YtDlpInstallDialogViewModel(RuntimeComponentInstaller installer)
{
    public ReactiveProperty<bool> IsInstalling { get; } = new(false);

    // From 0 to 1.
    public ReactiveProperty<double> Progress { get; } = new(0);

    public ReactiveProperty<bool> IsIndeterminate { get; } = new();

    public ReactiveProperty<string> Status { get; } = new(Strings.Preparing);

    public ReactiveProperty<string> Error { get; } = new("");

    public ReactiveProperty<bool> IsCompleted { get; } = new();

    public string InstallDirectory => YtDlpLocator.InstallDirectory;

    public async Task Install()
    {
        IsInstalling.Value = true;
        IsIndeterminate.Value = true;
        installer.StatusChanged += ShowProgress;
        RuntimeComponentResult result;
        try
        {
            // One that is under way already is joined.
            ShowProgress(installer.Status);
            // The dialog updates yt-dlp as well, so it is installed over what is there.
            result = await installer.InstallAsync(reinstall: true, CancellationToken.None);
        }
        finally
        {
            installer.StatusChanged -= ShowProgress;
        }

        IsIndeterminate.Value = false;
        if (result.IsInstalled)
        {
            Progress.Value = 1;
            Status.Value = string.Format(Strings.InstalledVersion, (installer.Component as YtDlpComponent)?.InstalledVersion);
        }
        else if (result.Failure is { Kind: not RuntimeComponentFailureKind.Declined } failure)
        {
            Status.Value = Strings.InstallFailed;
            Error.Value = failure.Kind == RuntimeComponentFailureKind.Damaged ? Strings.ChecksumMismatch : failure.Message;
        }
        else
        {
            Status.Value = Language.MessageStrings.Canceled;
        }

        IsInstalling.Value = false;
        IsCompleted.Value = true;
    }

    public void Cancel() => installer.Cancel();

    // Called on a thread of the pool.
    private void ShowProgress(RuntimeComponentStatus status)
    {
        if (status.State != RuntimeComponentState.Installing)
            return;

        RuntimeComponentProgress progress = status.Progress;
        Status.Value = progress switch
        {
            { Text: { } text } => text,
            { Stage: RuntimeComponentInstallStage.Downloading } => string.Format(Strings.DownloadingAsset, YtDlpReleaseAssets.GetAssetName()),
            { Stage: RuntimeComponentInstallStage.Verifying } => Strings.VerifyingDownload,
            { Stage: RuntimeComponentInstallStage.Extracting } => Strings.Extracting,
            _ => Strings.Preparing,
        };
        IsIndeterminate.Value = progress.Fraction is null;
        Progress.Value = progress.Fraction ?? 0;
    }
}
