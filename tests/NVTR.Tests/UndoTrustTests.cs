using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// changes.json sits in a folder any process of the user can write to, and undo runs elevated,
// so every entry has to look like something NVTR could have written before undo acts on it.
public sealed class UndoTrustTests
{
    private const string Backups = @"C:\Users\u\AppData\Local\NvidiaTelemetryReducer\backups";
    private const string Pkg = @"C:\Windows\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_abc";

    private static readonly UndoTargets Targets = new(
        Backups,
        new[] { @"C:\ProgramData\NVIDIA Corporation", @"C:\Program Files\NVIDIA Corporation", Pkg },
        new[] { @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData" });

    private static TrackedChange File(string target, bool live = true, string? backup = null,
        ChangeKind kind = ChangeKind.FileModified) => new()
    {
        Kind = kind,
        IsLiveSystem = live,
        TargetPath = target,
        BackupPath = backup ?? Backups + @"\20261219_120000\files\C\x"
    };

    private static void Trusted(TrackedChange c) => Assert.Null(UndoPlanner.WhyRefused(c, Targets));
    private static void Refused(TrackedChange c) => Assert.NotNull(UndoPlanner.WhyRefused(c, Targets));

    [Fact]
    public void Live_conf_under_nvidia_folder_is_trusted() =>
        Trusted(File(@"C:\ProgramData\NVIDIA Corporation\nvtopps\nvtopps.conf"));

    [Fact]
    public void Live_file_in_nvidia_driverstore_package_is_trusted() =>
        Trusted(File(Pkg + @"\Display.NvContainer\arguments.txt"));

    [Fact]
    public void Deleted_plugin_dll_is_trusted() =>
        Trusted(File(Pkg + @"\_NvTopps.dll", kind: ChangeKind.FileDeleted));

    [Fact]
    public void Live_file_outside_nvidia_folders_is_refused() =>
        Refused(File(@"C:\Windows\System32\drivers\etc\hosts.json"));

    [Fact]
    public void Other_driverstore_package_is_refused() =>
        Refused(File(@"C:\Windows\System32\DriverStore\FileRepository\someone_else.inf_amd64_x\cfg.json"));

    [Fact]
    public void Folder_name_that_only_starts_like_nvidia_is_refused() =>
        Refused(File(@"C:\ProgramData\NVIDIA CorporationEvil\x.json"));

    [Fact]
    public void Dot_dot_out_of_nvidia_folder_is_refused() =>
        Refused(File(@"C:\ProgramData\NVIDIA Corporation\..\Microsoft\x.json"));

    [Fact]
    public void Relative_target_is_refused() =>
        Refused(File(@"NVIDIA Corporation\x.json"));

    [Fact]
    public void File_type_nvtr_never_touches_is_refused() =>
        Refused(File(@"C:\ProgramData\NVIDIA Corporation\evil.dll"));

    [Fact]
    public void Backup_outside_nvtr_backups_is_refused() =>
        Refused(File(@"C:\ProgramData\NVIDIA Corporation\x.json", backup: @"C:\Windows\System32\config\SAM"));

    [Fact]
    public void Backup_dot_dot_out_of_backups_is_refused() =>
        Refused(File(@"C:\ProgramData\NVIDIA Corporation\x.json", backup: Backups + @"\..\..\secret.json"));

    [Fact]
    public void Preinstall_inf_in_extracted_folder_is_trusted() =>
        Trusted(File(@"D:\Drivers\591.44\Display.Driver\nv_dispi.inf", live: false));

    [Fact]
    public void Preinstall_entry_can_not_reach_system_folders() =>
        Refused(File(@"C:\Windows\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_abc\x.json", live: false));

    [Fact]
    public void Preinstall_entry_can_not_reach_program_data() =>
        Refused(File(@"C:\ProgramData\Something\config.json", live: false));

    [Fact]
    public void Preinstall_entry_with_other_file_type_is_refused() =>
        Refused(File(@"D:\Drivers\591.44\setup.exe", live: false));

    // None of these start with C:\Windows, but they all can end up there: device and long-path forms, admin
    // shares and this machine's own shares. NVTR only records X:\ paths and plain network shares.
    [Theory]
    [InlineData(@"\\.\C:\Windows\INF\x.inf", false)]
    [InlineData(@"\\?\C:\Windows\INF\x.inf", false)]
    [InlineData(@"\\?\UNC\nas\drivers\x.inf", false)]
    [InlineData(@"\\localhost\C$\Windows\INF\x.inf", false)]
    [InlineData(@"\\localhost\drivers\x.inf", false)]
    [InlineData(@"\\127.0.0.1\drivers\x.inf", false)]
    [InlineData(@"\\nas\C$\Windows\INF\x.inf", false)]
    [InlineData(@"\\nas\ADMIN$\INF\x.inf", false)]
    [InlineData(@"\\.\C:\ProgramData\NVIDIA Corporation\x.json", true)]
    [InlineData(@"\\?\C:\ProgramData\NVIDIA Corporation\x.json", true)]
    [InlineData(@"\\localhost\C$\ProgramData\NVIDIA Corporation\x.json", true)]
    public void Device_admin_share_and_loopback_paths_are_refused(string target, bool live) =>
        Refused(File(target, live: live));

    [Fact]
    public void Share_on_this_machine_is_refused() =>
        Refused(File($@"\\{Environment.MachineName}\drivers\x.inf", live: false));

    [Fact]
    public void Preinstall_inf_on_a_network_share_is_trusted() =>
        Trusted(File(@"\\nas\share\591.44\Display.Driver\nv_dispi.inf", live: false));

    [Fact]
    public void Live_entry_on_a_network_share_is_refused() =>
        Refused(File(@"\\nas\share\NVIDIA Corporation\x.json"));

    // Other spellings of loopback; Windows reads all of these as 127.0.0.1.
    [Theory]
    [InlineData(@"\\127.1\drivers\x.inf")]
    [InlineData(@"\\0x7f000001\drivers\x.inf")]
    [InlineData(@"\\2130706433\drivers\x.inf")]
    public void Numeric_loopback_share_is_refused(string target) =>
        Refused(File(target, live: false));

    [Fact]
    public void Share_on_this_hosts_dns_name_is_refused() =>
        Refused(File($@"\\{System.Net.Dns.GetHostName()}\drivers\x.inf", live: false));

    [Fact]
    public void This_machines_own_addresses_and_names_count_as_this_machine()
    {
        var names = new[] { "box" };
        var addresses = new[] { System.Net.IPAddress.Parse("10.0.0.5") };

        Assert.True(UndoPlanner.IsThisMachine("10.0.0.5", names, addresses));
        Assert.True(UndoPlanner.IsThisMachine("BOX", names, addresses));
        Assert.True(UndoPlanner.IsThisMachine("box.corp.local", names, addresses));
        Assert.True(UndoPlanner.IsThisMachine("127.0.0.2", names, addresses));
        Assert.False(UndoPlanner.IsThisMachine("10.0.0.6", names, addresses));
        Assert.False(UndoPlanner.IsThisMachine("nas", names, addresses));
    }

    // TrustedInstaller only when the path reads as DriverStore and really lands there too.
    [Theory]
    [InlineData(@"C:\DS\pkg\x.conf", @"C:\DS\pkg\x.conf", true)]
    [InlineData(@"C:\DS\pkg\x.conf", @"C:\Elsewhere\x.conf", false)]
    [InlineData(@"C:\Elsewhere\x.conf", @"C:\DS\pkg\x.conf", false)]
    [InlineData(@"C:\DS\pkg\x.conf", null, false)]
    public void Driverstore_needs_both_the_written_and_the_final_path(string written, string? final, bool expected) =>
        Assert.Equal(expected, UndoPlanner.IsReallyUnder(written, @"C:\DS", p => p == written ? final : p));

    private const string Svc = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem";

    private static TrackedChange Reg(string subKey, string name, string newData, bool existed = true,
        string? prevData = "4", string kind = "DWord") => new()
    {
        Kind = ChangeKind.RegistryValueSet,
        IsLiveSystem = true,
        RegistrySubKey = subKey,
        RegistryValueName = name,
        ValueExistedBefore = existed,
        PreviousValueKind = existed ? kind : null,
        PreviousValueData = existed ? prevData : null,
        NewValueKind = kind,
        NewValueData = newData
    };

    [Fact]
    public void Plugin_disableload_is_trusted() =>
        Trusted(Reg(Svc + @"\_NvTopps", "DisableLoad", "1", existed: false));

    [Fact]
    public void Watchdog_loglevel_is_trusted() =>
        Trusted(Reg(Svc + @"\Parameters\LocalSystem\Watchdog", "LogLevel", "0"));

    [Fact]
    public void Key_outside_the_nvidia_service_is_refused() =>
        Refused(Reg(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "LogLevel", "0"));

    [Fact]
    public void Key_that_only_starts_like_the_service_is_refused() =>
        Refused(Reg(Svc + @"Evil\Parameters", "LogLevel", "0"));

    [Fact]
    public void Value_nvtr_never_writes_is_refused() =>
        Refused(Reg(Svc, "ImagePath", "0"));

    [Fact]
    public void Loglevel_with_a_new_value_nvtr_never_writes_is_refused() =>
        Refused(Reg(Svc + @"\Parameters\LocalSystem\Watchdog", "LogLevel", "7"));

    [Fact]
    public void Watchdog_parameters_only_differing_in_log_level_are_trusted() =>
        Trusted(Reg(Svc + @"\Parameters\LocalSystem\Watchdog\Session", "Parameters",
            "-r -l 0 -p 5", prevData: "-r -l 4 -p 5", kind: "String"));

    [Fact]
    public void Watchdog_parameters_with_extra_arguments_are_refused() =>
        Refused(Reg(Svc + @"\Parameters\LocalSystem\Watchdog\Session", "Parameters",
            "-r -l 0 -p 5", prevData: "-r -l 4 -p 5 --load C:\\evil.dll", kind: "String"));

    // Where undo's write really lands, with the resolver swapped for a map so nothing touches the disk.
    private const string UserRoot = @"C:\Users\u\AppData\Local\NVIDIA";
    private const string SystemRoot = @"C:\ProgramData\NVIDIA Corporation";

    private static readonly UndoTargets FinalTargets = new(
        Backups,
        new[] { SystemRoot, UserRoot },
        new[] { @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData" });

    private static Func<string, string?> Resolver(params (string From, string? To)[] map) => path =>
    {
        foreach (var (from, to) in map)
        {
            if (path.Equals(from, StringComparison.OrdinalIgnoreCase)) return to;
            if (to != null && path.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase)) return to.TrimEnd('\\') + path[from.Length..];
        }
        return path;
    };

    private static string? WhyFinal(string target, Func<string, string?> resolver) =>
        UndoPlanner.WhyFinalTargetRefused(File(target), FinalTargets, resolver);

    [Fact]
    public void Live_target_with_nothing_redirected_is_trusted() =>
        Assert.Null(WhyFinal(UserRoot + @"\x.json", Resolver()));

    // A root that can't be resolved can't vouch for anything: comparing it as written would always match.
    [Fact]
    public void Live_root_that_cant_be_resolved_doesnt_count()
    {
        var resolver = Resolver((UserRoot, null));
        Assert.NotNull(WhyFinal(UserRoot + @"\x.json", resolver));
    }

    [Fact]
    public void Unresolvable_system_live_root_doesnt_let_a_target_into_a_system_folder()
    {
        var resolver = Resolver((SystemRoot, null));
        Assert.NotNull(WhyFinal(SystemRoot + @"\x.json", resolver));
    }

    [Theory]
    [InlineData(@"\x.json")]
    [InlineData(@"\sub\x.json")]
    public void Live_root_that_really_is_a_whole_drive_is_refused(string rest) =>
        Assert.NotNull(WhyFinal(UserRoot + rest, Resolver((UserRoot, @"X:\"))));

    // A user root sent to a whole drive mustn't take the installed folders down with it.
    [Fact]
    public void Entry_in_a_system_live_root_still_passes_when_another_root_is_a_whole_drive() =>
        Assert.Null(WhyFinal(SystemRoot + @"\x.json", Resolver((UserRoot, @"C:\"))));
}
