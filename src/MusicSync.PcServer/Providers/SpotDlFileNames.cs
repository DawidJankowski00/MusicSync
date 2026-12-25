using System.Text.RegularExpressions;

namespace MusicSync.PcServer.Providers;

/// <summary>
/// Names of the files spotDL writes into a job folder. Two different tracks can have the same artist and title (album
/// version and remaster); under one name spotDL skips the second. So every file is downloaded with its Spotify ID in the
/// name, and when the engine has ended the ID is removed wherever the readable name is free.
/// </summary>
public static partial class SpotDlFileNames
{
    private const string TrackIdVariable = "{track-id}";
    private const string Extension = ".{output-ext}";

    // "ms-" tells an ID added here from one that the user's own template puts into the name.
    [GeneratedRegex(@"^(?<name>.+) \[ms-(?<id>[A-Za-z0-9]{22})\]$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex NameWithIdRegex();

    /// <summary>Adds the track ID to a spotDL name template; a template that has it already, or ends in another way, stays.</summary>
    public static string AddTrackId(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.Contains(TrackIdVariable, StringComparison.Ordinal) || !template.EndsWith(Extension, StringComparison.Ordinal)
            ? template
            : $"{template[..^Extension.Length]} [ms-{TrackIdVariable}]{Extension}";
    }

    /// <summary>
    /// Renames "Artist - Title [ms-id].mp3" to "Artist - Title.mp3", or to "Artist - Title [id].mp3" when more files would
    /// get the same readable name (also when they differ only by letter case, because the phone's storage does not tell them
    /// apart). Must run after the engine has ended. Returns the track ID of every such file by its new name.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Restore(string directory)
    {
        var trackIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var groups = Directory.EnumerateFiles(directory)
            .Select(path => (Path: path, Extension: Path.GetExtension(path), Match: NameWithIdRegex().Match(Path.GetFileNameWithoutExtension(path))))
            .Where(file => file.Match.Success)
            .GroupBy(file => file.Match.Groups["name"].Value + file.Extension, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var group in groups)
        {
            var sameName = group.ToList();
            foreach (var (path, extension, match) in sameName)
            {
                var id = match.Groups["id"].Value;
                var nameWithId = $"{match.Groups["name"].Value} [{id}]{extension}";
                string[] candidates = sameName.Count == 1 ? [group.Key, nameWithId] : [nameWithId];
                var name = candidates.FirstOrDefault(candidate => TryRename(path, Path.Combine(directory, candidate)))
                           ?? Path.GetFileName(path);
                trackIds[name] = id;
            }
        }

        return trackIds;
    }

    private static bool TryRename(string source, string target)
    {
        try
        {
            File.Move(source, target, overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The name is taken, or another program holds the file.
            return false;
        }
    }
}
