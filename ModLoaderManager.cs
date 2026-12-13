using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace StoneLauncher.Core;

public sealed class OfficialModLoaderUrlResolver : IModLoaderInstallerUrlResolver
{
    private const string ForgeMavenMetadataUrl =
        "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml";

    private const string NeoForgeMavenMetadataUrl =
        "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml";

    private readonly HttpClient _httpClient;

    public OfficialModLoaderUrlResolver(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<string> ResolveInstallerUrlAsync(
        ModLoaderKind loader,
        string gameVersion,
        CancellationToken cancellationToken)
    {
        return loader switch
        {
            ModLoaderKind.Forge => await ResolveForgeUrlAsync(gameVersion, cancellationToken),
            ModLoaderKind.NeoForge => await ResolveNeoForgeUrlAsync(gameVersion, cancellationToken),
            _ => throw new NotSupportedException($"Auto-instalacja dla {loader} nie jest tu obsługiwana.")
        };
    }

    private async Task<string> ResolveForgeUrlAsync(string gameVersion, CancellationToken cancellationToken)
    {
        string xml = await _httpClient.GetStringAsync(ForgeMavenMetadataUrl, cancellationToken);
        XDocument doc = XDocument.Parse(xml);

        string? version = doc.Descendants("version")
            .Select(x => x.Value.Trim())
            .Where(v => v.StartsWith($"{gameVersion}-", StringComparison.OrdinalIgnoreCase))
            .LastOrDefault();

        if (string.IsNullOrWhiteSpace(version))
            throw new InvalidOperationException($"Nie znaleziono instalatora Forge dla wersji {gameVersion}.");

        return $"https://maven.minecraftforge.net/net/minecraftforge/forge/{version}/forge-{version}-installer.jar";
    }

    private async Task<string> ResolveNeoForgeUrlAsync(string gameVersion, CancellationToken cancellationToken)
    {
        string xml = await _httpClient.GetStringAsync(NeoForgeMavenMetadataUrl, cancellationToken);
        XDocument doc = XDocument.Parse(xml);

        string[] parts = gameVersion.Split('.', StringSplitOptions.RemoveEmptyEntries);
        string neoPrefix = parts.Length >= 2 && parts[0] == "1"
            ? $"{parts[1]}.{parts[2]}."
            : $"{gameVersion}.";

        string? version = doc.Descendants("version")
            .Select(x => x.Value.Trim())
            .Where(v => v.StartsWith(neoPrefix, StringComparison.OrdinalIgnoreCase))
            .LastOrDefault();

        if (string.IsNullOrWhiteSpace(version))
            throw new InvalidOperationException($"Nie znaleziono instalatora NeoForge dla wersji {gameVersion}.");

        return $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{version}/neoforge-{version}-installer.jar";
    }
}

public sealed class ModrinthService
{
    private readonly HttpClient _httpClient;

