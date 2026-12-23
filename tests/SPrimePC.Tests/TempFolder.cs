using SPrimePC.Core;
namespace SPrimePC.Tests;

/// <summary>A throwaway folder. Tests never touch anything outside it.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("sprimepc-test-").FullName;
    public string At(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);
    public string Write(string relative, byte[] data)
    {
        var path = At(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }
    public string Write(string relative, int size, int seed = 1)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return Write(relative, data);
    }
    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(Path, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(Path, true);
    }
}
