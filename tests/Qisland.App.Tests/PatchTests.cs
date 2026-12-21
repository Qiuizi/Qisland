using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Qisland.App;
using Qisland.Core;

namespace Qisland.App.Tests;

// Only generated files below test DataDir; no shell execution or system changes.
internal static class PatchTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void ShelfLifecycle()
    {
        var shelf = new Shelf();
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2, 2, 96, 96,
            PixelFormats.Bgra32, null, new byte[16], 8)));
        using var stream = new MemoryStream();
        png.Save(stream);
        var fixture = stream.ToArray();
        var paths = new List<string>();
        for (int i = 0; i < 96; i++)
        {
            var path = Path.Combine(App.DataDir, $"shelf-{i}.png");
            paths.Add(path);
            File.WriteAllBytes(path, fixture);
            Check(ShellIcon.Get(path) is { IsFrozen: true }, "missing frozen thumbnail");
        }
        Check(ShellIcon.CachedCount <= 4 * Shelf.Max, "shelf retained > 4 pages of thumbnails");
        shelf.Add(paths);
        Check(shelf.Items.Count == Shelf.Max && shelf.Items[0] == paths[^1], "shelf order/capacity");
        var duplicate = new Shelf();
        duplicate.Add([paths[^1], paths[^1].ToUpperInvariant()]);
        Check(duplicate.Items.Count == Shelf.Max && duplicate.Items[1] == paths[^2], "same path displaced another item");
        for (int i = 0; i < 64; i++)
        {
            var regular = Path.Combine(App.DataDir, $"fixture-{i}.txt");
            File.WriteAllText(regular, "local fixture");
            Check(ShellIcon.Get(regular) is { IsFrozen: true }, "missing native icon");
        }
        Check(ShellIcon.CachedCount <= 4 * Shelf.Max, "native icons exceeded cache budget");
        File.WriteAllLines(Path.Combine(App.DataDir, "shelf.txt"), paths);
        Check(new Shelf().Items.Count == Shelf.Max, "oversized list on relaunch");
    }

    internal static void PruneWithoutReentry()
    {
        var shelf = new Shelf();
        var file = Path.Combine(App.DataDir, "removed.txt");
        File.WriteAllText(file, "fixture");
        shelf.Add([file]);
        File.Delete(file);
        int rebuilds = 0;
        shelf.Changed += () => rebuilds++;
        shelf.Prune();
        Check(!shelf.Items.Contains(file) && rebuilds == 0, "pruning during render re-entered render");
        shelf.Clear();
        Check(rebuilds == 1 && new Shelf().Items.Count == 0, "explicit changes should refresh and persist");
    }

    internal static void MissingApplication()
    {
        var dir = Directory.CreateDirectory(Path.Combine(App.DataDir, "candidate")).FullName;
        foreach (var file in new[] { "Qisland.exe", "Qisland.Core.dll", "Qisland.runtimeconfig.json", "Qisland.deps.json" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(dir, file));
        var rejected = false;
        try { UpdateScript.ValidateCandidate(dir, Updater.Current); }
        catch (InvalidDataException e) { rejected = e.Message.Contains("Qisland.dll"); }
        Check(rejected, "candidate missing Qisland.dll accepted");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Qisland.dll"), Path.Combine(dir, "Qisland.dll"));
        UpdateScript.ValidateCandidate(dir, Updater.Current);
    }

    internal static void RightPackage()
    {
        var pick = typeof(Updater).GetMethod("Pick", BindingFlags.NonPublic | BindingFlags.Static)!;
        bool Chosen(string name, bool full = false, bool setup = false)
        {
            var api = System.Text.Json.JsonSerializer.Serialize(new[] { new
            {
                tag_name = "v5.3.1", draft = false, prerelease = false, name = "Qisland 5.3.1",
                html_url = "https://github.com/Qiuizi/Qisland/releases/tag/v5.3.1",
                assets = new[] { new { name, size = 512, digest = "sha256:" + new string('a', 64),
                    browser_download_url = "https://github.com/Qiuizi/Qisland/releases/download/v5.3.1/" + name } }
            } });
            var item = pick.Invoke(null, [api, "5.3.0", false, full, setup, false, true, null]);
            return item?.GetType().GetProperty("PackageUrl")?.GetValue(item) != null;
        }
        Check(!Chosen("Source.zip") && !Chosen("Qisland-5.3.1-win-arm64.zip"), "unrelated ZIP chosen");
        Check(!Chosen("Qisland-5.2.3-win-x64.zip") && !Chosen("Other-full-x64.zip", true), "wrong product/version");
        Check(!Chosen("Other-Setup.exe", true, true), "wrong installer");
        Check(Chosen("Qisland-5.3.1-win-x64.zip") && Chosen("Qisland-5.3.1-full-x64.zip", true) &&
            Chosen("Qisland-5.3.1-Setup.exe", true, true), "valid choices rejected");

        object? PickFrom(string[] names, bool full = false, bool setup = false)
        {
            var assets = names.Select(name => new { name, size = 512L, digest = "sha256:" + new string('a', 64),
                browser_download_url = "https://github.com/Qiuizi/Qisland/releases/download/v5.4.0/" + name }).ToArray();
            var api = System.Text.Json.JsonSerializer.Serialize(new[] { new
            {
                tag_name = "v5.4.0", draft = false, prerelease = false, name = "Qisland 5.4.0",
                html_url = "https://github.com/Qiuizi/Qisland/releases/tag/v5.4.0", assets
            } });
            return pick.Invoke(null, [api, "5.3.1", false, full, setup, false, true, null]);
        }
        string? UrlOf(object? item) => item?.GetType().GetProperty("PackageUrl")?.GetValue(item) as string;
        var official = new[]
        {
            "Qisland-5.4.0-portable-x64.zip", "Qisland-5.4.0-full-x64.zip",
            "Qisland-5.4.0-win-x64.zip", "Qisland-5.4.0-Setup.exe", "SHA256SUMS-5.4.0.txt"
        };
        foreach (var order in new[] { official, official.Reverse().ToArray(), ["Qisland-5.4.0-portable-x64.zip", "Qisland-5.4.0-win-x64.zip"] })
        {
            var u = UrlOf(PickFrom(order));
            Check(u != null && u.EndsWith("/Qisland-5.4.0-win-x64.zip", StringComparison.Ordinal), "framework-dependent update picks win-x64, never portable");
        }
        var fullUrl = UrlOf(PickFrom(official, full: true));
        Check(fullUrl != null && fullUrl.EndsWith("/Qisland-5.4.0-full-x64.zip", StringComparison.Ordinal), "self-contained update picks full zip, never portable");
        var setupUrl = UrlOf(PickFrom(official, full: true, setup: true));
        Check(setupUrl != null && setupUrl.EndsWith("/Qisland-5.4.0-Setup.exe", StringComparison.Ordinal), "setup install picks Setup.exe, never portable");
        Check(UrlOf(PickFrom(["Qisland-5.4.0-portable-x64.zip"])) == null, "portable-only release rejected as updater package");
    }

    internal static void CommandSize()
    {
        var dir = Path.Combine(App.DataDir, "更新路径 01", "update-531");
        var script = UpdateScript.Build(11111, Path.Combine(dir, "pkg"), App.DataDir, Path.Combine(dir, "backup"),
            Path.Combine(dir, "result.txt"), "5.3.1");
        int length = UpdateScript.Encode(script).Length;
        Console.WriteLine($"Encoded updater payload: {length} characters");
        Check(length < 32500, "exceeds Windows command line budget");
        var deep = Path.Combine(dir, new string('x', 124));
        var large = UpdateScript.Build(11111, Path.Combine(deep, "pkg"), Path.Combine(dir, new string('y', 108)),
            Path.Combine(deep, "backup"), Path.Combine(dir, new string('z', 104), "result.txt"), "5.3.1",
            manifestFile: Path.Combine(deep, "manifest.json"), readyFile: Path.Combine(deep, "ready.txt"));
        int deepLength = UpdateScript.Encode(large).Length;
        Console.WriteLine($"Encoded updater payload with deep paths: {deepLength} characters");
        Check(deepLength < 32500, "deep update paths exceed Windows command line budget");
    }
}
