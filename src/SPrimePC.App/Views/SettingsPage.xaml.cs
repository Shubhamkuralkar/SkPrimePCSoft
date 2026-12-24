using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SPrimePC.Core.Security;
using SPrimePC.Core.Tools;

namespace SPrimePC.App.Views;

public partial class SettingsPage : UserControl
{
    static readonly (int Minutes, string Text)[] Times = [(0, "Never"), (1, "1 minute"), (5, "5 minutes"), (10, "10 minutes"), (30, "30 minutes"), (60, "1 hour")];

    static AppSettings Settings => AppState.Settings;
    static KeyVault Vault => AppState.Vault!;

    public SettingsPage()
    {
        InitializeComponent();
        AutoLock.ItemsSource = Times.Select(t => t.Text);
        AutoLock.SelectedIndex = Math.Max(0, Array.FindIndex(Times, t => t.Minutes == Settings.AutoLockMinutes));
        LockWithWindows.IsChecked = Settings.LockWithWindows;
        CloseToTray.IsChecked = Settings.CloseToTray;
        StartWithWindows.IsChecked = StartupManager.StartsWithWindows;
        AutoScan.IsChecked = Settings.ScanFaceOnOpen;
        WallpaperLevel.ItemsSource = Wallpaper.Levels.Select(l => l.Name);
        WallpaperLevel.SelectedIndex = Math.Clamp(Settings.WallpaperLevel, 0, Wallpaper.Levels.Length - 1);
        ShowWallpaperButtons();
        BuildThemes();
        ShowSecurity();
    }

