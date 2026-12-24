using System.ComponentModel;
using System.Diagnostics;

namespace SPrimePC.Core.Tools;

/// <summary>
/// Work that needs administrator rights. It runs in a second, windowless copy of the app that can do only the few jobs listed here,
/// so the app itself never has those rights.
/// </summary>
public static class AdminTask
{
    public const string Argument = "--admin";

    /// <summary>Shows the Windows permission question and waits. Returns the exit code of the job.</summary>
    public static async Task<int> Run(params string[] job)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        start.ArgumentList.Add(Argument);
        foreach (var part in job) start.ArgumentList.Add(part);
        try
        {
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Administrator permission was not given. Nothing was changed.");
        }
    }

    /// <summary>The other side: what the helper copy does.</summary>
    public static int Perform(string[] args)
    {
        try
        {
            return args[1..] switch
            {
                ["clean"] => Clean(),
                ["optimise", [var d]] when char.IsAsciiLetterUpper(d) => Tool("defrag.exe", $"{d}:", "/O"),
                ["check", [var d]] when char.IsAsciiLetterUpper(d) => Tool("chkdsk.exe", $"{d}:", "/scan"),
                ["service", var name, var mode] when Enum.TryParse<ServiceMode>(mode, out var m) => Services.Apply(name, m),
                _ => 87
            };
        }
        catch (Exception) { return 1; }
    }

    static int Clean()
    {
        foreach (var category in Cleaner.AdminCategories()) Cleaner.Clean(category);
        // Windows' own way to remove updates that newer ones have replaced.
        return Tool("dism.exe", "/Online", "/Cleanup-Image", "/StartComponentCleanup", "/NoRestart");
    }

    static int Tool(string name, params string[] arguments)
    {
        // The full path, so nobody can put another program with this name in the way.
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, name), arguments) { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit();
        return process.ExitCode;
    }
}
