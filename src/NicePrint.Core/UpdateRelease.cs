using System.Text.Json;
using System.Text.RegularExpressions;

namespace NicePrint.Core;

public sealed record UpdateAsset(long Id, string Name, long Size);
public sealed record UpdateRelease(Version Version, string Tag, string Notes, UpdateAsset Installer, UpdateAsset Checksums)
{
    private static readonly Regex TagPattern = new(@"^v(\d+\.\d+\.\d+)-preview-[0-9a-f]{8}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static UpdateRelease? Latest(string json)
    {
        using var document = JsonDocument.Parse(json);
        var releases = new List<UpdateRelease>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.GetProperty("draft").GetBoolean()) continue;
            string tag = item.GetProperty("tag_name").GetString() ?? "";
            var match = TagPattern.Match(tag);
            if (!match.Success || !System.Version.TryParse(match.Groups[1].Value + ".0", out var version)) continue;
            var assets = item.GetProperty("assets").EnumerateArray().Select(asset => new UpdateAsset(
                asset.GetProperty("id").GetInt64(), asset.GetProperty("name").GetString() ?? "",
                asset.GetProperty("size").GetInt64())).ToArray();
            var installer = assets.FirstOrDefault(asset => asset.Name == $"NicePrint-Setup-{tag[1..]}-x64.exe"
                && asset.Id > 0 && asset.Size > 0 && asset.Size <= 512L * 1024 * 1024);
            var sums = assets.FirstOrDefault(asset => asset.Name == "SHA256SUMS.txt"
                && asset.Id > 0 && asset.Size > 0 && asset.Size <= 64 * 1024);
            if (installer is null || sums is null) continue;
            releases.Add(new UpdateRelease(version, tag, item.GetProperty("body").GetString() ?? "", installer, sums));
        }
        return releases.OrderByDescending(release => release.Version).FirstOrDefault();
    }

    public static string ExpectedSha256(string checksums, string filename)
    {
        var matches = checksums.Split('\n').Select(line => line.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length == 2 && parts[1].TrimStart('*') == filename &&
                parts[0].Length == 64 && parts[0].All(Uri.IsHexDigit)).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException("The release does not contain a unique SHA-256 checksum for its installer.");
        return matches[0][0];
    }
}