    void BuildThemes()
    {
        Themes.Children.Clear();
        Accents.Children.Clear();
        foreach (var name in ThemeManager.Palettes.Select(p => p.Name).Prepend("System"))
        {
            var p = ThemeManager.Palettes.FirstOrDefault(x => x.Name == name);
            var sample = new Border { Height = 44, CornerRadius = new(5), Margin = new(0, 0, 0, 6), ClipToBounds = true };
            var left = p ?? ThemeManager.Palettes[0];
            var right = p ?? ThemeManager.Palettes[1];
            var grid = new Grid { ColumnDefinitions = { new(), new() } };
            grid.Children.Add(Swatch(left, 0, new(5, 0, 0, 5)));
            grid.Children.Add(Swatch(right, 1, new(0, 5, 5, 0)));
            sample.Child = grid;
            var content = new StackPanel { Width = 78, Children = { sample, new TextBlock { Text = name == "System" ? "Windows" : name, HorizontalAlignment = HorizontalAlignment.Center } } };
            Themes.Children.Add(Tile(content, Settings.Theme == name, name, () => { Settings.Theme = name; Restyle(); }));
        }
        foreach (var (name, color) in ThemeManager.Accents)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 24, Height = 24, Fill = Brush(color ?? ThemeManager.Current.Accent) };
            Accents.Children.Add(Tile(dot, Settings.Accent == name, name + " accent", () => { Settings.Accent = name; Restyle(); }));
        }
    }

    static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    static Border Swatch(Palette p, int column, CornerRadius corners)
    {
        var inner = new Border { Background = Brush(p.Panel), CornerRadius = new(3), Margin = new(6, 8, 6, 8), Child = new Border { Background = Brush(p.Accent), Height = 5, CornerRadius = new(2), Margin = new(5, 0, 5, 0) } };
        var box = new Border { Background = Brush(p.Back), BorderBrush = Brush(p.Line), BorderThickness = new(1), CornerRadius = corners, Child = inner };
        Grid.SetColumn(box, column);
        return box;
    }

    static Button Tile(UIElement content, bool chosen, string name, Action click)
    {
        var button = new Button { Content = content, Padding = new(7), Margin = new(5, 0, 0, 6), BorderThickness = new(2), Background = Brushes.Transparent, ToolTip = name };
        System.Windows.Automation.AutomationProperties.SetName(button, name + (chosen ? ", selected" : ""));
        if (chosen) button.SetResourceReference(BorderBrushProperty, "Accent"); else button.BorderBrush = Brushes.Transparent;
        button.Click += (_, _) => click();
        return button;
    }

    void ShowWallpaperButtons()
    {
        WallpaperPick.Content = Wallpaper.On ? "Change picture" : "Choose picture";
        WallpaperOff.Visibility = WallpaperHow.Visibility = Wallpaper.On ? Visibility.Visible : Visibility.Collapsed;
    }

    void WallpaperClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Which picture do you want behind the app?", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.heic;*.tif;*.tiff|All files|*.*", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) };
        if (dialog.ShowDialog() == true) UseWallpaper(dialog.FileName);
    }

    public void UseWallpaper(string path)
    {
        try
        {
            if (!Wallpaper.Set(path)) { Dialog.Info("That picture can't be used", "Windows can't read this file as a picture. Try a JPG or PNG."); return; }
        }
        catch (Exception x) when (x is System.IO.IOException or UnauthorizedAccessException) { Dialog.Error(x); return; }
        ShowWallpaperButtons();
        Restyle();
    }

    void WallpaperOffClick(object sender, RoutedEventArgs e)
    {
        Wallpaper.Remove();
        ShowWallpaperButtons();
        Restyle();
    }

    void WallpaperLevelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || WallpaperLevel.SelectedIndex == Settings.WallpaperLevel) return;
        Settings.WallpaperLevel = WallpaperLevel.SelectedIndex;
        Restyle();
    }

    void Restyle()
    {
        Settings.Save();
        ThemeManager.Apply(Settings.Theme, Settings.Accent);
        BuildThemes();
    }

    void ShowSecurity()
    {
        var state = Vault.State;
        FaceSetup.Content = Vault.Biometrics.Face.Count > 0 ? "Set up again" : "Set up";
        VoiceSetup.Content = Vault.Biometrics.Voice.Count > 0 ? "Set up again" : "Set up";
        FaceSwitch.IsChecked = state.FaceEnabled;
        VoiceSwitch.IsChecked = state.VoiceEnabled;
        FaceSwitch.IsEnabled = Vault.Biometrics.Face.Count > 0;
        VoiceSwitch.IsEnabled = Vault.Biometrics.Voice.Count > 0;
        HeadTurn.IsChecked = state.FaceNeedsHeadTurn;
        HeadTurn.Visibility = AutoScan.Visibility = state.FaceEnabled ? Visibility.Visible : Visibility.Collapsed;
        ModeAny.IsChecked = state.Mode == UnlockMode.AnyOne;
        ModeAll.IsChecked = state.Mode == UnlockMode.AllRequired;
        ModeAny.IsEnabled = ModeAll.IsEnabled = state.FaceEnabled || state.VoiceEnabled;
    }

    void MethodClick(object sender, RoutedEventArgs e)
    {
        var state = Vault.State;
        state.FaceEnabled = FaceSwitch.IsChecked == true;
        state.VoiceEnabled = VoiceSwitch.IsChecked == true;
        state.FaceNeedsHeadTurn = HeadTurn.IsChecked == true;
        state.Mode = ModeAll.IsChecked == true ? UnlockMode.AllRequired : UnlockMode.AnyOne;
        ApplySecurity();
    }

    void ApplySecurity()
    {
        try { Vault.ApplyBiometricSettings(AppState.MasterKey); }
        catch (Exception x) { Dialog.Error(x); }
        ShowSecurity();
    }

    void FaceSetupClick(object sender, RoutedEventArgs e)
    {
        var window = new FaceEnrollWindow { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true || !AppState.Unlocked) return;
        Vault.Biometrics.Face = window.Samples;
        Vault.State.FaceEnabled = true;
        ApplySecurity();
    }

    void VoiceSetupClick(object sender, RoutedEventArgs e)
    {
        var window = new VoiceEnrollWindow { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true || !AppState.Unlocked) return;
        Vault.Biometrics.Voice = window.Samples;
        Vault.Biometrics.VoicePhrase = window.PhraseText;
        Vault.State.VoiceEnabled = true;
        ApplySecurity();
    }

    async void PinClick(object sender, RoutedEventArgs e)
    {
        if (Dialog.AskNewPin("Change your PIN") is not { } pin) return;
        await Ui.Busy((Button)sender, async () =>
        {
            var key = AppState.MasterKey;
            await Task.Run(() => Vault.ChangePin(key, pin));
            Dialog.Info("PIN changed", "Use the new PIN from now on. Your recovery key is still the same.");
        });
    }

    void AutoLockChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        Settings.AutoLockMinutes = Times[AutoLock.SelectedIndex].Minutes;
        Settings.Save();
    }

    void GeneralClick(object sender, RoutedEventArgs e)
    {
        Settings.LockWithWindows = LockWithWindows.IsChecked == true;
        Settings.CloseToTray = CloseToTray.IsChecked == true;
        Settings.ScanFaceOnOpen = AutoScan.IsChecked == true;
        Settings.Save();
        if (sender != StartWithWindows) return;
        try { StartupManager.StartsWithWindows = StartWithWindows.IsChecked == true; }
        catch (Exception x) { Dialog.Error(x); StartWithWindows.IsChecked = StartupManager.StartsWithWindows; }
    }
}
