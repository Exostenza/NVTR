using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// The pre-install folder is patched elevated, and undo refuses anything that really lands in a system,
// installed or data folder, so apply has to refuse the same places or it patches files undo can't put back.
// Links, mounted folders and network shares are fine as long as they lead somewhere normal.
public sealed class PreInstallPathTests : IDisposable
{
    private const string DataRoot = @"C:\Users\u\AppData\Local\NvidiaTelemetryReducer";

    private static readonly UndoTargets Targets = new(
        DataRoot + @"\backups",
        new[] { @"C:\ProgramData\NVIDIA Corporation", @"C:\Program Files\NVIDIA Corporation", @"C:\Users\u\AppData\Local\NVIDIA" },
        new[] { @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData" });

    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files\NVIDIA Corporation")]
    [InlineData(@"C:\Program Files\NVIDIA Corporation\NvApp")]
    [InlineData(@"C:\ProgramData\x")]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData(@"c:\windows")]
    [InlineData(@"C:\Users\u\AppData\Local\NvidiaTelemetryReducer")]
    [InlineData(@"C:\Users\u\AppData\Local\NvidiaTelemetryReducer\backups\20261219_120000")]
    [InlineData(@"C:\Users\u\AppData\Local")]
    [InlineData(@"C:\Users\u\AppData\Local\NVIDIA\GLCache")]
    [InlineData(@"C:\ProgramData\NVIDIA Corporation\..\x\..")]
    [InlineData(@"\\nas\C$\x")]
    [InlineData(@"\\nas\ADMIN$\x")]
    [InlineData(@"\\localhost\drivers")]
    [InlineData(@"\\LOCALHOST\drivers\581.80")]
    [InlineData(@"\\127.0.0.1\drivers")]
    [InlineData(@"\\.\C:\NVIDIA\x")]
    [InlineData(@"\\?\C:\NVIDIA\x")]
    public void Preinstall_folder_check_refuses(string path) =>
        Assert.NotNull(UndoPlanner.WhyPreInstallRootRefused(path, Targets, DataRoot, AsWritten));

    [Theory]
    [InlineData(@"C:\NVIDIA\DisplayDriver\581.80\Win11_64\International")]
    [InlineData(@"C:\NVIDIA\DisplayDriver\581.80\Win11_64\International\")]
    [InlineData(@"D:\Downloads\581.80-desktop-win10-win11-64bit-international-dch-whql")]
    [InlineData(@"C:\ProgramDataX\installer")]
    [InlineData(@"C:\Program Files Extracted\nv")]
    [InlineData(@"\\nas\drivers\581.80")]
    [InlineData(@"\\server\share\installer")]
    public void Preinstall_folder_check_accepts(string path) =>
        Assert.Null(UndoPlanner.WhyPreInstallRootRefused(path, Targets, DataRoot, AsWritten));

    // Strings only, nothing here touches the disk or the network.
    private static string? AsWritten(string path) => path;

    // This machine's own shares can map straight onto system folders.
    [Fact]
    public void A_share_on_this_machine_is_refused()
    {
        Assert.NotNull(UndoPlanner.WhyPreInstallRootRefused($@"\\{Environment.MachineName}\drivers", Targets, DataRoot, AsWritten));
        Assert.NotNull(UndoPlanner.WhyPreInstallRootRefused($@"\\{Environment.MachineName.ToLowerInvariant()}.corp.local\drivers", Targets, DataRoot, AsWritten));
    }

    [Fact]
    public void A_path_that_cant_be_resolved_is_refused()
    {
        string why = UndoPlanner.WhyPreInstallRootRefused(@"\\nas\drivers\581.80", Targets, DataRoot, _ => null)!;

        Assert.NotNull(why);
        Assert.Contains("couldn't check", why);
    }

    // The parent of this data folder isn't a system or installed root, so only the "contains the data folder" rule can refuse it.
    [Fact]
    public void A_folder_that_contains_the_data_folder_is_refused()
    {
        string why = UndoPlanner.WhyPreInstallRootRefused(@"D:\x", Targets, @"D:\x\data", AsWritten)!;

        Assert.NotNull(why);
        Assert.Contains("contains", why);
    }

    [Fact]
    public void Trailing_separators_dots_and_case_dont_dodge_the_check()
    {
        Assert.NotNull(UndoPlanner.WhyPreInstallRootRefused(@"C:\Program Files\NVIDIA Corporation\\", Targets, DataRoot, AsWritten));
        Assert.NotNull(UndoPlanner.WhyPreInstallRootRefused(@"C:\NVIDIA\..\PROGRAM FILES\nvidia corporation", Targets, DataRoot, AsWritten));
        Assert.NotNull(UndoPlanner.WhyPreInstallRootRefused(@"c:/windows/temp", Targets, DataRoot, AsWritten));
    }

    [Fact]
    public void A_normal_real_folder_is_accepted()
    {
        string folder = _tmp.Combine("extracted", "Display.Driver");
        Directory.CreateDirectory(folder);

        Assert.Null(UndoPlanner.WhyPreInstallRootRefused(folder, Targets, _tmp.Combine("data")));
    }

    // Same shape as the real roots, but inside the temp folder so junctions can lead into them.
    private UndoTargets TempTargets() => new(
        _tmp.Combine(@"data\backups"),
        new[] { _tmp.Combine("nvidia") },
        new[] { _tmp.Combine("Windows") },
        _tmp.Combine("Users"), _tmp.Combine(@"Users\me"));

    [Theory]
    [InlineData(@"Users\other\Downloads")]
    [InlineData(@"Users\me\Downloads")]
    [InlineData(@"Users\Public\Downloads")]
    public void A_junction_into_any_profile_is_accepted(string into)
    {
        Directory.CreateDirectory(_tmp.Combine(into));
        _tmp.CreateJunction("link", _tmp.Combine(into));

        Assert.Null(UndoPlanner.WhyPreInstallRootRefused(_tmp.Combine("link"), TempTargets(), _tmp.Combine("data")));
    }

    // Over-the-shoulder elevation: NVTR runs as the admin, the installer is in the standard user's Downloads.
    [Fact]
    public void Preinstall_folder_in_another_users_downloads_is_accepted()
    {
        string folder = _tmp.Combine(@"Users\other\Downloads\581.80");
        Directory.CreateDirectory(folder);

        Assert.Null(UndoPlanner.WhyPreInstallRootRefused(folder, TempTargets(), _tmp.Combine("data")));
    }

    [Fact]
    public void A_junction_to_a_normal_folder_is_accepted()
    {
        string real = _tmp.Combine("real");
        Directory.CreateDirectory(real);
        _tmp.CreateJunction("link", real);

        Assert.Null(UndoPlanner.WhyPreInstallRootRefused(_tmp.Combine("link"), TempTargets(), _tmp.Combine("data")));
    }

    [Fact]
    public void A_folder_behind_a_junction_to_a_normal_folder_is_accepted()
    {
        Directory.CreateDirectory(_tmp.Combine(@"real\inner"));
        _tmp.CreateJunction("link", _tmp.Combine("real"));

        Assert.Null(UndoPlanner.WhyPreInstallRootRefused(_tmp.Combine(@"link\inner"), TempTargets(), _tmp.Combine("data")));
    }

    [Fact]
    public void A_junction_into_a_system_folder_is_refused()
    {
        Directory.CreateDirectory(_tmp.Combine(@"Windows\INF"));
        _tmp.CreateJunction("link", _tmp.Combine(@"Windows\INF"));

        Assert.NotNull(UndoPlanner.WhyPreInstallRootRefused(_tmp.Combine("link"), TempTargets(), _tmp.Combine("data")));
    }

    [Fact]
    public void A_folder_behind_a_junction_into_an_installed_nvidia_folder_is_refused()
    {
        Directory.CreateDirectory(_tmp.Combine(@"nvidia\inner"));
        _tmp.CreateJunction(@"extracted\link", _tmp.Combine("nvidia"));

        Assert.NotNull(UndoPlanner.WhyPreInstallRootRefused(_tmp.Combine(@"extracted\link\inner"), TempTargets(), _tmp.Combine("data")));
    }

    [Fact]
    public void A_junction_to_the_data_folder_is_refused()
    {
        Directory.CreateDirectory(_tmp.Combine(@"data\backups"));
        _tmp.CreateJunction("link", _tmp.Combine("data"));

        Assert.NotNull(UndoPlanner.WhyPreInstallRootRefused(_tmp.Combine("link"), TempTargets(), _tmp.Combine("data")));
    }

    [Fact]
    public void Run_with_a_refused_preinstall_folder_touches_nothing()
    {
        string folder = _tmp.Combine("extracted");
        string conf = _tmp.WriteFile(@"extracted\nvtopps.conf", "\"LogLevel\" : \"3\"");
        var protectedHere = new UndoTargets(_tmp.Combine(@"data\backups"), Array.Empty<string>(), new[] { folder });
        var engine = new TelemetryEngine(_tmp.Combine(@"data\backups"),
            new LedgerStore(_tmp.Combine(@"data\changes.json")), undoTargets: () => protectedHere);
        var options = new RunOptions
        {
            Scope = TargetScope.PreInstallOnly,
            PreInstallPath = folder,
            SelectedTasks = engine.Tasks.Where(t => t.Id == "1").ToList()
        };
        var lines = new List<string>();

        var summary = engine.Execute(options, (msg, _) => lines.Add(msg));

        Assert.Equal(0, summary.TasksExecuted);
        Assert.Equal("\"LogLevel\" : \"3\"", File.ReadAllText(conf));
        Assert.Contains(lines, l => l.Contains("pre-install", StringComparison.OrdinalIgnoreCase));
    }
}