    public ModrinthService(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<List<ModrinthModItem>> SearchModsAsync(
        string query,
        string? loader,
        string? gameVersion,
        CancellationToken cancellationToken = default)
    {
        string encodedQuery = Uri.EscapeDataString(string.IsNullOrWhiteSpace(query) ? "jei" : query.Trim());
        var facets = new List<string> { "[\"project_type:mod\"]" };

        if (!string.IsNullOrWhiteSpace(loader) &&
            !string.Equals(loader, "Vanilla", StringComparison.OrdinalIgnoreCase))
        {
            facets.Add($"[\"categories:{loader.Trim().ToLowerInvariant()}\"]");
        }

        if (!string.IsNullOrWhiteSpace(gameVersion))
        {
            facets.Add($"[\"versions:{gameVersion.Trim()}\"]");
        }

        string facetsParam = Uri.EscapeDataString($"[{string.Join(",", facets)}]");
        string url = $"https://api.modrinth.com/v2/search?query={encodedQuery}&limit=15&facets={facetsParam}";

        string json = await _httpClient.GetStringAsync(url, cancellationToken);
        using JsonDocument doc = JsonDocument.Parse(json);

        var results = new List<ModrinthModItem>();
        if (!doc.RootElement.TryGetProperty("hits", out JsonElement hits) || hits.ValueKind != JsonValueKind.Array)
            return results;

        foreach (JsonElement hit in hits.EnumerateArray())
        {
            string projectId = hit.TryGetProperty("project_id", out JsonElement pid) ? pid.GetString() ?? "" : "";
            string slug = hit.TryGetProperty("slug", out JsonElement sl) ? sl.GetString() ?? "" : "";
            string title = hit.TryGetProperty("title", out JsonElement ti) ? ti.GetString() ?? "Bez nazwy" : "Bez nazwy";
            string desc = hit.TryGetProperty("description", out JsonElement de) ? de.GetString() ?? "" : "";
            string author = hit.TryGetProperty("author", out JsonElement au) ? au.GetString() ?? "Modrinth" : "Modrinth";
            long downloads = hit.TryGetProperty("downloads", out JsonElement dl) && dl.TryGetInt64(out long d) ? d : 0;

            results.Add(new ModrinthModItem(projectId, slug, title, desc, author, downloads));
        }

        return results;
    }

    public async Task<string> DownloadModToModsFolderAsync(
        ModrinthModItem mod,
        string gameDirectory,
        string? loader,
        string? gameVersion,
        CancellationToken cancellationToken = default)
    {
        string versionsUrl = $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(mod.ProjectId)}/version";
        string json = await _httpClient.GetStringAsync(versionsUrl, cancellationToken);
        using JsonDocument doc = JsonDocument.Parse(json);

        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Nieprawidłowa odpowiedź API Modrinth.");

        JsonElement? bestVersion = null;
        string targetLoader = (loader ?? string.Empty).Trim().ToLowerInvariant();

        foreach (JsonElement ver in doc.RootElement.EnumerateArray())
        {
            bool loaderOk = string.IsNullOrWhiteSpace(targetLoader) || targetLoader == "vanilla";
            if (!loaderOk && ver.TryGetProperty("loaders", out JsonElement loadersEl) && loadersEl.ValueKind == JsonValueKind.Array)
            {
                loaderOk = loadersEl.EnumerateArray().Any(x =>
                    string.Equals(x.GetString(), targetLoader, StringComparison.OrdinalIgnoreCase));
            }

            bool versionOk = string.IsNullOrWhiteSpace(gameVersion);
            if (!versionOk && ver.TryGetProperty("game_versions", out JsonElement gvEl) && gvEl.ValueKind == JsonValueKind.Array)
            {
                versionOk = gvEl.EnumerateArray().Any(x =>
                    string.Equals(x.GetString(), gameVersion.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            if (loaderOk && versionOk)
            {
                bestVersion = ver;
                break;
            }

            bestVersion ??= ver;
        }

        if (bestVersion is null)
            throw new InvalidOperationException($"Nie znaleziono pliku moda {mod.Title} dla wybranej konfiguracji.");

        if (!bestVersion.Value.TryGetProperty("files", out JsonElement filesEl) ||
            filesEl.ValueKind != JsonValueKind.Array ||
            filesEl.GetArrayLength() == 0)
        {
            throw new InvalidOperationException($"Brak plików do pobrania dla {mod.Title}.");
        }

        JsonElement chosenFile = filesEl.EnumerateArray().FirstOrDefault(f =>
            f.TryGetProperty("primary", out JsonElement pri) && pri.ValueKind == JsonValueKind.True);

        if (chosenFile.ValueKind == JsonValueKind.Undefined)
            chosenFile = filesEl.EnumerateArray().First();

        string? rawUrl = chosenFile.TryGetProperty("url", out JsonElement urlEl) && urlEl.ValueKind == JsonValueKind.String
            ? urlEl.GetString()
            : null;

        if (string.IsNullOrWhiteSpace(rawUrl))
            throw new InvalidOperationException("Brak URL pliku moda w odpowiedzi Modrinth.");

        string? rawFilename = chosenFile.TryGetProperty("filename", out JsonElement fileEl) && fileEl.ValueKind == JsonValueKind.String
            ? fileEl.GetString()
            : null;

        string filename = string.IsNullOrWhiteSpace(rawFilename)
            ? $"{mod.Slug}.jar"
            : rawFilename;

        string modsDir = Path.Combine(gameDirectory, "mods");
        Directory.CreateDirectory(modsDir);
        string targetPath = Path.Combine(modsDir, filename);

        using HttpResponseMessage resp = await _httpClient.GetAsync(
            rawUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        resp.EnsureSuccessStatusCode();

        await using FileStream fs = File.Create(targetPath);
        await resp.Content.CopyToAsync(fs, cancellationToken);

        return filename;
    }
}

public sealed class ModLoaderManager
{
    private readonly HttpClient _httpClient;
    private readonly IModLoaderInstallerUrlResolver _urlResolver;

    public ModLoaderManager(HttpClient httpClient, IModLoaderInstallerUrlResolver urlResolver)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _urlResolver = urlResolver ?? throw new ArgumentNullException(nameof(urlResolver));
    }

    public static ModLoaderKind ParseLoader(string? loaderName)
    {
        return loaderName?.Trim().ToLowerInvariant() switch
        {
            "forge" => ModLoaderKind.Forge,
            "neoforge" => ModLoaderKind.NeoForge,
            "fabric" => ModLoaderKind.Fabric,
            _ => ModLoaderKind.Vanilla
        };
    }

    public bool IsProfileInstalled(string minecraftRootDir, ModLoaderKind loader, string gameVersion)
    {
        string versionsDir = Path.Combine(minecraftRootDir, "versions");
        if (!Directory.Exists(versionsDir))
            return false;

        if (loader == ModLoaderKind.Vanilla)
        {
            string vanillaJson = Path.Combine(versionsDir, gameVersion, $"{gameVersion}.json");
            return File.Exists(vanillaJson);
        }

        string loaderToken = loader == ModLoaderKind.NeoForge
            ? "neoforge"
            : loader.ToString().ToLowerInvariant();

        foreach (string dir in Directory.GetDirectories(versionsDir))
        {
            string dirName = Path.GetFileName(dir);
            string lowerName = dirName.ToLowerInvariant();

            if (!lowerName.Contains(gameVersion.ToLowerInvariant(), StringComparison.Ordinal))
                continue;

            string jsonPath = Path.Combine(dir, $"{dirName}.json");
            if (!File.Exists(jsonPath))
                continue;

            if (lowerName.Contains(loaderToken, StringComparison.Ordinal) || JsonMatchesLoader(jsonPath, loaderToken))
                return true;
        }

        return false;
    }

    public async Task EnsureInstalledAsync(
        string minecraftRootDir,
        string javaExePath,
        string loaderName,
        string gameVersion,
        IProgress<string> statusProgress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(statusProgress);
        LauncherConfig.ValidateJavaExecutable(javaExePath);

        ModLoaderKind loader = ParseLoader(loaderName);
        if (loader == ModLoaderKind.Vanilla)
            return;

        if (IsProfileInstalled(minecraftRootDir, loader, gameVersion))
        {
            statusProgress.Report($"Profil {loader} dla {gameVersion} jest już zainstalowany.");
            return;
        }

        statusProgress.Report($"Brak profilu {loader} dla {gameVersion} — pobieranie instalatora...");
        string installerUrl = await _urlResolver.ResolveInstallerUrlAsync(loader, gameVersion, cancellationToken);

        Directory.CreateDirectory(minecraftRootDir);
        string installersDir = Path.Combine(minecraftRootDir, "downloads", "installers");
        Directory.CreateDirectory(installersDir);

        string jarPath = Path.Combine(
            installersDir,
            $"{loader.ToString().ToLowerInvariant()}-{gameVersion}-installer.jar");

        using (HttpResponseMessage response = await _httpClient.GetAsync(
                   installerUrl,
                   HttpCompletionOption.ResponseHeadersRead,
                   cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            await using FileStream fs = File.Create(jarPath);
            await response.Content.CopyToAsync(fs, cancellationToken);
        }

        EnsureLauncherProfilesJson(minecraftRootDir);

        statusProgress.Report($"Instalowanie {loader} {gameVersion} do .stone_minecraft...");
        var outputLines = new List<string>();
        var linesLock = new object();
        long lastProgressTicks = Environment.TickCount64;
        string? latestSummaryLine = null;

        int exitCode = await Task.Run(async () =>
        {
            var psi = new ProcessStartInfo
            {
                FileName = javaExePath,
                Arguments = $"-jar \"{jarPath}\" --installClient \"{minecraftRootDir}\"",
                WorkingDirectory = minecraftRootDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.EnvironmentVariables.Remove("_JAVA_OPTIONS");
            psi.EnvironmentVariables.Remove("JAVA_TOOL_OPTIONS");

            using var process = new Process { StartInfo = psi };

            void HandleLine(string? data, bool isError)
            {
                if (string.IsNullOrWhiteSpace(data))
                    return;

                string formatted = isError ? $"[ERR] {data}" : data;
                lock (linesLock)
                {
                    outputLines.Add(formatted);
                }

                long now = Environment.TickCount64;
                bool important = isError ||
                                 data.Contains("Downloading", StringComparison.OrdinalIgnoreCase) ||
                                 data.Contains("Extracting", StringComparison.OrdinalIgnoreCase) ||
                                 data.Contains("Installed", StringComparison.OrdinalIgnoreCase) ||
                                 data.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                                 data.Contains("Exception", StringComparison.OrdinalIgnoreCase);

                if (important || now - lastProgressTicks >= 600)
                {
                    lastProgressTicks = now;
                    latestSummaryLine = data;
                    statusProgress.Report($"[{loader}] {data}");
                }
            }

            process.OutputDataReceived += (_, e) => HandleLine(e.Data, isError: false);
            process.ErrorDataReceived += (_, e) => HandleLine(e.Data, isError: true);

            if (!process.Start())
                throw new InvalidOperationException($"Nie udało się uruchomić instalatora {loader}.");

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                }
                throw;
            }

            return process.ExitCode;
        }, cancellationToken);

        if (!string.IsNullOrWhiteSpace(latestSummaryLine))
        {
            statusProgress.Report($"[{loader}] {latestSummaryLine}");
        }

        if (exitCode != 0)
        {
            string installerLogTail = ReadLatestInstallerLogTail(minecraftRootDir, jarPath);
            var sb = new StringBuilder();
            sb.Append($"Instalator {loader} zakończył się błędem (kod {exitCode}).");

            List<string> tailSnapshot;
            lock (linesLock)
            {
                tailSnapshot = outputLines.TakeLast(6).ToList();
            }

            if (tailSnapshot.Count > 0)
            {
                sb.AppendLine();
                sb.Append(string.Join(Environment.NewLine, tailSnapshot));
            }

            if (!string.IsNullOrWhiteSpace(installerLogTail))
            {
                sb.AppendLine();
                sb.Append("--- Log instalatora ---");
                sb.AppendLine();
                sb.Append(installerLogTail);
            }

            throw new InvalidOperationException(sb.ToString());
        }

        if (!IsProfileInstalled(minecraftRootDir, loader, gameVersion))
            throw new InvalidOperationException($"Instalator {loader} zakończył się, ale profil nie pojawił się w folderze versions.");

        statusProgress.Report($"Zainstalowano {loader} dla wersji {gameVersion}.");
    }

    private static void EnsureLauncherProfilesJson(string minecraftRootDir)
    {
        string profilesPath = Path.Combine(minecraftRootDir, "launcher_profiles.json");
        if (File.Exists(profilesPath))
            return;

        const string minimalProfilesJson = """
            {
              "profiles": {},
              "clientToken": "00000000-0000-0000-0000-000000000000",
              "launcherVersion": {
                "name": "StoneLauncher",
                "format": 21
              }
            }
            """;

        File.WriteAllText(profilesPath, minimalProfilesJson, Encoding.UTF8);
    }

    private static string ReadLatestInstallerLogTail(string minecraftRootDir, string jarPath)
    {
        try
        {
            string[] candidates =
            [
                $"{jarPath}.log",
                Path.Combine(minecraftRootDir, $"{Path.GetFileName(jarPath)}.log")
            ];

            string? existingLog = candidates.FirstOrDefault(File.Exists);
            if (existingLog is null && Directory.Exists(minecraftRootDir))
            {
                existingLog = Directory.EnumerateFiles(minecraftRootDir, "*installer*.log", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
            }

            if (existingLog is null)
                return string.Empty;

            string[] lines = File.ReadAllLines(existingLog);
            return string.Join(Environment.NewLine, lines.TakeLast(10));
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool JsonMatchesLoader(string jsonPath, string loaderToken)
    {
        try
        {
            using FileStream stream = File.OpenRead(jsonPath);
            using JsonDocument doc = JsonDocument.Parse(stream);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("id", out JsonElement idProp) &&
                idProp.GetString()?.Contains(loaderToken, StringComparison.OrdinalIgnoreCase) == true)
            {
                return true;
            }

            if (root.TryGetProperty("mainClass", out JsonElement mainClassProp) &&
                mainClassProp.GetString()?.Contains(loaderToken, StringComparison.OrdinalIgnoreCase) == true)
            {
                return true;
            }
        }
        catch
        {
        
        }

        return false;
    }
}
