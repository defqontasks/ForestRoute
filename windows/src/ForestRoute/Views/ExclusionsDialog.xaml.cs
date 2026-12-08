using ForestRoute.Core.Scanning;
using ForestRoute.Core.Exploration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ForestRoute.Views;

public sealed partial class ExclusionsDialog : ContentDialog
{
    private bool _updating = true;

    public ExclusionsDialog(ScanExclusionSettings settings)
    {
        InitializeComponent();
        RulesInput.Text = string.Join(Environment.NewLine, settings.Rules);
        SetProviders(settings.CloudStorage);
        _updating = false;
    }
    public ScanExclusionSettings Settings => new()
    {
        Rules = ScanExclusions.Normalize(RulesInput.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)),
        CloudStorage = Providers,
    };

    private CloudStorageExclusions Providers => new()
    {
        OneDrive = OneDriveSwitch.IsOn, ICloud = ICloudSwitch.IsOn,
        Dropbox = DropboxSwitch.IsOn, GoogleDrive = GoogleDriveSwitch.IsOn,
    };

    private void SetProviders(CloudStorageExclusions providers)
    {
        _updating = true;
        OneDriveSwitch.IsOn = providers.OneDrive;
        ICloudSwitch.IsOn = providers.ICloud;
        DropboxSwitch.IsOn = providers.Dropbox;
        GoogleDriveSwitch.IsOn = providers.GoogleDrive;
        UpdateMaster();
        _updating = false;
    }

    private void UpdateMaster()
    {
        CloudMaster.IsOn = Providers.AllExcluded;
        CloudStatus.Text = Providers.AllExcluded ? "All four providers are excluded." :
            Providers == CloudStorageExclusions.SetAll(false) ? "Cloud folders are included; online-only files remain not-local." :
            "Some providers are excluded. Review the switches in Advanced cloud exclusions.";
    }

    private void CloudMaster_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_updating) SetProviders(CloudStorageExclusions.SetAll(CloudMaster.IsOn));
    }

    private void Provider_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        _updating = true;
        UpdateMaster();
        _updating = false;
    }

    private void RestoreDefaults_Click(object sender, RoutedEventArgs e)
    {
        RulesInput.Text = string.Join(Environment.NewLine, ScanExclusions.Defaults);
        SetProviders(new());
    }
}
