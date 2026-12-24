using System.Diagnostics.Eventing.Reader;
using System.Text.RegularExpressions;

namespace SPrimePC.Core.Tools;

public sealed record DriveState(string Letter, string Label, bool CanCheck, DateTime? LastOptimised);

/// <summary>Windows' own drive tools. It picks the right job for each drive: trim for SSDs, defragmenting for hard disks.</summary>
public static partial class DriveCare
{
    public static List<DriveState> List()
    {
        var last = new Dictionary<string, DateTime>();
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, "*[System[Provider[@Name='Microsoft-Windows-Defrag'] and EventID=258]]") { ReverseDirection = true });
            while (reader.ReadEvent() is { } record)
                using (record)
                    if (record.TimeCreated is { } time && record.Properties.Count > 1 && LetterOf(record.Properties[1].Value?.ToString() ?? "") is { } letter) last.TryAdd(letter, time);
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException) { /* shown as "not known" */ }
        return [.. DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => new DriveState(d.Name[..1].ToUpperInvariant(), d.VolumeLabel, d.DriveFormat == "NTFS", last.TryGetValue(d.Name[..1].ToUpperInvariant(), out var t) ? t : null))];
    }

    public static string? LetterOf(string volume) => VolumePattern().Match(volume) is { Success: true } m ? m.Groups[1].Value.ToUpperInvariant() : null;

    [GeneratedRegex(@"\(([A-Za-z]):\)\s*$")] private static partial Regex VolumePattern();

    public static async Task<string> Optimise(string letter) => await AdminTask.Run("optimise", letter) == 0
        ? $"Drive {letter}: is optimised." : $"Windows could not optimise drive {letter}:. It may not need it, or another tool is using the drive.";

    /// <summary>Looks for errors while the drive stays in use. It repairs what it can.</summary>
    public static async Task<string> Check(string letter) => await AdminTask.Run("check", letter) switch
    {
        0 => $"No errors on drive {letter}:.",
        1 => $"Errors on drive {letter}: were found and repaired.",
        _ => $"Drive {letter}: has errors, or could not be checked. Back up your files, then restart the PC so Windows can repair it."
    };
}
