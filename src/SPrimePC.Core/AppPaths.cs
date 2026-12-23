using System.Text.Json;
using System.Text.Json.Serialization;

namespace SPrimePC.Core;

public static class AppPaths
{
    public static string Data { get; } =
        Environment.GetEnvironmentVariable("SPRIMEPC_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SPrimePC");

    public static string Models => Path.Combine(AppContext.BaseDirectory, "models");
}

/// <summary>Small JSON file helper. Writes go to a temp file first so a crash never leaves a half-written file.</summary>
public static class JsonStore
{
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static T? Load<T>(string path) where T : class =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null;

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Options));
        File.Move(temp, path, overwrite: true);
    }
}
