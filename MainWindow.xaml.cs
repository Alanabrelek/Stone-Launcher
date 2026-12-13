using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using StoneLauncher.Core;

namespace StoneLauncher;

public partial class MainWindow : Window
{
    private const int MaxConsoleLines = 1500;

    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    private static readonly string[] FallbackMinecraftVersions =
    [
        "1.21.4",
        "1.21.3",
        "1.20.4",
        "1.20.1",
        "1.19.4",
        "1.18.2",
        "1.16.5",
        "1.12.2"
    ];

    private readonly ObservableCollection<ModItem> _installedMods = [];
    private readonly ModrinthService _modrinthService;
    private readonly ModLoaderManager _modLoaderManager;
    private readonly MojangVanillaService _vanillaService;
    private readonly JavaRuntimeManager _javaRuntimeManager;
    private readonly GameRunnerService _gameRunnerService;

    private readonly ConcurrentQueue<string> _pendingLogLines = new();
    private readonly DispatcherTimer _consoleFlushTimer;

    private CancellationTokenSource? _activeCts;
    private int _launchesCount;

    public MainWindow()
    {
        InitializeComponent();

        _consoleFlushTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(140)
        };
        _consoleFlushTimer.Tick += ConsoleFlushTimer_Tick;
        _consoleFlushTimer.Start();

        string gameDir = GetGameDirectory();
        LauncherConfig config = LauncherConfig.LoadOrCreate(gameDir);

        _modrinthService = new ModrinthService(SharedHttpClient);
        _modLoaderManager = new ModLoaderManager(
            SharedHttpClient,
            new OfficialModLoaderUrlResolver(SharedHttpClient));
        _vanillaService = new MojangVanillaService(SharedHttpClient);
        _javaRuntimeManager = new JavaRuntimeManager(SharedHttpClient);
        _gameRunnerService = new GameRunnerService();

        InstalledModsListBox.ItemsSource = _installedMods;

        UsernameTextBox.Text = string.IsNullOrWhiteSpace(config.Username)
            ? "ALANABRELEK"
            : config.Username;

        if (!string.IsNullOrWhiteSpace(config.ServerAddress))
            ServerTextBox.Text = config.ServerAddress;

        RamSlider.Value = Math.Clamp(config.RamMb, (int)RamSlider.Minimum, (int)RamSlider.Maximum);

        if (!string.IsNullOrWhiteSpace(config.JavaExePath))
            JavaPathTextBox.Text = config.JavaExePath;

        SelectLoaderInComboBox(config.Loader);

