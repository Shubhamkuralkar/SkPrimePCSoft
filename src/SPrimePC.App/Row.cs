using System.ComponentModel;
using SPrimePC.Core.Tools;

namespace SPrimePC.App;

/// <summary>A found file with a tick box.</summary>
public sealed class Row(FoundFile file) : INotifyPropertyChanged
{
    bool _selected;
    public FoundFile File { get; } = file;
    public bool Selected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; PropertyChanged?.Invoke(this, new(nameof(Selected))); }
    }
    public string Details => $"{(File.Info.Length > 0 ? File.Info + "  ·  " : "")}{File.SizeText}  ·  {File.Modified:dd MMM yyyy}{(File.UsedByProgram ? "  ·  Program data" : "")}  ·  {File.Folder}";
    public bool IsPicture => File.Type == FileType.Pictures;
    public System.Windows.Media.ImageSource? Thumb => IsPicture ? Thumbs.Load(File.Path, 96) : null;
    public string Note => File.UsedByProgram ? "Program data" : "";
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record Place(string Name, string? Path)
{
    public override string ToString() => Name;

    /// <summary>Drives that can be scanned, the user's own folder, and "Choose a folder".</summary>
    public static List<Place> List()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var list = new List<Place> { new("My files", profile), new("Downloads", System.IO.Path.Combine(profile, "Downloads")) };
        list.AddRange(System.IO.DriveInfo.GetDrives()
            .Where(d => d.DriveType is System.IO.DriveType.Fixed or System.IO.DriveType.Removable && d.IsReady).Select(d => new Place($"Drive {d.Name[..2]}", d.Name)));
        list.Add(new("Choose a folder...", null));
        return list;
    }

    public static string? PickFolder(string title)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
