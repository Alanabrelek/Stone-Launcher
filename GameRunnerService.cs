using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace StoneLauncher.Core;

public sealed class GameRunnerService
{
    private readonly SemaphoreSlim _downloadGate = new(4, 4);
    private readonly SemaphoreSlim _logFileLock = new(1, 1);

    private static readonly string[] ModuleJarPrefixes =
    [
        "bootstraplauncher-",
        "securejarhandler-",
        "jopt-simple-",
        "log4j-core-",
        "log4j-api-",
        "log4j-slf4j2-impl-",
        "slf4j-api-",
        "asm-",
        "asm-commons-",
        "asm-tree-",
        "asm-util-",
        "asm-analysis-",
        "modlauncher-",
        "mergetool-",
        "jarjar-",
        "fmlloader-",
        "fmlcore-",
        "javafmllanguage-",
        "mclanguage-",
        "accessors-",
        "unsafe-"
    ];

    public async Task<int> RunAsync(
        LaunchRequest request,
        IProgress<string> logOutput,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(logOutput);

        LauncherConfig.ValidateJavaExecutable(request.JavaExePath);

        Directory.CreateDirectory(request.GameDirectory);
        string logsDir = Path.Combine(request.GameDirectory, "logs");
        Directory.CreateDirectory(logsDir);

        string sessionLogPath = Path.Combine(
            logsDir,
            $"stone_launch_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log");

        int safeMaxRam = Math.Clamp(request.RamMb, 1024, 12288);
        int minRam = Math.Min(safeMaxRam, 1024);

        string? versionJsonPath = ResolveVersionJsonPath(
            request.GameDirectory,
            request.VersionId,
            request.LoaderType);

        string effectiveVersionId = versionJsonPath is not null
            ? (Path.GetFileName(Path.GetDirectoryName(versionJsonPath)) ?? request.VersionId)
            : request.VersionId;

        var cpEntries = new List<string>();
        string mainClass = "net.minecraft.client.main.Main";
        string assetIndex = "17";

        if (versionJsonPath is not null)
        {
            var collectedClasspath = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            (string? resolvedMainClass, string? resolvedAssetIndex) = CollectFromVersionJson(
                request.GameDirectory,
                versionJsonPath,
                collectedClasspath,
                visited: new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(resolvedMainClass))
                mainClass = resolvedMainClass;

            if (!string.IsNullOrWhiteSpace(resolvedAssetIndex))
                assetIndex = resolvedAssetIndex;

            cpEntries.AddRange(collectedClasspath);
        }

        string librariesDir = Path.Combine(request.GameDirectory, "libraries");
        bool usedFallbackAllLibraries = false;
        if (cpEntries.Count == 0 && Directory.Exists(librariesDir))
        {
            usedFallbackAllLibraries = true;
            foreach (string jar in Directory.EnumerateFiles(librariesDir, "*.jar", SearchOption.AllDirectories))
            {
                cpEntries.Add(jar);
            }
        }

        string clientJarCandidate = Path.Combine(
            request.GameDirectory,
            "versions",
            effectiveVersionId,
            $"{effectiveVersionId}.jar");
        if (File.Exists(clientJarCandidate) && !cpEntries.Contains(clientJarCandidate, StringComparer.OrdinalIgnoreCase))
        {
            cpEntries.Add(clientJarCandidate);
        }

        var candidateModuleJars = new List<string>(cpEntries);

        if (!usedFallbackAllLibraries && Directory.Exists(librariesDir))
        {
            foreach (string jar in Directory.EnumerateFiles(librariesDir, "*.jar", SearchOption.AllDirectories))
            {
                string fileName = Path.GetFileName(jar);
                bool matchesModulePrefix = ModuleJarPrefixes.Any(p =>
                    fileName.StartsWith(p, StringComparison.OrdinalIgnoreCase));

                if (!matchesModulePrefix)
                    continue;

                if (!candidateModuleJars.Contains(jar, StringComparer.OrdinalIgnoreCase))
                {
                    candidateModuleJars.Add(jar);
                }
            }
        }

        var moduleJars = SelectDeduplicatedModuleJars(candidateModuleJars);

        var moduleJarSet = new HashSet<string>(moduleJars, StringComparer.OrdinalIgnoreCase);
        var filteredCpEntries = cpEntries
            .Where(jar => !moduleJarSet.Contains(jar))
            .ToList();

        string classpathValue = string.Join(";", filteredCpEntries);

        var argsBuilder = new StringBuilder();
        argsBuilder.Append($"-Xms{minRam}M -Xmx{safeMaxRam}M ");
        argsBuilder.Append($"-Djava.library.path=\"{Path.Combine(request.GameDirectory, "natives")}\" ");

        bool isModdedBootstrap = mainClass.Contains("bootstraplauncher", StringComparison.OrdinalIgnoreCase) ||
                                 !(string.IsNullOrWhiteSpace(request.LoaderType) ||
                                   request.LoaderType.Equals("vanilla", StringComparison.OrdinalIgnoreCase));

        bool isForge = effectiveVersionId.Contains("forge", StringComparison.OrdinalIgnoreCase) ||
                       (request.LoaderType?.Contains("forge", StringComparison.OrdinalIgnoreCase) ?? false);

        if (isModdedBootstrap)
        {
            if (moduleJars.Count > 0)
            {
                argsBuilder.Append($"-p \"{string.Join(";", moduleJars)}\" ");
                argsBuilder.Append("--add-modules ALL-MODULE-PATH ");
            }

            string[] jvmModuleArgs =
            [
                "--add-opens java.base/java.lang.invoke=ALL-UNNAMED",
                "--add-opens java.base/java.lang.invoke=cpw.mods.securejarhandler",
                "--add-opens java.base/java.lang.invoke=cpw.mods.modlauncher",
                "--add-opens java.base/java.lang=ALL-UNNAMED",
                "--add-opens java.base/java.lang=cpw.mods.securejarhandler",
                "--add-opens java.base/java.lang=cpw.mods.modlauncher",
                "--add-opens java.base/java.lang.reflect=ALL-UNNAMED",
                "--add-opens java.base/java.lang.reflect=cpw.mods.modlauncher",
                "--add-opens java.base/java.nio.file=ALL-UNNAMED",
                "--add-opens java.base/java.nio.file=cpw.mods.securejarhandler",
                "--add-opens java.base/java.util=ALL-UNNAMED",
                "--add-opens java.base/java.util=cpw.mods.modlauncher",
                "--add-exports jdk.naming.dns/com.sun.jndi.dns=ALL-UNNAMED",
                "--add-exports java.net.http/jdk.internal.net.http=ALL-UNNAMED"
            ];

            foreach (string jvmArg in jvmModuleArgs)
            {
                argsBuilder.Append($"{jvmArg} ");
            }
        }

        if (!string.IsNullOrWhiteSpace(classpathValue))
        {
            argsBuilder.Append($"-cp \"{classpathValue}\" ");
        }

        argsBuilder.Append($"{mainClass} ");
        argsBuilder.Append($"--username \"{request.Username}\" ");
        argsBuilder.Append($"--version \"{effectiveVersionId}\" ");
        argsBuilder.Append($"--gameDir \"{request.GameDirectory}\" ");
        argsBuilder.Append($"--assetsDir \"{Path.Combine(request.GameDirectory, "assets")}\" ");
        argsBuilder.Append($"--assetIndex {assetIndex} ");
        argsBuilder.Append("--accessToken 0 ");
        argsBuilder.Append("--userType legacy ");

        var extraArgs = request.GameAndJvmArguments ?? Array.Empty<string>();
        bool hasLaunchTarget = extraArgs.Any(a => a.StartsWith("--launchTarget", StringComparison.OrdinalIgnoreCase));
        bool hasMcVersion = extraArgs.Any(a => a.StartsWith("--fml.mcVersion", StringComparison.OrdinalIgnoreCase));
        bool hasForgeVersion = extraArgs.Any(a => a.StartsWith("--fml.forgeVersion", StringComparison.OrdinalIgnoreCase));
        bool hasForgeGroup = extraArgs.Any(a => a.StartsWith("--fml.forgeGroup", StringComparison.OrdinalIgnoreCase));

        if (isForge)
        {
            if (!hasLaunchTarget)
                argsBuilder.Append("--launchTarget forgeclient ");

            if (!hasMcVersion)
            {
                Match mcMatch = Regex.Match(request.VersionId ?? string.Empty, @"\d+\.\d+(?:\.\d+)?");
                string mcVer = mcMatch.Success ? mcMatch.Value : "1.20.1";
                argsBuilder.Append($"--fml.mcVersion {mcVer} ");
            }

            if (!hasForgeVersion)
            {
                Match forgeMatch = Regex.Match(effectiveVersionId, @"forge-(.+)$", RegexOptions.IgnoreCase);
                if (forgeMatch.Success)
                    argsBuilder.Append($"--fml.forgeVersion {forgeMatch.Groups[1].Value} ");
            }

            if (!hasForgeGroup)
                argsBuilder.Append("--fml.forgeGroup net.minecraftforge ");
        }

        foreach (string arg in extraArgs)
        {
            if (string.IsNullOrWhiteSpace(arg)) continue;
            if (arg.StartsWith("--username", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--gameDir", StringComparison.OrdinalIgnoreCase))
                continue;
            if (arg.Equals(request.Username, StringComparison.Ordinal) ||
                arg.Equals(request.GameDirectory, StringComparison.Ordinal))
                continue;

            argsBuilder.Append(arg.Contains(' ') ? $"\"{arg}\" " : $"{arg} ");
        }

        if (!string.IsNullOrWhiteSpace(request.ServerAddress))
        {
            argsBuilder.Append($"--server {request.ServerAddress.Trim()} ");
        }

        var psi = new ProcessStartInfo
        {
            FileName = request.JavaExePath,
            Arguments = argsBuilder.ToString().Trim(),
            WorkingDirectory = request.GameDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.EnvironmentVariables.Remove("_JAVA_OPTIONS");
        psi.EnvironmentVariables.Remove("JAVA_TOOL_OPTIONS");

        await using var logFileStream = new FileStream(
            sessionLogPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.ReadWrite);
        await using var logWriter = new StreamWriter(logFileStream, Encoding.UTF8) { AutoFlush = true };

        string joptFound = moduleJars.FirstOrDefault(j =>
            Path.GetFileName(j).Contains("jopt", StringComparison.OrdinalIgnoreCase)) ?? "BRAK";

        await WriteLineLockedAsync(
            logWriter,
            $"=== Stone Launcher | Wersja: {effectiveVersionId} ({request.LoaderType}) | MainClass: {mainClass} | AssetIndex: {assetIndex} | CP jars: {filteredCpEntries.Count} | Mod jars: {moduleJars.Count} | Jopt: {joptFound} | Nick: {request.Username} | RAM: {safeMaxRam} MB ===");
        logOutput.Report($"[Launcher] Profil: {effectiveVersionId} | MainClass: {mainClass} | AssetIndex: {assetIndex} | Bibliotek w classpath: {filteredCpEntries.Count} | Mod jars: {moduleJars.Count} | Jopt: {Path.GetFileName(joptFound)}");

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            logOutput.Report(e.Data);
            _ = WriteLineSafeAsync(logWriter, e.Data);
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            string line = $"[ERR] {e.Data}";
            logOutput.Report(line);
            _ = WriteLineSafeAsync(logWriter, line);
        };

        if (!process.Start())
            throw new InvalidOperationException("Nie udało się uruchomić procesu Javy.");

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
                process.Kill(entireProcessTree: true);
            }
            throw;
        }

        await WriteLineLockedAsync(logWriter, $"=== Zakończono z kodem wyjścia: {process.ExitCode} ===");
        return process.ExitCode;
    }

