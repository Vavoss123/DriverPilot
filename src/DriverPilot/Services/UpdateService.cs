using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DriverPilot.Core;

namespace DriverPilot.Services
{
    public record AppRelease(Version Version, string Tag, string Notes, string PageUrl,
                             string AssetName, string? AssetUrl, long AssetSize, string? AssetDigest, string? ChecksumsUrl);

    /// <summary>
    /// Keeps DriverPilot itself up to date from the GitHub releases page.
    /// Checks the latest release, downloads the exe for this kind of PC, checks it against the
    /// release's SHA-256 checksums, swaps it in next to the running copy and restarts.
    /// </summary>
    public static class UpdateService
    {
        public const string Repo = "Vavoss123/DriverPilot";
        public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
        private const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";

        public static Version Current { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version) ?? new Version(0, 0, 0);

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // each call sets its own limit
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"DriverPilot/{Current}");
            return http;
        }

        // ---------- checking ----------

        /// <summary>The latest published release, or null if there isn't one yet.</summary>
        public static async Task<AppRelease?> GetLatestAsync(CancellationToken ct = default)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));

            using var request = new HttpRequestMessage(HttpMethod.Get, LatestApi);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Http.SendAsync(request, timeout.Token);

            if (response.StatusCode == HttpStatusCode.NotFound) return null; // nothing released yet
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new InvalidOperationException("GitHub is limiting requests right now. Try again in an hour.");
            response.EnsureSuccessStatusCode();

            return ParseRelease(await response.Content.ReadAsStringAsync(timeout.Token), RuntimeInformation.ProcessArchitecture);
        }

        public static bool IsNewer(AppRelease release) => release.Version > Current;

        /// <summary>Which download in a release is the right one for this PC.</summary>
        internal static string AssetNameFor(Architecture arch) => arch switch
        {
            Architecture.Arm64 => "DriverPilot-arm64.exe",
            Architecture.X86 => "DriverPilot-x86.exe",
            _ => "DriverPilot.exe",
        };

        internal static Version? ParseVersion(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            var text = tag.Trim().TrimStart('v', 'V');
            int dash = text.IndexOfAny(new[] { '-', '+' });
            if (dash >= 0) text = text[..dash];
            return Version.TryParse(text, out var v) ? Normalize(v) : null;
        }

        private static Version? Normalize(Version? v) => v == null ? null : new Version(v.Major, v.Minor, Math.Max(0, v.Build));

        internal static AppRelease? ParseRelease(string json, Architecture arch)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (Bool(root, "draft") || Bool(root, "prerelease")) return null;

            string tag = Str(root, "tag_name") ?? "";
            var version = ParseVersion(tag);
            if (version == null) return null;

            string wanted = AssetNameFor(arch);
            string? assetUrl = null, digest = null, checksums = null;
            long size = 0;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = Str(a, "name");
                    if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        assetUrl = Str(a, "browser_download_url");
                        size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
                        var d = Str(a, "digest"); // "sha256:…" on newer GitHub releases
                        if (d != null && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) digest = d[7..].ToLowerInvariant();
                    }
                    else if (string.Equals(name, "checksums.txt", StringComparison.OrdinalIgnoreCase))
                        checksums = Str(a, "browser_download_url");
                }
            }

            return new AppRelease(version, tag, Str(root, "body") ?? "", Str(root, "html_url") ?? ReleasesPage,
                                  wanted, assetUrl, size, digest, checksums);
        }

        /// <summary>Turns release notes (Markdown) into a few lines of plain text for a dialog.</summary>
        internal static string SummarizeNotes(string markdown, int maxLength = 700)
        {
            var lines = markdown.Replace("\r", "").Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .Select(l => l.TrimStart('#').Trim().Replace("**", "").Replace("`", ""))
                .Select(l => l.StartsWith("- ") || l.StartsWith("* ") ? "•  " + l[2..] : l);
            var text = string.Join("\n", lines);
            if (text.Length <= maxLength) return text;
            int cut = text.LastIndexOf('\n', maxLength - 1); // end on a whole line where possible
            return text[..(cut > 0 ? cut : maxLength)] + "\n…";
        }

        /// <summary>Reads "hash  filename" lines (the sha256sum format).</summary>
        internal static Dictionary<string, string> ParseChecksums(string text)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in text.Split('\n'))
            {
                var parts = line.Trim().Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && parts[0].Length == 64)
                    result[parts[1].Trim().TrimStart('*')] = parts[0].ToLowerInvariant();
            }
            return result;
        }

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static bool Bool(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

        // ---------- installing ----------

        /// <summary>
        /// Self-updating only makes sense for the single-file exe people download.
        /// A developer build (dotnet run) has DriverPilot.dll next to it and is left alone.
        /// </summary>
        public static bool CanUpdateInPlace
        {
            get
            {
                var exe = Environment.ProcessPath;
                return exe != null && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                       && !File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "DriverPilot.dll"));
            }
        }

        /// <summary>Downloads the new exe next to the running one and checks it. Returns the downloaded file.</summary>
        public static async Task<string> DownloadAsync(AppRelease release, IProgress<double>? progress, CancellationToken ct = default)
        {
            if (release.AssetUrl == null) throw new InvalidOperationException($"This release doesn't include {release.AssetName}.");

            string expected = release.AssetDigest ?? await ExpectedHashAsync(release, ct)
                ?? throw new InvalidOperationException("This release has no checksums, so the download can't be checked.");

            var exe = Environment.ProcessPath!;
            var target = exe + ".download";

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            try
            {
                using (var response = await Http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token))
                {
                    response.EnsureSuccessStatusCode();
                    long total = response.Content.Headers.ContentLength ?? release.AssetSize;
                    await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                    await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                    var buffer = new byte[81920];
                    long done = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, timeout.Token)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
                        done += read;
                        if (total > 0) progress?.Report(Math.Min(100, done * 100.0 / total));
                    }
                }

                if (release.AssetSize > 0 && new FileInfo(target).Length != release.AssetSize)
                    throw new InvalidOperationException("The download was incomplete. Please try again.");
                if (!string.Equals(await Sha256Async(target, timeout.Token), expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The download didn't match the release's checksum, so it wasn't used. Please try again.");
                return target;
            }
            catch
            {
                TryDelete(target);
                throw;
            }
        }

        private static async Task<string?> ExpectedHashAsync(AppRelease release, CancellationToken ct)
        {
            if (release.ChecksumsUrl == null) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var text = await Http.GetStringAsync(release.ChecksumsUrl, timeout.Token);
            return ParseChecksums(text).TryGetValue(release.AssetName, out var hash) ? hash : null;
        }

        internal static async Task<string> Sha256Async(string file, CancellationToken ct = default)
        {
            await using var stream = File.OpenRead(file);
            return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
        }

        /// <summary>
        /// Puts the downloaded exe in place of the running one. Windows lets a running exe be renamed
        /// (not overwritten), so the current one is moved aside to "*.old" and removed on the next start.
        /// </summary>
        internal static void Swap(string currentExe, string downloaded)
        {
            string old = currentExe + ".old";
            if (File.Exists(old))
            {
                try { File.Delete(old); }
                catch { old = $"{currentExe}.{DateTime.Now.Ticks}.old"; } // an older copy is still running
            }

            File.Move(currentExe, old);
            try { File.Move(downloaded, currentExe); }
            catch
            {
                File.Move(old, currentExe); // put things back the way they were
                throw;
            }
        }

        /// <summary>Swaps in the new exe and starts it. The caller then closes this copy.</summary>
        public static void InstallAndRestart(string downloaded)
        {
            var exe = Environment.ProcessPath!;
            Swap(exe, downloaded);

            var args = "--updated --page settings";
            if (UserContext.TargetSid != null) args += " --as-user " + UserContext.TargetSid;
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! });
        }

        /// <summary>Removes the previous version left behind by an update. Safe to call on every start.</summary>
        public static void CleanUpOldVersions()
        {
            var exe = Environment.ProcessPath;
            if (exe == null || !CanUpdateInPlace) return;
            var dir = Path.GetDirectoryName(exe)!;
            var name = Path.GetFileName(exe);
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, name + "*.old")) TryDelete(f);
                TryDelete(exe + ".download");
            }
            catch (Exception ex) { Log.Error("Removing the previous version", ex); }
        }

        private static void TryDelete(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { }
        }
    }
}
