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
        "modlauncher-",
        "mergetool-",
        "jarjar-",
        "fmlloader-",
        "fmlcore-",
        "javafmllanguage-",
        "mclanguage-",
        "accessors-",
        "unsafe-",
        "asm-tree-",
        "asm-commons-",
        "asm-util-",
        "asm-analysis-",
        "asm-",
        "jopt-simple-",
        "log4j-core-",
        "log4j-api-",
        "slf4j-api-"
    ];

    public async Task<int> RunAsync(
        LaunchRequest request,
        IProgress<string> logOutput,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(logOutput);

        LauncherConfig.ValidateJavaExecutable(request.JavaExePath);

        string gameDirectory = NormalizePathSafe(request.GameDirectory);
        Directory.CreateDirectory(gameDirectory);
        string logsDir = Path.Combine(gameDirectory, "logs");
        Directory.CreateDirectory(logsDir);

        string sessionLogPath = Path.Combine(
            logsDir,
            $"stone_launch_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log");

        int safeMaxRam = Math.Clamp(request.RamMb, 1024, 12288);
        int minRam = Math.Min(safeMaxRam, 1024);

        string? versionJsonPath = ResolveVersionJsonPath(
            gameDirectory,
            request.VersionId,
            request.LoaderType);

        string effectiveVersionId = versionJsonPath is not null
            ? (Path.GetFileName(Path.GetDirectoryName(versionJsonPath)) ?? request.VersionId)
            : request.VersionId;

        var collectedClasspath = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var jsonJvmArgs = new List<string>();
        var jsonGameArgs = new List<string>();
        string mainClass = "net.minecraft.client.main.Main";
        string assetIndex = "17";

        if (versionJsonPath is not null)
        {
            (string? resolvedMainClass, string? resolvedAssetIndex) = CollectFromVersionJson(
                gameDirectory,
                versionJsonPath,
                collectedClasspath,
                jsonJvmArgs,
                jsonGameArgs,
                visited: new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(resolvedMainClass))
                mainClass = resolvedMainClass.Trim();

            if (!string.IsNullOrWhiteSpace(resolvedAssetIndex))
                assetIndex = resolvedAssetIndex.Trim();
        }

        var cpEntries = new List<string>(collectedClasspath);

        string librariesDir = Path.Combine(gameDirectory, "libraries");
        bool usedFallbackAllLibraries = false;
        if (cpEntries.Count == 0 && Directory.Exists(librariesDir))
        {
            usedFallbackAllLibraries = true;
            foreach (string jar in Directory.EnumerateFiles(librariesDir, "*.jar", SearchOption.AllDirectories))
            {
                AddNormalizedJar(cpEntries, jar);
            }
        }

        string clientJarCandidate = Path.Combine(
            gameDirectory,
            "versions",
            effectiveVersionId,
            $"{effectiveVersionId}.jar");
        if (File.Exists(clientJarCandidate))
        {
            AddNormalizedJar(cpEntries, clientJarCandidate);
        }

        bool isModdedBootstrap = mainClass.Contains("bootstraplauncher", StringComparison.OrdinalIgnoreCase) ||
                                 !(string.IsNullOrWhiteSpace(request.LoaderType) ||
                                   request.LoaderType.Equals("vanilla", StringComparison.OrdinalIgnoreCase));

        bool isForge = effectiveVersionId.Contains("forge", StringComparison.OrdinalIgnoreCase) ||
                       (request.LoaderType?.Contains("forge", StringComparison.OrdinalIgnoreCase) ?? false);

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

                AddNormalizedJar(candidateModuleJars, jar);
            }
        }

        var moduleJars = SelectDeduplicatedModuleJars(candidateModuleJars)
            .Select(NormalizePathSafe)
            .Where(j => !string.IsNullOrWhiteSpace(j) && File.Exists(j) && new FileInfo(j).Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Wymuś obecność fmlloader-*.jar oraz deduplikowanych asm-*.jar na ścieżce modułów (-p) dla profili modowanych
        if (isModdedBootstrap && Directory.Exists(librariesDir))
        {
            foreach (string fmlJar in Directory.EnumerateFiles(librariesDir, "fmlloader-*.jar", SearchOption.AllDirectories))
            {
                string normJar = NormalizePathSafe(fmlJar);
                if (!string.IsNullOrWhiteSpace(normJar) &&
                    File.Exists(normJar) &&
                    new FileInfo(normJar).Length > 0 &&
                    !moduleJars.Contains(normJar, StringComparer.OrdinalIgnoreCase))
                {
                    moduleJars.Add(normJar);
                }
            }

            string[] asmPrefixes = ["asm-tree-", "asm-commons-", "asm-util-", "asm-analysis-", "asm-"];
            var allAsmCandidates = Directory.EnumerateFiles(librariesDir, "asm-*.jar", SearchOption.AllDirectories)
                .Concat(cpEntries.Where(j => Path.GetFileName(j).StartsWith("asm-", StringComparison.OrdinalIgnoreCase)))
                .Select(NormalizePathSafe)
                .Where(j => !string.IsNullOrWhiteSpace(j) && File.Exists(j) && new FileInfo(j).Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (string prefix in asmPrefixes)
            {
                string? bestAsm = allAsmCandidates
                    .Where(jar => Path.GetFileName(jar).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(jar => IsStableRelease(Path.GetFileName(jar)))
                    .ThenByDescending(jar => ExtractVersionScore(Path.GetFileName(jar), prefix))
                    .ThenByDescending(jar => File.GetLastWriteTimeUtc(jar))
                    .FirstOrDefault();

                if (!string.IsNullOrWhiteSpace(bestAsm) &&
                    !moduleJars.Contains(bestAsm, StringComparer.OrdinalIgnoreCase))
                {
                    moduleJars.Add(bestAsm);
                }
            }
        }

        var moduleJarSet = new HashSet<string>(moduleJars, StringComparer.OrdinalIgnoreCase);

        // DLA VANILLI: nie usuwaj niczego z classpathu (-cp)!
        var filteredCpEntries = SelectDeduplicatedClasspathJars(
                isModdedBootstrap
                    ? cpEntries.Where(jar => !moduleJarSet.Contains(NormalizePathSafe(jar)))
                    : cpEntries)
            .Select(NormalizePathSafe)
            .Where(j => !string.IsNullOrWhiteSpace(j) && File.Exists(j) && new FileInfo(j).Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        string classpathValue = string.Join(Path.PathSeparator.ToString(), filteredCpEntries);
        string modulePathValue = string.Join(Path.PathSeparator.ToString(), moduleJars);
        string nativesDir = Path.Combine(gameDirectory, "natives");
        string assetsDir = Path.Combine(gameDirectory, "assets");

        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["${auth_player_name}"] = request.Username,
            ["${version_name}"] = effectiveVersionId,
            ["${game_directory}"] = gameDirectory,
            ["${assets_root}"] = assetsDir,
            ["${game_assets}"] = assetsDir,
            ["${assets_index_name}"] = assetIndex,
            ["${auth_uuid}"] = "00000000000000000000000000000000",
            ["${auth_access_token}"] = "0",
            ["${user_type}"] = "legacy",
            ["${version_type}"] = "release",
            ["${user_properties}"] = "{}",
            ["${library_directory}"] = librariesDir,
            ["${classpath_separator}"] = Path.PathSeparator.ToString(),
            ["${natives_directory}"] = nativesDir,
            ["${resolution_width}"] = "854",
            ["${resolution_height}"] = "480",
            ["${launcher_name}"] = "StoneLauncher",
            ["${launcher_version}"] = "1.0",
            ["${clientid}"] = "0",
            ["${auth_xuid}"] = "0",
            ["${quickPlayPath}"] = string.Empty,
            ["${quickPlaySingleplayer}"] = string.Empty,
            ["${quickPlayMultiplayer}"] = string.Empty,
            ["${quickPlayRealms}"] = string.Empty
        };

        var jvmArgTokens = new List<string>
        {
            $"-Xms{minRam}M",
            $"-Xmx{safeMaxRam}M",
            $"-Djava.library.path={nativesDir}"
        };

        if (isModdedBootstrap)
        {
            if (moduleJars.Count > 0)
            {
                jvmArgTokens.Add("-p");
                jvmArgTokens.Add(modulePathValue);
                jvmArgTokens.Add("--add-modules");
                jvmArgTokens.Add("cpw.mods.bootstraplauncher,cpw.mods.securejarhandler,cpw.mods.modlauncher");
            }

            string[] jvmModuleArgs =
            [
                "--add-opens", "java.base/java.lang.invoke=ALL-UNNAMED",
                "--add-opens", "java.base/java.lang.invoke=cpw.mods.securejarhandler",
                "--add-opens", "java.base/java.lang.invoke=cpw.mods.modlauncher",
                "--add-opens", "java.base/java.lang=ALL-UNNAMED",
                "--add-opens", "java.base/java.lang=cpw.mods.securejarhandler",
                "--add-opens", "java.base/java.lang=cpw.mods.modlauncher",
                "--add-opens", "java.base/java.lang.reflect=ALL-UNNAMED",
                "--add-opens", "java.base/java.lang.reflect=cpw.mods.modlauncher",
                "--add-opens", "java.base/java.nio.file=ALL-UNNAMED",
                "--add-opens", "java.base/java.nio.file=cpw.mods.securejarhandler",
                "--add-opens", "java.base/java.util=ALL-UNNAMED",
                "--add-opens", "java.base/java.util=cpw.mods.modlauncher",
                "--add-exports", "jdk.naming.dns/com.sun.jndi.dns=ALL-UNNAMED",
                "--add-exports", "java.net.http/jdk.internal.net.http=ALL-UNNAMED"
            ];

            for (int i = 0; i + 1 < jvmModuleArgs.Length; i += 2)
            {
                AddFlagValuePairIfMissing(jvmArgTokens, jvmModuleArgs[i], jvmModuleArgs[i + 1]);
            }
        }

        var expandedJsonJvmTokens = new List<string>();
        foreach (string rawJvmArg in jsonJvmArgs)
        {
            string expanded = ExpandTokens(rawJvmArg, tokens).Trim();
            if (string.IsNullOrWhiteSpace(expanded)) continue;
            expandedJsonJvmTokens.AddRange(SplitArgumentRespectingQuotes(expanded));
        }

        for (int i = 0; i < expandedJsonJvmTokens.Count; i++)
        {
            string current = expandedJsonJvmTokens[i].Trim();
            if (string.IsNullOrWhiteSpace(current)) continue;
            if (current.Equals("ALL-MODULE-PATH", StringComparison.OrdinalIgnoreCase)) continue;
            if (!OperatingSystem.IsMacOS() &&
                current.Equals("-XstartOnFirstThread", StringComparison.OrdinalIgnoreCase)) continue;
            if (current.Equals("-cp", StringComparison.OrdinalIgnoreCase) ||
                current.Equals("-classpath", StringComparison.OrdinalIgnoreCase) ||
                current.Equals("--class-path", StringComparison.OrdinalIgnoreCase) ||
                current.Contains("${classpath}", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < expandedJsonJvmTokens.Count &&
                    !expandedJsonJvmTokens[i + 1].StartsWith('-'))
                {
                    i++;
                }
                continue;
            }
            if (current.StartsWith("-Djava.library.path", StringComparison.OrdinalIgnoreCase)) continue;
            if (current.StartsWith("-DignoreList", StringComparison.OrdinalIgnoreCase) ||
                current.StartsWith("-DlegacyClassPath", StringComparison.OrdinalIgnoreCase)) continue;
            if (current.StartsWith("-Xmx", StringComparison.OrdinalIgnoreCase) ||
                current.StartsWith("-Xms", StringComparison.OrdinalIgnoreCase)) continue;

            if (current.Equals("-p", StringComparison.OrdinalIgnoreCase) ||
                current.Equals("--module-path", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < expandedJsonJvmTokens.Count &&
                    !expandedJsonJvmTokens[i + 1].StartsWith('-'))
                {
                    i++;
                }
                continue;
            }
            if (current.StartsWith("-p=", StringComparison.OrdinalIgnoreCase) ||
                current.StartsWith("--module-path=", StringComparison.OrdinalIgnoreCase)) continue;

            if (current.Equals("--add-modules", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < expandedJsonJvmTokens.Count)
                {
                    string nextVal = expandedJsonJvmTokens[i + 1].Trim();
                    i++;
                    if (nextVal.Equals("ALL-MODULE-PATH", StringComparison.OrdinalIgnoreCase))
                        continue;

                    AddFlagValuePairIfMissing(jvmArgTokens, current, nextVal);
                }
                continue;
            }

            if (current.Equals("--add-opens", StringComparison.OrdinalIgnoreCase) ||
                current.Equals("--add-exports", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < expandedJsonJvmTokens.Count)
                {
                    AddFlagValuePairIfMissing(jvmArgTokens, current, expandedJsonJvmTokens[i + 1].Trim());
                    i++;
                }
                continue;
            }

            if (!jvmArgTokens.Contains(current, StringComparer.Ordinal))
            {
                jvmArgTokens.Add(current);
            }
        }

        var argsBuilder = new StringBuilder();
        foreach (string tok in jvmArgTokens)
        {
            argsBuilder.Append(FormatCommandLineToken(tok)).Append(' ');
        }

        if (!string.IsNullOrWhiteSpace(classpathValue))
        {
            argsBuilder.Append("-cp ").Append(FormatCommandLineToken(classpathValue)).Append(' ');
        }

        argsBuilder.Append(mainClass).Append(' ');

        var extraArgs = request.GameAndJvmArguments ?? Array.Empty<string>();
        var rawCombinedGameArgs = new List<string>();

        foreach (string rawGameArg in jsonGameArgs)
        {
            rawCombinedGameArgs.Add(ExpandTokens(rawGameArg, tokens).Trim());
        }

        foreach (string arg in extraArgs)
        {
            if (arg.Equals(request.Username, StringComparison.Ordinal) ||
                arg.Equals(request.GameDirectory, StringComparison.Ordinal) ||
                arg.Equals(gameDirectory, StringComparison.OrdinalIgnoreCase))
                continue;

            string expanded = ExpandTokens(arg, tokens).Trim();
            if (!rawCombinedGameArgs.Contains(expanded, StringComparer.Ordinal))
                rawCombinedGameArgs.Add(expanded);
        }

        var combinedGameArgs = new List<string>();
        for (int i = 0; i < rawCombinedGameArgs.Count; i++)
        {
            string current = rawCombinedGameArgs[i];
            if (current.StartsWith("--quickPlay", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < rawCombinedGameArgs.Count &&
                string.IsNullOrWhiteSpace(rawCombinedGameArgs[i + 1]))
            {
                i++;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(current))
            {
                combinedGameArgs.Add(current);
            }
        }

        bool hasUsername = combinedGameArgs.Any(a => a.Equals("--username", StringComparison.OrdinalIgnoreCase));
        bool hasVersion = combinedGameArgs.Any(a => a.Equals("--version", StringComparison.OrdinalIgnoreCase));
        bool hasGameDir = combinedGameArgs.Any(a => a.Equals("--gameDir", StringComparison.OrdinalIgnoreCase));
        bool hasAssetsDir = combinedGameArgs.Any(a => a.Equals("--assetsDir", StringComparison.OrdinalIgnoreCase));
        bool hasAssetIndex = combinedGameArgs.Any(a => a.Equals("--assetIndex", StringComparison.OrdinalIgnoreCase));
        bool hasAccessToken = combinedGameArgs.Any(a => a.Equals("--accessToken", StringComparison.OrdinalIgnoreCase));
        bool hasUserType = combinedGameArgs.Any(a => a.Equals("--userType", StringComparison.OrdinalIgnoreCase));

        if (!hasUsername) { combinedGameArgs.Add("--username"); combinedGameArgs.Add(request.Username); }
        if (!hasVersion) { combinedGameArgs.Add("--version"); combinedGameArgs.Add(effectiveVersionId); }
        if (!hasGameDir) { combinedGameArgs.Add("--gameDir"); combinedGameArgs.Add(gameDirectory); }
        if (!hasAssetsDir) { combinedGameArgs.Add("--assetsDir"); combinedGameArgs.Add(assetsDir); }
        if (!hasAssetIndex) { combinedGameArgs.Add("--assetIndex"); combinedGameArgs.Add(assetIndex); }
        if (!hasAccessToken) { combinedGameArgs.Add("--accessToken"); combinedGameArgs.Add("0"); }
        if (!hasUserType) { combinedGameArgs.Add("--userType"); combinedGameArgs.Add("legacy"); }

        bool hasLaunchTarget = combinedGameArgs.Any(a => a.Equals("--launchTarget", StringComparison.OrdinalIgnoreCase));
        bool hasMcVersion = combinedGameArgs.Any(a => a.Equals("--fml.mcVersion", StringComparison.OrdinalIgnoreCase));
        bool hasForgeVersion = combinedGameArgs.Any(a => a.Equals("--fml.forgeVersion", StringComparison.OrdinalIgnoreCase));
        bool hasForgeGroup = combinedGameArgs.Any(a => a.Equals("--fml.forgeGroup", StringComparison.OrdinalIgnoreCase));

        if (isForge)
        {
            if (!hasLaunchTarget)
            {
                combinedGameArgs.Add("--launchTarget");
                combinedGameArgs.Add("forgeclient");
            }

            if (!hasMcVersion)
            {
                Match mcMatch = Regex.Match(request.VersionId ?? string.Empty, @"\d+\.\d+(?:\.\d+)?");
                string mcVer = mcMatch.Success ? mcMatch.Value : "1.20.1";
                combinedGameArgs.Add("--fml.mcVersion");
                combinedGameArgs.Add(mcVer);
            }

            if (!hasForgeVersion)
            {
                Match forgeMatch = Regex.Match(effectiveVersionId, @"forge-(.+)$", RegexOptions.IgnoreCase);
                if (forgeMatch.Success)
                {
                    combinedGameArgs.Add("--fml.forgeVersion");
                    combinedGameArgs.Add(forgeMatch.Groups[1].Value);
                }
            }

            if (!hasForgeGroup)
            {
                combinedGameArgs.Add("--fml.forgeGroup");
                combinedGameArgs.Add("net.minecraftforge");
            }
        }

        if (!string.IsNullOrWhiteSpace(request.ServerAddress))
        {
            combinedGameArgs.Add("--server");
            combinedGameArgs.Add(request.ServerAddress.Trim());
        }

        foreach (string gArg in combinedGameArgs)
        {
            argsBuilder.Append(FormatCommandLineToken(gArg)).Append(' ');
        }

        var psi = new ProcessStartInfo
        {
            FileName = request.JavaExePath,
            Arguments = argsBuilder.ToString().Trim(),
            WorkingDirectory = gameDirectory,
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

        var allFmlJars = Directory.Exists(librariesDir)
            ? Directory.EnumerateFiles(librariesDir, "fmlloader-*.jar", SearchOption.AllDirectories)
                .Select(NormalizePathSafe)
                .ToList()
            : new List<string>();

        string fmlLoaderJar = moduleJars.FirstOrDefault(j =>
            Path.GetFileName(j).StartsWith("fmlloader-", StringComparison.OrdinalIgnoreCase)) ?? "BRAK";

        await WriteLineLockedAsync(
            logWriter,
            $"=== Stone Launcher | Wersja: {effectiveVersionId} ({request.LoaderType}) | MainClass: {mainClass} | AssetIndex: {assetIndex} | CP jars: {filteredCpEntries.Count} | Mod jars: {moduleJars.Count} | Nick: {request.Username} | RAM: {safeMaxRam} MB ===");
        await WriteLineLockedAsync(logWriter, $"[Debug] Launcher EXE: {Environment.ProcessPath ?? "NIEZNANY"}");
        await WriteLineLockedAsync(logWriter, $"[Debug] JSON: {versionJsonPath ?? "BRAK"}");
        await WriteLineLockedAsync(logWriter, $"[Debug] fmlloader wybrane: {fmlLoaderJar}");
        await WriteLineLockedAsync(logWriter, $"[Debug] fmlloader na dysku ({allFmlJars.Count}): {string.Join(" | ", allFmlJars)}");
        await WriteLineLockedAsync(logWriter, $"[Debug] Module jars ({moduleJars.Count}): {string.Join(" | ", moduleJars.Select(Path.GetFileName))}");
        await WriteLineLockedAsync(logWriter, $"[Debug] Module path (-p): {modulePathValue}");
        await WriteLineLockedAsync(logWriter, $"[Debug] Full args: {psi.Arguments}");

        logOutput.Report($"[Launcher] Profil: {effectiveVersionId} | MainClass: {mainClass} | CP: {filteredCpEntries.Count} | Mod jars: {moduleJars.Count} | fml: {Path.GetFileName(fmlLoaderJar)}");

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

    private static void AddFlagValuePairIfMissing(List<string> target, string flag, string value)
    {
        if (string.IsNullOrWhiteSpace(flag) || string.IsNullOrWhiteSpace(value))
            return;

        for (int i = 0; i + 1 < target.Count; i++)
        {
            if (string.Equals(target[i], flag, StringComparison.Ordinal) &&
                string.Equals(target[i + 1], value, StringComparison.Ordinal))
            {
                return;
            }
        }

        target.Add(flag);
        target.Add(value);
    }

    private static string FormatCommandLineToken(string token)
    {
        string cleaned = token.Trim().Trim('"');
        if (cleaned.Length == 0)
            return "\"\"";

        if (cleaned.Contains(' ') || cleaned.Contains(';'))
            return $"\"{cleaned}\"";

        return cleaned;
    }

    private static List<string> SplitArgumentRespectingQuotes(string input)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        foreach (char ch in input)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
            result.Add(current.ToString());

        return result;
    }

    private static void AddNormalizedJar(List<string> target, string jarPath)
    {
        string normalized = NormalizePathSafe(jarPath);
        if (!string.IsNullOrWhiteSpace(normalized) &&
            File.Exists(normalized) &&
            !target.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            target.Add(normalized);
        }
    }

    private static string NormalizePathSafe(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        string cleaned = path.Trim()
            .Replace("\r", string.Empty)
            .Replace("\n", string.Empty)
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        try
        {
            return Path.GetFullPath(cleaned);
        }
        catch
        {
            return cleaned;
        }
    }

    private static string ExpandTokens(string input, Dictionary<string, string> tokens)
    {
        string result = input;
        foreach (var kv in tokens)
        {
            result = result.Replace(kv.Key, kv.Value, StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }

    private static List<string> SelectDeduplicatedClasspathJars(IEnumerable<string> jars)
    {
        var byArtifactKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawJar in jars)
        {
            string jar = NormalizePathSafe(rawJar);
            if (!File.Exists(jar)) continue;
            string fileName = Path.GetFileName(jar);
            string artifactKey = ExtractArtifactBaseKey(fileName);

            if (!byArtifactKey.TryGetValue(artifactKey, out string? existing))
            {
                byArtifactKey[artifactKey] = jar;
                continue;
            }

            bool currentBetter =
                (IsStableRelease(fileName) && !IsStableRelease(Path.GetFileName(existing))) ||
                (ExtractVersionScore(fileName, artifactKey + "-") > ExtractVersionScore(Path.GetFileName(existing), artifactKey + "-"));

            if (currentBetter)
                byArtifactKey[artifactKey] = jar;
        }

        return byArtifactKey.Values.ToList();
    }

    private static string ExtractArtifactBaseKey(string fileName)
    {
        string withoutExt = Path.GetFileNameWithoutExtension(fileName);
        Match m = Regex.Match(withoutExt, @"^(.*?)-(\d+(?:\.\d+)+.*)$");
        return m.Success ? m.Groups[1].Value : withoutExt;
    }

    private static List<string> SelectDeduplicatedModuleJars(IEnumerable<string> jars)
    {
        var normalizedJars = jars
            .Select(NormalizePathSafe)
            .Where(j => !string.IsNullOrWhiteSpace(j) && File.Exists(j))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var selected = new List<string>();
        var usedPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string prefix in ModuleJarPrefixes)
        {
            if (!usedPrefixes.Add(prefix))
                continue;

            string? chosen = normalizedJars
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
            return File.Exists(directPath) ? NormalizePathSafe(directPath) : null;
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
            if (!nameLower.Contains(verLower, StringComparison.Ordinal))
                continue;

            bool isNeoForgeDir = nameLower.Contains("neoforge", StringComparison.Ordinal);
            bool isForgeDir = !isNeoForgeDir && nameLower.Contains("forge", StringComparison.Ordinal);
            bool isFabricDir = nameLower.Contains("fabric", StringComparison.Ordinal);

            if (isNeoForgeDir)
                neoForgeCandidates.Add(NormalizePathSafe(jsonCandidate));
            else if (isForgeDir)
                forgeCandidates.Add(NormalizePathSafe(jsonCandidate));
            else if (isFabricDir)
                fabricCandidates.Add(NormalizePathSafe(jsonCandidate));
            else
                otherCandidates.Add(NormalizePathSafe(jsonCandidate));
        }

        if (wantsNeoForge && neoForgeCandidates.Count > 0)
            return neoForgeCandidates[0];

        if (wantsForge && forgeCandidates.Count > 0)
            return forgeCandidates[0];

        if (wantsFabric && fabricCandidates.Count > 0)
            return fabricCandidates[0];

        if (File.Exists(directPath))
            return NormalizePathSafe(directPath);

        return neoForgeCandidates.FirstOrDefault()
               ?? forgeCandidates.FirstOrDefault()
               ?? fabricCandidates.FirstOrDefault()
               ?? otherCandidates.FirstOrDefault();
    }

    private static (string? MainClass, string? AssetIndex) CollectFromVersionJson(
        string gameDirectory,
        string jsonPath,
        HashSet<string> classpath,
        List<string> jvmArgs,
        List<string> gameArgs,
        HashSet<string> visited)
    {
        string normalizedJsonPath = NormalizePathSafe(jsonPath);
        if (!visited.Add(normalizedJsonPath) || !File.Exists(normalizedJsonPath))
            return (null, null);

        string? currentMainClass = null;
        string? currentAssetIndex = null;

        try
        {
            using FileStream fs = File.OpenRead(normalizedJsonPath);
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
                            string fullLibPath = NormalizePathSafe(
                                Path.Combine(librariesRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));
                            if (File.Exists(fullLibPath))
                                classpath.Add(fullLibPath);
                        }
                    }
                    else if (lib.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String)
                    {
                        string? coords = nameEl.GetString();
                        string? mavenJar = TryResolveMavenCoordinateToPath(librariesRoot, coords);
                        if (!string.IsNullOrWhiteSpace(mavenJar))
                        {
                            string normalizedMaven = NormalizePathSafe(mavenJar);
                            if (File.Exists(normalizedMaven))
                                classpath.Add(normalizedMaven);
                        }
                    }
                }
            }

            if (root.TryGetProperty("arguments", out JsonElement argsEl) && argsEl.ValueKind == JsonValueKind.Object)
            {
                if (argsEl.TryGetProperty("jvm", out JsonElement jvmEl) && jvmEl.ValueKind == JsonValueKind.Array)
                {
                    ExtractArgumentStrings(jvmEl, jvmArgs);
                }

                if (argsEl.TryGetProperty("game", out JsonElement gameEl) && gameEl.ValueKind == JsonValueKind.Array)
                {
                    ExtractArgumentStrings(gameEl, gameArgs);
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
                        jvmArgs,
                        gameArgs,
                        visited);
                    currentMainClass ??= parentMainClass;
                    currentAssetIndex ??= parentAssetIndex;
                }
            }
        }
        catch
        {
        }

        string versionFolder = Path.GetDirectoryName(normalizedJsonPath) ?? string.Empty;
        string folderName = Path.GetFileName(versionFolder);
        string versionJar = NormalizePathSafe(Path.Combine(versionFolder, $"{folderName}.jar"));
        if (File.Exists(versionJar))
            classpath.Add(versionJar);

        return (currentMainClass, currentAssetIndex);
    }

    private static void ExtractArgumentStrings(JsonElement arrayEl, List<string> targetList)
    {
        foreach (JsonElement item in arrayEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? s = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(s))
                    targetList.Add(s);
            }
            else if (item.ValueKind == JsonValueKind.Object &&
                     item.TryGetProperty("value", out JsonElement valEl))
            {
                if (item.TryGetProperty("rules", out JsonElement rulesEl) &&
                    rulesEl.ValueKind == JsonValueKind.Array &&
                    !IsRuleAllowedOnCurrentOs(rulesEl))
                {
                    continue;
                }

                if (valEl.ValueKind == JsonValueKind.String)
                {
                    string? s = valEl.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(s))
                        targetList.Add(s);
                }
                else if (valEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement sub in valEl.EnumerateArray())
                    {
                        if (sub.ValueKind == JsonValueKind.String)
                        {
                            string? s = sub.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(s))
                                targetList.Add(s);
                        }
                    }
                }
            }
        }
    }

    private static bool IsRuleAllowedOnCurrentOs(JsonElement rulesEl)
    {
        bool allowed = false;

        foreach (JsonElement rule in rulesEl.EnumerateArray())
        {
            if (rule.ValueKind != JsonValueKind.Object)
                continue;

            string action = rule.TryGetProperty("action", out JsonElement actEl) && actEl.ValueKind == JsonValueKind.String
                ? (actEl.GetString() ?? "allow")
                : "allow";

            bool osMatches = true;
            if (rule.TryGetProperty("os", out JsonElement osEl) && osEl.ValueKind == JsonValueKind.Object)
            {
                if (osEl.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String)
                {
                    string targetOs = (nameEl.GetString() ?? string.Empty).ToLowerInvariant();
                    osMatches = targetOs switch
                    {
                        "windows" => OperatingSystem.IsWindows(),
                        "osx" or "macos" => OperatingSystem.IsMacOS(),
                        "linux" => OperatingSystem.IsLinux(),
                        _ => false
                    };
                }
            }

            if (osMatches)
            {
                allowed = string.Equals(action, "allow", StringComparison.OrdinalIgnoreCase);
            }
        }

        return allowed;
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