    private static List<string> SelectDeduplicatedModuleJars(IEnumerable<string> jars)
    {
        var selected = new List<string>();
        var usedPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string prefix in ModuleJarPrefixes)
        {
            if (!usedPrefixes.Add(prefix))
                continue;

            string? chosen = jars
                .Where(jar => Path.GetFileName(jar).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(jar => IsStableRelease(Path.GetFileName(jar)))
                .ThenByDescending(jar => ExtractVersionScore(Path.GetFileName(jar), prefix))
                .ThenByDescending(jar => File.GetLastWriteTimeUtc(jar))
                .FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(chosen) && !selected.Contains(chosen, StringComparer.OrdinalIgnoreCase))
            {
                selected.Add(chosen);
            }
        }

        return selected;
    }

    private static bool IsStableRelease(string fileName)
    {
        string lower = fileName.ToLowerInvariant();
        return !lower.Contains("-alpha") &&
               !lower.Contains("-beta") &&
               !lower.Contains("-rc") &&
               !lower.Contains("-snapshot");
    }

    private static Version ExtractVersionScore(string fileName, string prefix)
    {
        string rest = fileName.Length > prefix.Length ? fileName[prefix.Length..] : string.Empty;
        Match m = Regex.Match(rest, @"^\d+(?:\.\d+)*");
        if (m.Success && Version.TryParse(m.Value, out Version? v))
            return v;

        return new Version(0, 0);
    }

    private static string? ResolveVersionJsonPath(string gameDirectory, string versionId, string loaderType)
    {
        string versionsDir = Path.Combine(gameDirectory, "versions");
        if (!Directory.Exists(versionsDir))
            return null;

        string loaderLower = (loaderType ?? string.Empty).Trim().ToLowerInvariant();
        string verLower = versionId.Trim().ToLowerInvariant();

        bool wantsVanilla = string.IsNullOrWhiteSpace(loaderLower) || loaderLower == "vanilla";
        string directPath = Path.Combine(versionsDir, versionId, $"{versionId}.json");

        if (wantsVanilla)
        {
            if (File.Exists(directPath))
                return directPath;

            return null;
        }

        bool wantsNeoForge = loaderLower.Contains("neoforge", StringComparison.Ordinal) ||
                             loaderLower.Contains("neo", StringComparison.Ordinal);
        bool wantsForge = !wantsNeoForge && loaderLower.Contains("forge", StringComparison.Ordinal);
        bool wantsFabric = loaderLower.Contains("fabric", StringComparison.Ordinal);

        var neoForgeCandidates = new List<string>();
        var forgeCandidates = new List<string>();
        var fabricCandidates = new List<string>();
        var otherCandidates = new List<string>();

        foreach (string dir in Directory.GetDirectories(versionsDir))
        {
            string dirName = Path.GetFileName(dir);
            string jsonCandidate = Path.Combine(dir, $"{dirName}.json");
            if (!File.Exists(jsonCandidate))
                continue;

            string nameLower = dirName.ToLowerInvariant();
            bool matchesVersion = nameLower.Contains(verLower, StringComparison.Ordinal);
            if (!matchesVersion)
                continue;

            bool isNeoForgeDir = nameLower.Contains("neoforge", StringComparison.Ordinal);
            bool isForgeDir = !isNeoForgeDir && nameLower.Contains("forge", StringComparison.Ordinal);
            bool isFabricDir = nameLower.Contains("fabric", StringComparison.Ordinal);

            if (isNeoForgeDir)
                neoForgeCandidates.Add(jsonCandidate);
            else if (isForgeDir)
                forgeCandidates.Add(jsonCandidate);
            else if (isFabricDir)
                fabricCandidates.Add(jsonCandidate);
            else
                otherCandidates.Add(jsonCandidate);
        }

        if (wantsNeoForge && neoForgeCandidates.Count > 0)
            return neoForgeCandidates[0];

        if (wantsForge && forgeCandidates.Count > 0)
            return forgeCandidates[0];

        if (wantsFabric && fabricCandidates.Count > 0)
            return fabricCandidates[0];

        if (File.Exists(directPath))
            return directPath;

        return neoForgeCandidates.FirstOrDefault()
               ?? forgeCandidates.FirstOrDefault()
               ?? fabricCandidates.FirstOrDefault()
               ?? otherCandidates.FirstOrDefault();
    }

    private static (string? MainClass, string? AssetIndex) CollectFromVersionJson(
        string gameDirectory,
        string jsonPath,
        HashSet<string> classpath,
        HashSet<string> visited)
    {
        if (!visited.Add(jsonPath) || !File.Exists(jsonPath))
            return (null, null);

        string? currentMainClass = null;
        string? currentAssetIndex = null;

        try
        {
            using FileStream fs = File.OpenRead(jsonPath);
            using JsonDocument doc = JsonDocument.Parse(fs);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("mainClass", out JsonElement mcEl) && mcEl.ValueKind == JsonValueKind.String)
            {
                currentMainClass = mcEl.GetString();
            }

            if (root.TryGetProperty("assetIndex", out JsonElement aiEl) &&
                aiEl.TryGetProperty("id", out JsonElement aiIdEl) &&
                aiIdEl.ValueKind == JsonValueKind.String)
            {
                currentAssetIndex = aiIdEl.GetString();
            }

            if (root.TryGetProperty("libraries", out JsonElement libsEl) && libsEl.ValueKind == JsonValueKind.Array)
            {
                string librariesRoot = Path.Combine(gameDirectory, "libraries");
                foreach (JsonElement lib in libsEl.EnumerateArray())
                {
                    if (lib.TryGetProperty("downloads", out JsonElement dlEl) &&
                        dlEl.TryGetProperty("artifact", out JsonElement artEl) &&
                        artEl.TryGetProperty("path", out JsonElement pathEl) &&
                        pathEl.ValueKind == JsonValueKind.String)
                    {
                        string? relPath = pathEl.GetString();
                        if (!string.IsNullOrWhiteSpace(relPath))
                        {
                            string fullLibPath = Path.Combine(librariesRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
                            if (File.Exists(fullLibPath))
                                classpath.Add(fullLibPath);
                        }
                    }
                    else if (lib.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String)
                    {
                        string? coords = nameEl.GetString();
                        string? mavenJar = TryResolveMavenCoordinateToPath(librariesRoot, coords);
                        if (!string.IsNullOrWhiteSpace(mavenJar) && File.Exists(mavenJar))
                            classpath.Add(mavenJar);
                    }
                }
            }

            if (root.TryGetProperty("inheritsFrom", out JsonElement parentEl) && parentEl.ValueKind == JsonValueKind.String)
            {
                string? parentId = parentEl.GetString();
                if (!string.IsNullOrWhiteSpace(parentId))
                {
                    string parentJson = Path.Combine(gameDirectory, "versions", parentId, $"{parentId}.json");
                    (string? parentMainClass, string? parentAssetIndex) = CollectFromVersionJson(
                        gameDirectory,
                        parentJson,
                        classpath,
                        visited);
                    currentMainClass ??= parentMainClass;
                    currentAssetIndex ??= parentAssetIndex;
                }
            }
        }
        catch
        {
        }

        string versionFolder = Path.GetDirectoryName(jsonPath) ?? string.Empty;
        string folderName = Path.GetFileName(versionFolder);
        string versionJar = Path.Combine(versionFolder, $"{folderName}.jar");
        if (File.Exists(versionJar))
            classpath.Add(versionJar);

        return (currentMainClass, currentAssetIndex);
    }

    private static string? TryResolveMavenCoordinateToPath(string librariesRoot, string? coordinate)
    {
        if (string.IsNullOrWhiteSpace(coordinate))
            return null;

        string[] parts = coordinate.Split(':');
        if (parts.Length < 3)
            return null;

        string groupPath = parts[0].Replace('.', Path.DirectorySeparatorChar);
        string artifact = parts[1];
        string version = parts[2];
        string classifier = parts.Length >= 4 ? $"-{parts[3]}" : string.Empty;
        string fileName = $"{artifact}-{version}{classifier}.jar";

        return Path.Combine(librariesRoot, groupPath, artifact, version, fileName);
    }

    public async Task RunThrottledDownloadAsync(
        Func<CancellationToken, Task> downloadAction,
        CancellationToken cancellationToken = default)
    {
        await _downloadGate.WaitAsync(cancellationToken);
        try
        {
            await downloadAction(cancellationToken);
        }
        finally
        {
            _downloadGate.Release();
        }
    }

    private async Task WriteLineLockedAsync(StreamWriter writer, string line)
    {
        await _logFileLock.WaitAsync();
        try
        {
            await writer.WriteLineAsync(line);
        }
        catch
        {
        }
        finally
        {
            _logFileLock.Release();
        }
    }

    private async Task WriteLineSafeAsync(StreamWriter writer, string line)
    {
        await WriteLineLockedAsync(writer, line);
    }
}
