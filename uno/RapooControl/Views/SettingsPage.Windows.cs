#if WINDOWS
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RapooControl.Localization;
using RapooControl.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace RapooControl.Views;

public sealed partial class SettingsPage
{
    private async void BrowseUpdater_Click(object sender, RoutedEventArgs e)
    {
        if (App.Instance.MainWindow is not { } window)
        {
            return;
        }

        try
        {
            var picker = new FileOpenPicker { FileTypeFilter = { ".exe" } };
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            if (!Path.IsPathFullyQualified(file.Path) ||
                !(string.Equals(file.Name, "RapooGameDev.exe", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(file.Name, "FirmwareExe.exe", StringComparison.OrdinalIgnoreCase)))
            {
                Feedback.Show(StringKey.ChooseOfficialSoftwareFile);
                return;
            }

            if (!await ConfirmUpdaterPublisherAsync(file.Path))
            {
                return;
            }

            await Feedback.RunAsync(
                () => ViewModel.Device.LaunchUpdaterAsync(file.Path),
                StringKey.OfficialSoftwareLaunched);
        }
        catch (Exception ex)
        {
            Feedback.ShowError(ex);
        }
    }

    /// <summary>
    /// A signed updater must carry a Rapoo certificate. An unsigned file is
    /// shown as an explicit confirmation instead of being silently accepted;
    /// the official tool has historically shipped without Authenticode.
    /// </summary>
    private async Task<bool> ConfirmUpdaterPublisherAsync(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057 // No X509CertificateLoader replacement exists for a signed PE file.
            using var certificate = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            if (certificate.Subject.Contains("Rapoo", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            Feedback.Show(StringKey.UpdaterNotSignedByRapoo);
            return false;
        }
        catch (CryptographicException)
        {
            var loc = LocalizationService.Instance;
            var confirmation = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = loc.Get(StringKey.NoDigitalSignature),
                Content = loc.Get(StringKey.UnsignedUpdaterWarning),
                PrimaryButtonText = loc.Get(StringKey.Launch),
                CloseButtonText = loc.Get(StringKey.Cancel),
                DefaultButton = ContentDialogButton.Close,
            };
            return await confirmation.ShowAsync() == ContentDialogResult.Primary;
        }
    }
}
#endif
