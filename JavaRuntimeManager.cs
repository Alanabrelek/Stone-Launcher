using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace StoneLauncher.Core;

public sealed class JavaRuntimeManager
{
    private readonly HttpClient _httpClient;

    public JavaRuntimeManager(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<string> EnsureJavaForGameVersionAsync(
        string gameDirectory,
        string gameVersion,
        string? configuredJavaPath,
        IProgress<string> progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(progress);

        int requiredMajor = ResolveRequiredJavaMajor(gameVersion);
        string runtimeRoot = Path.Combine(gameDirectory, "runtime", $"temurin-{requiredMajor}-x64");

        string? existingJavaw = FindJavawInFolder(runtimeRoot);
        if (!string.IsNullOrWhiteSpace(existingJavaw))
        {
            progress.Report($"[Java] Używam Java {requiredMajor}: {existingJavaw}");
            return existingJavaw;
        }

        progress.Report($"[Java] Brak Java {requiredMajor}. Pobieranie...");

        string downloadUrl =
            $"https://api.adoptium.net/v3/binary/latest/{requiredMajor}/ga/windows/x64/jre/hotspot/normal/eclipse?project=jdk";

        string tempZip = Path.Combine(Path.GetTempPath(), $"stone_java_{requiredMajor}_{Guid.NewGuid():N}.zip");
        Directory.CreateDirectory(runtimeRoot);

        try
        {
            using HttpResponseMessage response = await _httpClient.GetAsync(
                downloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            await using (FileStream fs = File.Create(tempZip))
            {
                await response.Content.CopyToAsync(fs, cancellationToken);
            }

            progress.Report($"[Java] Wypakowywanie Java {requiredMajor}...");
            ZipFile.ExtractToDirectory(tempZip, runtimeRoot, overwriteFiles: true);
        }
        catch
        {
            if (Directory.Exists(runtimeRoot))
            {
                try { Directory.Delete(runtimeRoot, recursive: true); } catch { }
            }
            throw;
        }
        finally
        {
            if (File.Exists(tempZip))
            {
                try { File.Delete(tempZip); } catch { }
            }
        }

        string? unpackedJavaw = FindJavawInFolder(runtimeRoot);
        if (string.IsNullOrWhiteSpace(unpackedJavaw))
            throw new FileNotFoundException($"Nie udało się odnaleźć javaw.exe dla Java {requiredMajor}.");

        progress.Report($"[Java] Gotowe! Java {requiredMajor}: {unpackedJavaw}");
        return unpackedJavaw;
    }

    public static int ResolveRequiredJavaMajor(string? gameVersion)
    {
        if (string.IsNullOrWhiteSpace(gameVersion))
            return 21;

        Match match = Regex.Match(gameVersion, @"(\d+)\.(\d+)(?:\.(\d+))?");
        if (!match.Success)
            return 21;

        int major = int.Parse(match.Groups[1].Value);
        int minor = int.Parse(match.Groups[2].Value);
        int patch = match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0;

        if (major >= 26)
            return 25;

        if (major > 1 || (major == 1 && (minor > 21 || (minor == 21 && patch >= 0) || (minor == 20 && patch >= 5))))
            return 21;

        if (major == 1 && minor >= 17)
            return 17;

        return 8;
    }

    private static string? FindJavawInFolder(string folder)
    {
        if (!Directory.Exists(folder))
            return null;

        return Directory.EnumerateFiles(folder, "javaw.exe", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 5,
            IgnoreInaccessible = true
        }).FirstOrDefault();
    }
}