        RefreshInstalledMods();
        UpdateSummaryTexts();
        _ = LoadVersionsAsync(showStatusMessage: false, preferredVersion: config.GameVersion);
    }

    protected override void OnClosed(EventArgs e)
    {
        _consoleFlushTimer.Stop();
        _consoleFlushTimer.Tick -= ConsoleFlushTimer_Tick;
        base.OnClosed(e);
    }

    private string GetGameDirectory() => LauncherConfig.GetDefaultGameDirectory();

    private string GetSelectedVersion()
    {
        if (VersionComboBox.SelectedItem is string s && !string.IsNullOrWhiteSpace(s))
            return s;

        if (!string.IsNullOrWhiteSpace(VersionComboBox.Text))
            return VersionComboBox.Text.Trim();

        return "1.21.3";
    }

    private string GetSelectedLoader()
    {
        if (LoaderComboBox.SelectedItem is ComboBoxItem item &&
            item.Content is string content &&
            !string.IsNullOrWhiteSpace(content))
        {
            return content.Trim();
        }

        return "Forge";
    }

    private void SelectLoaderInComboBox(string? loaderName)
    {
        if (string.IsNullOrWhiteSpace(loaderName))
            return;

        foreach (object obj in LoaderComboBox.Items)
        {
            if (obj is ComboBoxItem item &&
                item.Content is string text &&
                string.Equals(text.Trim(), loaderName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                LoaderComboBox.SelectedItem = item;
                return;
            }
        }
    }

    private void PersistConfig(string? resolvedJavaPath = null)
    {
        string gameDir = GetGameDirectory();
        var cfg = new LauncherConfig
        {
            Username = string.IsNullOrWhiteSpace(UsernameTextBox.Text) ? "ALANABRELEK" : UsernameTextBox.Text.Trim(),
            GameVersion = GetSelectedVersion(),
            Loader = GetSelectedLoader(),
            ServerAddress = string.IsNullOrWhiteSpace(ServerTextBox.Text) ? null : ServerTextBox.Text.Trim(),
            RamMb = (int)RamSlider.Value,
            JavaExePath = !string.IsNullOrWhiteSpace(JavaPathTextBox.Text)
                ? JavaPathTextBox.Text.Trim()
                : (resolvedJavaPath ?? string.Empty)
        };
        cfg.Save(gameDir);
    }

    private void UpdateSummaryTexts()
    {
        string version = GetSelectedVersion();
        string loader = GetSelectedLoader();
        int ram = (int)RamSlider.Value;
        string server = ServerTextBox.Text.Trim();
        string username = string.IsNullOrWhiteSpace(UsernameTextBox.Text) ? "ALANABRELEK" : UsernameTextBox.Text.Trim();

        PlayerBadgeTextBlock.Text = $"Gracz: {username}";
        ActiveProfileSummaryTextBlock.Text = $"{version} • {loader}";
        ServerInfoTextBlock.Text = string.IsNullOrWhiteSpace(server)
            ? "Serwer: brak (menu główne gry)"
            : $"Serwer: {server}";
        RamStatTextBlock.Text = $"{ram} MB";
        LaunchesStatTextBlock.Text = _launchesCount.ToString();
        VersionsStatTextBlock.Text = VersionComboBox.Items.Count.ToString();

        ModLoaderStatusTextBlock.Text = string.Equals(loader, "Vanilla", StringComparison.OrdinalIgnoreCase)
            ? "Wybrano Vanilla — mody nie będą ładowane."
            : $"Mody aktywne dla: {loader} ({version}).";
    }

    private async void RefreshVersions_Click(object sender, RoutedEventArgs e)
    {
        await LoadVersionsAsync(showStatusMessage: true);
    }

    private async Task LoadVersionsAsync(bool showStatusMessage = false, string? preferredVersion = null)
    {
        string targetSelection = !string.IsNullOrWhiteSpace(preferredVersion)
            ? preferredVersion.Trim()
            : GetSelectedVersion();

        var versions = new List<string>();

        try
        {
            if (showStatusMessage)
                StatusTextBlock.Text = "Pobieranie listy wersji z Mojang...";

            List<string> fetched = await _vanillaService.FetchReleaseVersionsAsync(CancellationToken.None);
            versions.AddRange(fetched);
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Wersje] Nie udało się pobrać manifestu Mojang ({ex.Message}) — użyto listy zapasowej.");
        }

        if (versions.Count == 0)
        {
            versions.AddRange(FallbackMinecraftVersions);
        }

        VersionComboBox.Items.Clear();
        foreach (string version in versions)
        {
            VersionComboBox.Items.Add(version);
        }

        if (VersionComboBox.Items.Contains(targetSelection))
        {
            VersionComboBox.SelectedItem = targetSelection;
        }
        else if (VersionComboBox.Items.Contains("1.21.3"))
        {
            VersionComboBox.SelectedItem = "1.21.3";
        }
        else if (VersionComboBox.Items.Count > 0)
        {
            VersionComboBox.SelectedIndex = 0;
        }

        UpdateSummaryTexts();
        AppendConsoleLine($"[Wersje] Załadowano wersji: {VersionComboBox.Items.Count}.");

        if (showStatusMessage)
            StatusTextBlock.Text = $"Załadowano {VersionComboBox.Items.Count} wersji.";
    }

    private void RefreshInstalledMods()
    {
        _installedMods.Clear();

        string modsDir = Path.Combine(GetGameDirectory(), "mods");
        if (!Directory.Exists(modsDir))
            return;

        foreach (string filePath in Directory.EnumerateFiles(modsDir)
                     .Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                               f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            string fileName = Path.GetFileName(filePath);
            bool isEnabled = fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);

            _installedMods.Add(new ModItem
            {
                FileName = fileName,
                FullPath = filePath,
                IsEnabled = isEnabled
            });
        }
    }

    private void ModToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: ModItem mod })
            return;

        try
        {
            if (string.IsNullOrWhiteSpace(mod.FullPath) || !File.Exists(mod.FullPath))
            {
                RefreshInstalledMods();
                return;
            }

            bool enable = mod.IsEnabled;
            string currentPath = mod.FullPath;
            string targetPath;

            if (enable)
            {
                targetPath = currentPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                    ? currentPath[..^".disabled".Length]
                    : currentPath;
            }
            else
            {
                targetPath = currentPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                    ? currentPath
                    : $"{currentPath}.disabled";
            }

            if (!string.Equals(currentPath, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(targetPath))
                    File.Delete(targetPath);

                File.Move(currentPath, targetPath);
            }

            RefreshInstalledMods();
            AppendConsoleLine($"[Mody] {(enable ? "Włączono" : "Wyłączono")}: {mod.DisplayName}");
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Błąd modów] {ex.Message}");
            RefreshInstalledMods();
        }
    }

    private void AddModFromFileButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Wybierz plik moda (.jar)",
            Filter = "Pliki modów Minecraft (*.jar)|*.jar|Wszystkie pliki (*.*)|*.*",
            Multiselect = true
        };

        if (dialog.ShowDialog(this) != true)
            return;

        string modsDir = Path.Combine(GetGameDirectory(), "mods");
        Directory.CreateDirectory(modsDir);

        int added = 0;
        foreach (string sourcePath in dialog.FileNames)
        {
            if (!File.Exists(sourcePath))
                continue;

            string destPath = Path.Combine(modsDir, Path.GetFileName(sourcePath));
            File.Copy(sourcePath, destPath, overwrite: true);
            added++;
        }

        RefreshInstalledMods();
        AppendConsoleLine($"[Mody] Dodano plików do folderu mods: {added}");
    }

    private async void SearchModrinth_Click(object sender, RoutedEventArgs e)
    {
        await RunModrinthSearchAsync();
    }

    private async void ModrinthSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await RunModrinthSearchAsync();
        }
    }

    private async Task RunModrinthSearchAsync()
    {
        try
        {
            SearchModrinthButton.IsEnabled = false;
            StatusTextBlock.Text = "Szukanie modów w Modrinth...";

            string query = ModrinthSearchBox.Text.Trim();
            string loader = GetSelectedLoader();
            string version = GetSelectedVersion();

            List<ModrinthModItem> hits = await _modrinthService.SearchModsAsync(
                query,
                loader,
                version,
                CancellationToken.None);

            ModrinthResultsListBox.ItemsSource = hits;
            StatusTextBlock.Text = $"Znaleziono {hits.Count} wyników w Modrinth.";
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Modrinth] Błąd wyszukiwania: {ex.Message}");
            StatusTextBlock.Text = "Błąd wyszukiwania w Modrinth.";
        }
        finally
        {
            SearchModrinthButton.IsEnabled = true;
        }
    }

    private async void DownloadModrinthMod_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ModrinthModItem mod })
            return;

        try
        {
            StatusTextBlock.Text = $"Pobieranie {mod.Title}...";
            string fileName = await _modrinthService.DownloadModToModsFolderAsync(
                mod,
                GetGameDirectory(),
                GetSelectedLoader(),
                GetSelectedVersion(),
                CancellationToken.None);

            RefreshInstalledMods();
            AppendConsoleLine($"[Modrinth] Pobrano: {fileName}");
            StatusTextBlock.Text = $"Pobrano {fileName}.";
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Modrinth] Błąd pobierania {mod.Title}: {ex.Message}");
            StatusTextBlock.Text = "Błąd pobierania moda.";
        }
    }

    private async void LaunchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeCts is not null)
            return;

        UpdateSummaryTexts();
        string gameDir = GetGameDirectory();
        string versionId = GetSelectedVersion();
        string loaderName = GetSelectedLoader();
        string username = string.IsNullOrWhiteSpace(UsernameTextBox.Text) ? "ALANABRELEK" : UsernameTextBox.Text.Trim();
        int ramMb = (int)RamSlider.Value;
        string? serverAddress = string.IsNullOrWhiteSpace(ServerTextBox.Text) ? null : ServerTextBox.Text.Trim();
        string configuredJava = JavaPathTextBox.Text.Trim();

        PersistConfig();

        _activeCts = new CancellationTokenSource();
        LaunchButton.IsEnabled = false;
        CancelButton.IsEnabled = true;

        var progress = new Progress<string>(AppendConsoleLine);

        try
        {
            string javaExePath = await _javaRuntimeManager.EnsureJavaForGameVersionAsync(
                gameDir,
                versionId,
                configuredJava,
                progress,
                _activeCts.Token);

            await _vanillaService.EnsureVanillaInstalledAsync(
                gameDir,
                versionId,
                progress,
                _activeCts.Token);

            await _modLoaderManager.EnsureInstalledAsync(
                gameDir,
                javaExePath,
                loaderName,
                versionId,
                progress,
                _activeCts.Token);

            var request = new LaunchRequest(
                gameDir,
                javaExePath,
                versionId,
                loaderName,
                username,
                ramMb,
                serverAddress,
                Array.Empty<string>());

            _launchesCount++;
            UpdateSummaryTexts();

            int exitCode = await _gameRunnerService.RunAsync(request, progress, _activeCts.Token);
            AppendConsoleLine($"[Launcher] Proces gry zakończył się kodem: {exitCode}");
            StatusTextBlock.Text = $"Zakończono (kod {exitCode}).";
        }
        catch (OperationCanceledException)
        {
            AppendConsoleLine("[Launcher] Uruchamianie zostało anulowane.");
            StatusTextBlock.Text = "Anulowano.";
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Błąd krytyczny] {ex.Message}");
            StatusTextBlock.Text = "Wystąpił błąd podczas uruchamiania.";
        }
        finally
        {
            _activeCts.Dispose();
            _activeCts = null;
            LaunchButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            RefreshInstalledMods();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
    }

    private void ClearLogs_Click(object sender, RoutedEventArgs e)
    {
        while (_pendingLogLines.TryDequeue(out _)) { }
        ConsoleTextBox.Clear();
        StatusTextBlock.Text = "Wyczyszczono logi.";
    }

    private void BrowseJava_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Wybierz javaw.exe lub java.exe",
            Filter = "Pliki wykonywalne Java (javaw.exe;java.exe)|javaw.exe;java.exe|Wszystkie pliki (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == true)
        {
            JavaPathTextBox.Text = dialog.FileName;
            PersistConfig(dialog.FileName);
        }
    }

    private void AppendConsoleLine(string line)
    {
        _pendingLogLines.Enqueue(line);
    }

    private void ConsoleFlushTimer_Tick(object? sender, EventArgs e)
    {
        if (_pendingLogLines.IsEmpty)
            return;

        var batch = new List<string>();
        string? lastLine = null;

        while (batch.Count < 250 && _pendingLogLines.TryDequeue(out string? line))
        {
            if (line is null) continue;
            batch.Add(line);
            lastLine = line;
        }

        if (batch.Count == 0)
            return;

        ConsoleTextBox.AppendText(string.Join(Environment.NewLine, batch) + Environment.NewLine);

        if (lastLine is not null)
            StatusTextBlock.Text = lastLine;

        if (ConsoleTextBox.LineCount > MaxConsoleLines)
        {
            int removeLines = ConsoleTextBox.LineCount - MaxConsoleLines;
            int charIndex = 0;
            for (int i = 0; i < removeLines && i < ConsoleTextBox.LineCount; i++)
            {
                charIndex += ConsoleTextBox.GetLineLength(i);
                if (i < ConsoleTextBox.LineCount - 1)
                    charIndex += Environment.NewLine.Length;
            }

            if (charIndex > 0 && charIndex <= ConsoleTextBox.Text.Length)
            {
                ConsoleTextBox.Select(0, charIndex);
                ConsoleTextBox.SelectedText = string.Empty;
            }
        }

        ConsoleTextBox.ScrollToEnd();
    }

    private void ShowTab(Panel targetPanel)
    {
        HomeStagePanel.Visibility = Visibility.Collapsed;
        VersionsPanel.Visibility = Visibility.Collapsed;
        LoadersPanel.Visibility = Visibility.Collapsed;
        PluginsPanel.Visibility = Visibility.Collapsed;
        ServersPanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Collapsed;

        targetPanel.Visibility = Visibility.Visible;
        UpdateSummaryTexts();
    }

    private void NavHome_Click(object sender, RoutedEventArgs e) => ShowTab(HomeStagePanel);
    private void NavVersions_Click(object sender, RoutedEventArgs e) => ShowTab(VersionsPanel);
    private void NavLoaders_Click(object sender, RoutedEventArgs e) => ShowTab(LoadersPanel);
    private void NavPlugins_Click(object sender, RoutedEventArgs e)
    {
        RefreshInstalledMods();
        ShowTab(PluginsPanel);
    }
    private void NavServers_Click(object sender, RoutedEventArgs e) => ShowTab(ServersPanel);
    private void NavSettings_Click(object sender, RoutedEventArgs e) => ShowTab(SettingsPanel);
}
