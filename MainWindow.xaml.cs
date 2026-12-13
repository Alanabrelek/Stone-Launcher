using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using StoneLauncher.Core;

namespace StoneLauncher;

public partial class MainWindow : Window
{
    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private readonly string _gameDirectory;
    private readonly LauncherConfig _config;
    private readonly ModLoaderManager _modLoaderManager;
    private readonly GameRunnerService _gameRunnerService;
    private readonly ModrinthService _modrinthService;
    private readonly MojangVanillaService _mojangVanillaService;
    private readonly JavaRuntimeManager _javaRuntimeManager;
    private CancellationTokenSource? _cts;
    private int _sessionLaunches;

    private string ModsFolderPath => Path.Combine(_gameDirectory, "mods");

    public MainWindow()
    {
        InitializeComponent();

        _gameDirectory = LauncherConfig.GetDefaultGameDirectory();
        _config = LauncherConfig.LoadOrCreate(_gameDirectory);

        IModLoaderInstallerUrlResolver urlResolver = new OfficialModLoaderUrlResolver(SharedHttpClient);
        _modLoaderManager = new ModLoaderManager(SharedHttpClient, urlResolver);
        _gameRunnerService = new GameRunnerService();
        _modrinthService = new ModrinthService(SharedHttpClient);
        _mojangVanillaService = new MojangVanillaService(SharedHttpClient);
        _javaRuntimeManager = new JavaRuntimeManager(SharedHttpClient);

        PopulateVersionsList(_config.GameVersion);
        ApplyConfigToUi();
        ShowSection("Dom");
        _ = SyncMojangVersionsInBackgroundAsync();
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("StoneLauncher/1.0 (contact@stonelauncher.local)");
        return client;
    }

    private static bool IsModdedLoader(string loader)
    {
        return loader is "Fabric" or "Forge" or "NeoForge";
    }

    private async Task SyncMojangVersionsInBackgroundAsync()
    {
        try
        {
            List<string> mojangVersions = await _mojangVanillaService.FetchReleaseVersionsAsync();
            if (mojangVersions.Count == 0)
                return;

            Dispatcher.Invoke(() =>
            {
                string? currentSelected = VersionComboBox.SelectedItem?.ToString() ?? _config.GameVersion;
                var merged = new HashSet<string>(
                    LauncherConfig.LoadAvailableVersions(_gameDirectory),
                    StringComparer.OrdinalIgnoreCase);

                foreach (string v in mojangVersions.Take(40))
                {
                    merged.Add(v);
                }

                List<string> sorted = merged
                    .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                VersionComboBox.ItemsSource = sorted;
                VersionsStatTextBlock.Text = sorted.Count.ToString();

                if (!string.IsNullOrWhiteSpace(currentSelected) && sorted.Contains(currentSelected))
                {
                    VersionComboBox.SelectedItem = currentSelected;
                }

                RefreshSummaryCards();
            });
        }
        catch
        {
        }
    }

    private void ShowSection(string sectionName)
    {
        HomeStagePanel.Visibility = sectionName == "Dom" ? Visibility.Visible : Visibility.Collapsed;
        VersionsPanel.Visibility = sectionName == "Wersje" ? Visibility.Visible : Visibility.Collapsed;
        LoadersPanel.Visibility = sectionName == "Loadery" ? Visibility.Visible : Visibility.Collapsed;
        PluginsPanel.Visibility = sectionName == "Pluginy" ? Visibility.Visible : Visibility.Collapsed;
        ServersPanel.Visibility = sectionName == "Serwery" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = sectionName == "Ustawienia" ? Visibility.Visible : Visibility.Collapsed;

        RefreshSummaryCards();
    }

    private void NavHome_Click(object sender, RoutedEventArgs e) => ShowSection("Dom");
    private void NavVersions_Click(object sender, RoutedEventArgs e) => ShowSection("Wersje");
    private void NavLoaders_Click(object sender, RoutedEventArgs e) => ShowSection("Loadery");
    private void NavPlugins_Click(object sender, RoutedEventArgs e) => ShowSection("Pluginy");
    private void NavServers_Click(object sender, RoutedEventArgs e) => ShowSection("Serwery");
    private void NavSettings_Click(object sender, RoutedEventArgs e) => ShowSection("Ustawienia");

