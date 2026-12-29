using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace GlideDesk;

public partial class MainWindow
{
    PairStore? store;
    bool? registered;
    bool changing, installing;
    string? startupError;
    UpdateInfo? available;
    readonly CancellationTokenSource exiting = new();
    Request? pending;

    void InitPreferences()
    {
        try { store = new PairStore(folder); }
        catch (Exception ex) { startupError = "Remembered pairing unavailable. " + ex.Message; }
        Preferences.Click += (_, _) => OpenPreferences();
        Done.Click += (_, _) => SettingsSheet.IsVisible = false;
        CheckNow.Click += async (_, _) => await CheckUpdates();
        InstallNow.Click += async (_, _) => await UpdateApp();
        LaunchOnLogin.IsCheckedChanged += (_, _) =>
        {
            if (changing || store == null) return;
            try
            {
                var enabled = LaunchOnLogin.IsChecked == true;
                SignIn.Configure(enabled);
                store.SetLaunch(enabled);
                registered = enabled; startupError = null;
            }
            catch (Exception ex) { startupError = ex.Message; }
            ShowDevices();
        };
        Remember.IsCheckedChanged += (_, _) => LoginChoice.IsEnabled = Remember.IsChecked == true;
        Closed += (_, _) => exiting.Cancel();
        Opened += async (_, _) =>
        {
            if (store?.Current is { Resume: true } saved)
            {
                Choose(saved.Hosting);
                StartOrStop(true);
            }
            if (startupError != null) SetMessage(startupError);
            try { await Task.Delay(TimeSpan.FromSeconds(8), exiting.Token); }
            catch (OperationCanceledException) { return; }
            if (!SettingsSheet.IsVisible) await CheckUpdates(true);
        };
    }
    void SyncStartup()
    {
        if (store == null) return;
        var p = store.Current;
        var enabled = p.Launch && p.Devices.Length > 0;
        if (registered == enabled || registered == null && p.Devices.Length == 0) return;
        registered = enabled;
        try { SignIn.Configure(enabled); startupError = null; }
        catch (Exception ex) { startupError = "Start at sign-in unavailable. " + ex.Message; }
    }
    void OpenPreferences()
    {
        SettingsSheet.IsVisible = true;
        ShowDevices();
        VersionText.Text = "GlideDesk " + Updates.Current;
        Done.Focus();
    }
    void ShowDevices()
    {
        var saved = store?.Current;
        changing = true;
        LaunchOnLogin.IsEnabled = saved?.Devices.Length > 0;
        LaunchOnLogin.IsChecked = LaunchOnLogin.IsEnabled && saved!.Launch;
        changing = false;
        LoginHint.Text = startupError ?? (saved?.Devices.Length > 0 ?
            "Resume the last active session when GlideDesk opens. Stop sharing or disconnect to stay offline." :
            "Choose Remember on both computers when pairing to enable automatic reconnection.");
        DeviceRows.Children.Clear();
        if (saved == null) return;
        foreach (var d in saved.Devices)
        {
            var forget = new Button { Classes = { "stop" }, Content = "Forget", VerticalAlignment = VerticalAlignment.Center };
            forget.Click += (_, _) =>
            {
                try
                {
                    if (session != null) session.Forget(d); else store!.Forget(d);
                    SyncStartup(); ShowDevices();
                }
                catch (Exception ex) { LoginHint.Text = ex.Message; }
            };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 5) };
            var desc = (d.Hosting ? "Controlled here · " + d.Side : "Trusted host") + " · " + d.Pin[..8];
            grid.Children.Add(new StackPanel
            {
                Spacing = 4,
                Children ={
                new TextBlock{Text=d.Name,FontWeight=FontWeight.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis},
                new TextBlock{Classes={"small"},Text=desc}}
            });
            Grid.SetColumn(forget, 1); grid.Children.Add(forget); DeviceRows.Children.Add(grid);
        }
    }
    async Task CheckUpdates(bool silent = false)
    {
        if (!CheckNow.IsEnabled) return;
        CheckNow.IsEnabled = false;
        UpdateStatus.Text = "Checking GitHub…";
        try
        {
            var next = await Updates.Check(exiting.Token);
            available = next.Version > Updates.Current ? next : null;
            InstallNow.IsVisible = available != null;
            Preferences.Content = available == null ? "Settings" : "Update available";
            UpdateStatus.Text = available == null ? "You have the latest release." : $"Version {next.Version} is available. Close and reopen GlideDesk after updating.";
        }
        catch (Exception ex) { UpdateStatus.Text = silent ? "Get new releases directly from GitHub." : "Could not check for updates. " + ex.Message; }
        finally { CheckNow.IsEnabled = true; }
    }
    async Task UpdateApp()
    {
        if (available == null || installing) return;
        var next = available;
        installing = true;
        CheckNow.IsEnabled = InstallNow.IsEnabled = Done.IsEnabled = false;
        try
        {
            UpdateStatus.Text = "Downloading and verifying " + next.Version + "…";
            var bytes = await Updates.Fetch(next, exiting.Token);
            exiting.Token.ThrowIfCancellationRequested();
            var installed = await Task.Run(() => Updates.Install(next, bytes));
            InstallNow.IsVisible = false;
            Preferences.Content = "Update ready";
            UpdateStatus.Text = installed == Environment.ProcessPath ?
                "Update installed. Quit and reopen GlideDesk to run the new version." :
                "Verified update ready. Quit GlideDesk and replace your current copy with " + installed;
            CheckNow.IsVisible = false;
        }
        catch (Exception ex) { UpdateStatus.Text = "Installation failed. " + ex.Message; }
        finally { installing = false; CheckNow.IsEnabled = InstallNow.IsEnabled = Done.IsEnabled = true; }
    }
}
