namespace NVTR.Tests;

internal sealed class TempDir : IDisposable
{
    public string Path { get; } =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nvtr-tests", Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string Combine(params string[] parts) =>
        System.IO.Path.Combine([Path, .. parts]);

    public string WriteFile(string relativePath, string content)
    {
        string full = Combine(relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    // Directory junction, same thing a non-admin process can plant to redirect an elevated one.
    public void CreateJunction(string relativeLink, string target)
    {
        string link = Combine(relativeLink);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(link)!);
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"mklink failed: {p.StandardError.ReadToEnd()}");
    }

    public void Dispose()
    {
        // Junctions go first and on their own (just the link): once their target is gone a recursive
        // delete chokes on them and leaves the whole temp folder behind.
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };
            foreach (string dir in Directory.EnumerateDirectories(Path, "*", opts)
                         .Where(d => (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)
                         .ToList())
            {
                Directory.Delete(dir);
            }
        }
        catch { }

        try { Directory.Delete(Path, recursive: true); } catch { }
    }
}