    private void PopulateVersionsList(string? preferredVersion)
    {
        List<string> versions = LauncherConfig.LoadAvailableVersions(_gameDirectory);
        VersionComboBox.ItemsSource = versions;
        VersionsStatTextBlock.Text = versions.Count.ToString();

        if (!string.IsNullOrWhiteSpace(preferredVersion) && versions.Contains(preferredVersion))
        {
            VersionComboBox.SelectedItem = preferredVersion;
        }
        else if (versions.Count > 0)
        {
            VersionComboBox.SelectedIndex = 0;
        }

        RefreshSummaryCards();
    }

    private void ApplyConfigToUi()
    {
        UsernameTextBox.Text = _config.Username;
        ServerTextBox.Text = _config.ServerAddress ?? string.Empty;
        RamSlider.Value = Math.Clamp(_config.RamMb, RamSlider.Minimum, RamSlider.Maximum);
        JavaPathTextBox.Text = _config.JavaExePath;

        foreach (ComboBoxItem item in LoaderComboBox.Items)
        {
            if (string.Equals(item.Content?.ToString(), _config.Loader, StringComparison.OrdinalIgnoreCase))
            {
                LoaderComboBox.SelectedItem = item;
                break;
            }
        }

        RefreshSummaryCards();
    }

    private void RefreshSummaryCards()
    {
        string nick = string.IsNullOrWhiteSpace(UsernameTextBox.Text) ? "ALANABRELEK" : UsernameTextBox.Text.Trim();
        string ver = VersionComboBox.SelectedItem?.ToString() ?? _config.GameVersion;
        string loader = (LoaderComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? _config.Loader;
        int ram = (int)Math.Round(RamSlider.Value);
        string? server = string.IsNullOrWhiteSpace(ServerTextBox.Text) ? null : ServerTextBox.Text.Trim();

        PlayerBadgeTextBlock.Text = $"Gracz: {nick}";
        ActiveProfileSummaryTextBlock.Text = $"{ver} • {loader}";
        ServerInfoTextBlock.Text = string.IsNullOrWhiteSpace(server)
            ? "Serwer: brak (menu główne gry)"
            : $"Serwer: {server}";
        RamStatTextBlock.Text = $"{ram} MB";
        LaunchesStatTextBlock.Text = _sessionLaunches.ToString();

        UpdateModsUiState(loader);
    }

    private void UpdateModsUiState(string selectedLoader)
    {
        bool canUseMods = IsModdedLoader(selectedLoader);
        AddModFromFileButton.IsEnabled = canUseMods;
        InstalledModsListBox.IsEnabled = canUseMods;

        if (canUseMods)
        {
            ModLoaderStatusTextBlock.Text = $"Mody włączone dla loadera: {selectedLoader}.";
            ModLoaderStatusTextBlock.Foreground = (System.Windows.Media.Brush)FindResource("AccentMoss");
            RefreshInstalledMods();
        }
        else
        {
            ModLoaderStatusTextBlock.Text = "Vanilla nie obsługuje modów. Wybierz Forge, NeoForge lub Fabric.";
            ModLoaderStatusTextBlock.Foreground = (System.Windows.Media.Brush)FindResource("AccentStoneHover");
            InstalledModsListBox.ItemsSource = null;
        }
    }

    private void RefreshInstalledMods()
    {
        Directory.CreateDirectory(ModsFolderPath);

        List<ModItem> files = Directory.GetFiles(ModsFolderPath)
            .Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
            .Select(f => new ModItem
            {
                FileName = Path.GetFileName(f),
                FullPath = f,
                IsEnabled = f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
            })
            .OrderBy(m => m.DisplayName)
            .ToList();

        InstalledModsListBox.ItemsSource = files;
    }

    private void AddModFromFileButton_Click(object sender, RoutedEventArgs e)
    {
        string loader = (LoaderComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? _config.Loader;
        if (!IsModdedLoader(loader))
        {
            MessageBox.Show("Wersja Vanilla nie obsługuje modów. Wybierz Fabric, Forge lub NeoForge.",
                            "Stone Launcher", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Directory.CreateDirectory(ModsFolderPath);

        var dialog = new OpenFileDialog
        {
            Title = "Wybierz pliki modów (.jar)",
            Filter = "Pliki modów Minecraft (*.jar)|*.jar",
            Multiselect = true
        };

        if (dialog.ShowDialog() == true)
        {
            foreach (string sourceFile in dialog.FileNames)
            {
                string fileName = Path.GetFileName(sourceFile);
                string destPath = Path.Combine(ModsFolderPath, fileName);

                string disabledPath = destPath + ".disabled";
                if (File.Exists(disabledPath))
                    File.Delete(disabledPath);

                File.Copy(sourceFile, destPath, overwrite: true);
            }

            RefreshInstalledMods();
            AppendConsoleLine($"Dodano {dialog.FileNames.Length} mod(ów) do folderu mods.");
        }
    }

    private void ModToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: ModItem mod } && File.Exists(mod.FullPath))
        {
            string basePath = mod.FullPath.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase)
                ? mod.FullPath[..^".disabled".Length]
                : mod.FullPath;

            string newPath = mod.IsEnabled == true ? basePath : basePath + ".disabled";

            if (!string.Equals(mod.FullPath, newPath, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(mod.FullPath, newPath, overwrite: true);
                RefreshInstalledMods();
            }
        }
    }

    private LauncherConfig ReadConfigFromUi()
    {
        string selectedLoader = (LoaderComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Forge";
        string selectedVersion = VersionComboBox.SelectedItem?.ToString() ?? "1.21.3";
        string? server = string.IsNullOrWhiteSpace(ServerTextBox.Text) ? null : ServerTextBox.Text.Trim();

        var cfg = new LauncherConfig
        {
            Username = string.IsNullOrWhiteSpace(UsernameTextBox.Text) ? "ALANABRELEK" : UsernameTextBox.Text.Trim(),
            GameVersion = selectedVersion,
            Loader = selectedLoader,
            ServerAddress = server,
            RamMb = (int)Math.Round(RamSlider.Value),
            JavaExePath = JavaPathTextBox.Text.Trim()
        };

        RefreshSummaryCards();
        return cfg;
    }

    private async void LaunchButton_Click(object sender, RoutedEventArgs e)
    {
        LauncherConfig current = ReadConfigFromUi();

        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        SetBusyState(true, $"Przygotowywanie Javy i plików dla {current.GameVersion} ({current.Loader})...");
        var progress = new Progress<string>(AppendConsoleLine);

        try
        {
            string resolvedJavaExe = await _javaRuntimeManager.EnsureJavaForGameVersionAsync(
                gameDirectory: _gameDirectory,
                gameVersion: current.GameVersion,
                configuredJavaPath: current.JavaExePath,
                progress: progress,
                cancellationToken: _cts.Token);

            current.JavaExePath = resolvedJavaExe;
            JavaPathTextBox.Text = resolvedJavaExe;
            current.Save(_gameDirectory);

            ModLoaderKind loaderKind = ModLoaderManager.ParseLoader(current.Loader);

            if (loaderKind == ModLoaderKind.Vanilla)
            {
                await _mojangVanillaService.EnsureVanillaInstalledAsync(
                    minecraftRootDir: _gameDirectory,
                    versionId: current.GameVersion,
                    progress: progress,
                    cancellationToken: _cts.Token);
            }
            else
            {
                await _modLoaderManager.EnsureInstalledAsync(
                    minecraftRootDir: _gameDirectory,
                    javaExePath: resolvedJavaExe,
                    loaderName: current.Loader,
                    gameVersion: current.GameVersion,
                    statusProgress: progress,
                    cancellationToken: _cts.Token);
            }

            Dispatcher.Invoke(() => PopulateVersionsList(current.GameVersion));

            string[] customArgs = ["--username", current.Username, "--gameDir", _gameDirectory];

            var launchRequest = new LaunchRequest(
                GameDirectory: _gameDirectory,
                JavaExePath: resolvedJavaExe,
                VersionId: current.GameVersion,
                LoaderType: current.Loader,
                Username: current.Username,
                RamMb: current.RamMb,
                ServerAddress: current.ServerAddress,
                GameAndJvmArguments: customArgs);

            _sessionLaunches++;
            RefreshSummaryCards();

            AppendConsoleLine($"Uruchamianie {current.GameVersion} ({current.Loader}) jako {current.Username} ({current.RamMb} MB)...");
            int exitCode = await _gameRunnerService.RunAsync(launchRequest, progress, _cts.Token);
            AppendConsoleLine($"Gra zakończyła działanie (kod wyjścia: {exitCode}).");
            StatusTextBlock.Text = $"Zakończono (kod {exitCode})";
        }
        catch (OperationCanceledException)
        {
            AppendConsoleLine("Operacja anulowana przez użytkownika.");
            StatusTextBlock.Text = "Anulowano";
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[BŁĄD] {ex.Message}");
            StatusTextBlock.Text = "Wystąpił błąd";
            MessageBox.Show(ex.Message, "Stone Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusyState(false, StatusTextBlock.Text);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async void SearchModrinth_Click(object sender, RoutedEventArgs e)
    {
        LauncherConfig current = ReadConfigFromUi();
        SearchModrinthButton.IsEnabled = false;
        StatusTextBlock.Text = "Szukanie modów na Modrinth...";

        try
        {
            List<ModrinthModItem> mods = await _modrinthService.SearchModsAsync(
                ModrinthSearchBox.Text,
                current.Loader,
                current.GameVersion);

            ModrinthResultsListBox.ItemsSource = mods;
            StatusTextBlock.Text = $"Znaleziono {mods.Count} modów na Modrinth.";
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Modrinth] {ex.Message}");
            StatusTextBlock.Text = "Błąd wyszukiwania Modrinth";
        }
        finally
        {
            SearchModrinthButton.IsEnabled = true;
        }
    }

    private void ModrinthSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            SearchModrinth_Click(sender, e);
        }
    }

    private async void DownloadModrinthMod_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ModrinthModItem mod })
            return;

        LauncherConfig current = ReadConfigFromUi();
        if (!IsModdedLoader(current.Loader))
        {
            MessageBox.Show("Wersja Vanilla nie obsługuje modów. Wybierz Fabric, Forge lub NeoForge.",
                            "Stone Launcher", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        StatusTextBlock.Text = $"Pobieranie {mod.Title}...";

        try
        {
            string savedFile = await _modrinthService.DownloadModToModsFolderAsync(
                mod,
                _gameDirectory,
                current.Loader,
                current.GameVersion);

            RefreshInstalledMods();
            AppendConsoleLine($"[Modrinth] Pobrano {savedFile} do .stone_minecraft\\mods.");
            StatusTextBlock.Text = $"Pobrano: {savedFile}";
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Modrinth] Błąd pobierania {mod.Title}: {ex.Message}");
            StatusTextBlock.Text = "Błąd pobierania moda";
        }
    }

    private void RefreshVersions_Click(object sender, RoutedEventArgs e)
    {
        string? currentSelection = VersionComboBox.SelectedItem?.ToString();
        PopulateVersionsList(currentSelection);
        _ = SyncMojangVersionsInBackgroundAsync();
        AppendConsoleLine("Odświeżono listę wersji.");
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void BrowseJava_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Pliki wykonywalne Javy (javaw.exe;java.exe)|javaw.exe;java.exe|Wszystkie pliki (*.*)|*.*",
            Title = "Wybierz javaw.exe lub java.exe"
        };

        if (dialog.ShowDialog() == true)
        {
            JavaPathTextBox.Text = dialog.FileName;
        }
    }

    private void ClearLogs_Click(object sender, RoutedEventArgs e) => ConsoleTextBox.Clear();

    private void AppendConsoleLine(string line)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AppendConsoleLine(line));
            return;
        }

        ConsoleTextBox.AppendText($"{line}{Environment.NewLine}");
        ConsoleTextBox.ScrollToEnd();
        StatusTextBlock.Text = line;
    }

    private void SetBusyState(bool isBusy, string status)
    {
        LaunchButton.IsEnabled = !isBusy;
        CancelButton.IsEnabled = isBusy;
        StatusTextBlock.Text = status;
    }
}
