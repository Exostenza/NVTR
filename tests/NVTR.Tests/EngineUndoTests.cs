using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// Creating a symlink needs Developer Mode or an elevated shell; skip (visibly) where it can't be done.
public sealed class SymlinkFactAttribute : FactAttribute
{
    public SymlinkFactAttribute()
    {
        string probe = Path.Combine(Path.GetTempPath(), "nvtr-tests", "symlink-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(probe);
            string file = Path.Combine(probe, "a.txt");
            File.WriteAllText(file, "x");
            File.CreateSymbolicLink(Path.Combine(probe, "l.txt"), file);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Skip = "Needs Developer Mode or an elevated shell to create symlinks.";
        }
        finally
        {
            try { Directory.Delete(probe, recursive: true); } catch { }
        }
    }
}

public sealed class EngineUndoTests : IDisposable
{
    private sealed class FakeScope(bool active) : ITrustedInstallerScope
    {
        public bool IsActive { get; } = active;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private readonly TempDir _tmp = new();
    private readonly LedgerStore _ledger;
    private readonly List<FakeScope> _scopes = new();
    private readonly List<string> _log = new();
    private bool _tiAvailable = true;

    public EngineUndoTests() => _ledger = new LedgerStore(_tmp.Combine("data", "changes.json"));

    public void Dispose() => _tmp.Dispose();

    private void Log(string message, LogSeverity severity) => _log.Add($"{severity}: {message}");

    private TelemetryEngine NewEngine(string? driverStoreRoot = null) => new(_tmp.Combine("data", "backups"), _ledger, _ =>
    {
        var scope = new FakeScope(_tiAvailable);
        _scopes.Add(scope);
        return scope;
    }, () => new UndoTargets(
        _tmp.Combine("data", "backups"),
        // local\NVIDIA stands in for %LocalAppData%\NVIDIA: a live root the user owns and can swap for a junction.
        // ProgramData\NVIDIA stands in for C:\ProgramData\NVIDIA: under a system folder, but a standard user can
        // create it (as a junction too) when it's missing.
        new[] { _tmp.Combine("nvidia"), _tmp.Combine(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x"), _tmp.Combine(@"local\NVIDIA"), _tmp.Combine(@"ProgramData\NVIDIA") },
        new[] { _tmp.Combine("Windows"), _tmp.Combine("System32"), _tmp.Combine("ProgramData") },
        _tmp.Combine("Users"), _tmp.Combine(@"Users\me")),
        driverStoreRoot ?? _tmp.Combine(@"System32\DriverStore\FileRepository"));

    // A forged entry that undo would happily restore if nothing looked at the folders on the way.
    private TrackedChange Forged(string target, string victim, bool live)
    {
        string payload = _tmp.WriteFile(@"data\backups\s1\files\" + Path.GetFileName(target), "planted");
        return new TrackedChange
        {
            Kind = ChangeKind.FileModified,
            IsLiveSystem = live,
            TargetPath = target,
            BackupPath = payload,
            OriginalSha256 = Hashing.Sha256File(payload),
            AfterSha256 = Hashing.Sha256File(victim)
        };
    }

    [Fact]
    public void Live_entry_behind_a_junction_is_refused_and_target_left_alone()
    {
        string victim = _tmp.WriteFile(@"outside\x.json", "original");
        _tmp.CreateJunction(@"nvidia\link", _tmp.Combine("outside"));
        _ledger.Append(Forged(_tmp.Combine(@"nvidia\link\x.json"), victim, live: true));

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal(0, summary.Restored);
        Assert.Equal("original", File.ReadAllText(victim));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Contains(_log, l => l.Contains("refused"));
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Preinstall_entry_through_a_junction_into_a_system_folder_is_refused()
    {
        // The junction leads into the "system" folder, which the path itself never mentions.
        string victim = _tmp.WriteFile(@"Windows\INF\x.inf", "original");
        _tmp.CreateJunction(@"extracted\link", _tmp.Combine(@"Windows\INF"));
        _ledger.Append(Forged(_tmp.Combine(@"extracted\link\x.inf"), victim, live: false));

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal(0, summary.Restored);
        Assert.Equal("original", File.ReadAllText(victim));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Contains(_log, l => l.Contains("refused"));
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Preinstall_entry_through_a_junction_into_an_nvidia_folder_is_refused()
    {
        string victim = _tmp.WriteFile(@"nvidia\x.json", "original");
        _tmp.CreateJunction(@"extracted\link", _tmp.Combine("nvidia"));
        _ledger.Append(Forged(_tmp.Combine(@"extracted\link\x.json"), victim, live: false));

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("original", File.ReadAllText(victim));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Empty(_scopes);
    }

    // OneDrive, a junction to another drive, a mounted folder: where the installer sits is the user's call.
    [Fact]
    public void Preinstall_entry_through_a_junction_to_a_normal_folder_is_restored()
    {
        string real = _tmp.WriteFile(@"elsewhere\Display.Driver\nv_dispi.inf", "after");
        _tmp.CreateJunction(@"extracted\link", _tmp.Combine("elsewhere"));
        string backup = _tmp.WriteFile(@"data\backups\s1\files\nv_dispi.inf", "before");
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileModified,
            IsLiveSystem = false,
            TargetPath = _tmp.Combine(@"extracted\link\Display.Driver\nv_dispi.inf"),
            BackupPath = backup,
            OriginalSha256 = Hashing.Sha256File(backup),
            AfterSha256 = Hashing.Sha256File(real)
        });

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal("before", File.ReadAllText(real));
        Assert.Empty(_scopes);
    }

    private TrackedChange Restorable(string target, string backupName)
    {
        string backup = _tmp.WriteFile(@"data\backups\s1\files\" + backupName, "before");
        return new TrackedChange
        {
            Kind = ChangeKind.FileModified,
            IsLiveSystem = true,
            TargetPath = target,
            BackupPath = backup,
            OriginalSha256 = Hashing.Sha256File(backup),
            AfterSha256 = Hashing.Sha256File(target)
        };
    }

    // A junction inside a folder the user owns can't borrow a DriverStore package's trust.
    [Fact]
    public void Junction_in_an_nvidia_folder_into_driverstore_is_refused()
    {
        string real = _tmp.WriteFile(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x\x.conf", "after");
        _tmp.CreateJunction(@"nvidia\link", _tmp.Combine(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x"));
        _ledger.Append(Restorable(_tmp.Combine(@"nvidia\link\x.conf"), "x.conf"));

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("after", File.ReadAllText(real));
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Junctioned_live_root_into_a_system_folder_is_refused()
    {
        string victim = _tmp.WriteFile(@"Windows\sys\x.json", "original");
        _tmp.CreateJunction(@"local\NVIDIA", _tmp.Combine(@"Windows\sys"));
        _ledger.Append(Forged(_tmp.Combine(@"local\NVIDIA\x.json"), victim, live: true));

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("original", File.ReadAllText(victim));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Junctioned_live_root_into_another_driverstore_package_is_refused()
    {
        string victim = _tmp.WriteFile(@"System32\DriverStore\FileRepository\other.inf_amd64_y\x.conf", "original");
        _tmp.CreateJunction(@"local\NVIDIA", _tmp.Combine(@"System32\DriverStore\FileRepository\other.inf_amd64_y"));
        _ledger.Append(Forged(_tmp.Combine(@"local\NVIDIA\x.conf"), victim, live: true));

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("original", File.ReadAllText(victim));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Empty(_scopes);
    }

    // Moving %LocalAppData%\NVIDIA to another drive or OneDrive is the user's call.
    [Fact]
    public void Junctioned_live_root_to_a_normal_folder_is_restored()
    {
        string real = _tmp.WriteFile(@"elsewhere\x.json", "after");
        _tmp.CreateJunction(@"local\NVIDIA", _tmp.Combine("elsewhere"));
        _ledger.Append(Restorable(_tmp.Combine(@"local\NVIDIA\x.json"), "x.json"));

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal("before", File.ReadAllText(real));
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Redirected_live_root_under_a_system_folder_is_refused()
    {
        string victim = _tmp.WriteFile(@"Windows\sys\x.json", "original");
        _tmp.CreateJunction(@"ProgramData\NVIDIA", _tmp.Combine(@"Windows\sys"));
        _ledger.Append(Forged(_tmp.Combine(@"ProgramData\NVIDIA\x.json"), victim, live: true));

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("original", File.ReadAllText(victim));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Plain_live_root_under_a_system_folder_is_restored()
    {
        string real = _tmp.WriteFile(@"ProgramData\NVIDIA\x.json", "after");
        _ledger.Append(Restorable(real, "x.json"));

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal("before", File.ReadAllText(real));
        Assert.Empty(_scopes);
    }

    [Theory]
    [InlineData(@"Users\other\stuff", true, false)]
    [InlineData(@"Users\other\stuff", false, true)]
    [InlineData(@"Users\me\OneDrive\nv", true, true)]
    [InlineData(@"Users\Public\nv", true, true)]
    [InlineData(@"Users\me\OneDrive\nv", false, true)]
    public void Live_redirect_into_a_profile_is_only_fine_for_this_user_or_public_preinstall_anywhere(string into, bool live, bool restored)
    {
        string real = _tmp.WriteFile(into + @"\x.json", "after");
        string link = live ? @"local\NVIDIA" : @"extracted\link";
        _tmp.CreateJunction(link, _tmp.Combine(into));
        var entry = Restorable(_tmp.Combine(link, "x.json"), "x.json");
        entry.IsLiveSystem = live;
        _ledger.Append(entry);

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(restored ? 1 : 0, summary.Restored);
        Assert.Equal(restored ? "before" : "after", File.ReadAllText(real));
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Driverstore_path_that_leads_out_of_driverstore_gets_no_trustedinstaller()
    {
        string real = _tmp.WriteFile(@"nvidia\real\x.conf", "after");
        _tmp.CreateJunction(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x\link", _tmp.Combine(@"nvidia\real"));
        _ledger.Append(Restorable(_tmp.Combine(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x\link\x.conf"), "x.conf"));

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal("before", File.ReadAllText(real));
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Path_that_only_contains_driverstore_text_never_enters_trustedinstaller()
    {
        string target = _tmp.WriteFile(@"nvidia\a\System32\DriverStore\FileRepository\x.json", "after");
        string backup = _tmp.WriteFile(@"data\backups\s1\files\x.json", "before");
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileModified,
            IsLiveSystem = true,
            TargetPath = target,
            BackupPath = backup,
            OriginalSha256 = Hashing.Sha256File(backup),
            AfterSha256 = Hashing.Sha256File(target)
        });

        var summary = NewEngine(driverStoreRoot: _tmp.Combine("real-driverstore")).UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal("before", File.ReadAllText(target));
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Entry_from_a_driver_package_that_is_gone_is_skipped_not_flagged()
    {
        // Applied on an older driver, then updated: the old DriverStore package isn't a trusted root anymore,
        // but that's normal, not a forged ledger.
        string backup = _tmp.WriteFile(@"data\backups\s1\files\x.conf", "{ \"LogLevel\": 4 }");
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileModified,
            IsLiveSystem = true,
            TargetPath = _tmp.Combine(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_old\x.conf"),
            BackupPath = backup,
            OriginalSha256 = Hashing.Sha256File(backup),
            AfterSha256 = "B"
        });

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.SkippedExternal);
        Assert.Equal(0, summary.Failed);
        Assert.DoesNotContain(_log, l => l.Contains("changes.json"));
    }

    [Fact]
    public void Forged_ledger_entry_is_refused_and_target_left_alone()
    {
        // What a non-admin process could append to changes.json: "restore" its own file over something outside NVIDIA's folders.
        string victim = _tmp.WriteFile(@"Windows\System32\something.json", "original");
        string payload = _tmp.WriteFile(@"data\backups\s1\files\payload.json", "planted");
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileModified,
            IsLiveSystem = true,
            TargetPath = victim,
            BackupPath = payload,
            OriginalSha256 = Hashing.Sha256File(payload),
            AfterSha256 = Hashing.Sha256File(victim)
        });

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("original", File.ReadAllText(victim));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Contains(_log, l => l.Contains("changes.json"));
    }

    [SymlinkFact]
    public void Target_that_is_a_symlink_into_a_system_folder_is_refused()
    {
        string victim = _tmp.WriteFile(@"Windows\x.json", "original");
        string link = _tmp.Combine(@"nvidia\x.json");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        File.CreateSymbolicLink(link, victim);
        _ledger.Append(Forged(link, victim, live: true));

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal(0, summary.Restored);
        Assert.Equal("original", File.ReadAllText(victim));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Contains(_log, l => l.Contains("refused"));
        Assert.Empty(_scopes);
    }

    private List<string> Roots => new() { _tmp.Combine("nvidia") };

    [Fact]
    public void Tampered_backup_is_not_written_back()
    {
        string conf = _tmp.WriteFile(@"nvidia\nvtopps\nvtopps.conf", "{ \"LogLevel\": 4 }");
        NewEngine().RunTask1Conf(Roots, Log);
        File.WriteAllText(_ledger.Load().Changes[0].BackupPath!, "planted");

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal(0, summary.Restored);
        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(conf));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Contains(_log, l => l.Contains("backup doesn't match"));
    }

    [Fact]
    public void Tampered_backup_of_deleted_file_is_not_written_back()
    {
        string backup = _tmp.WriteFile(@"data\backups\s1\files\C\x\McpServerPlugin.dll", "dll bytes");
        string target = _tmp.Combine("nvidia", "Plugins", "aiuser", "McpServerPlugin.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileDeleted,
            IsLiveSystem = true,
            TargetPath = target,
            BackupPath = backup,
            OriginalSha256 = Hashing.Sha256File(backup)
        });
        File.WriteAllText(backup, "planted dll");

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal(0, summary.Restored);
        Assert.False(File.Exists(target));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Contains(_log, l => l.Contains("backup doesn't match"));
    }

    [Fact]
    public void Tampered_backup_for_driverstore_never_enters_trustedinstaller()
    {
        string conf = _tmp.WriteFile(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x\Display.NvContainer\x.conf", "{ \"LogLevel\": 4 }");
        var roots = new List<string> { _tmp.Combine("System32") };
        NewEngine().RunTask1Conf(roots, Log);
        File.WriteAllText(_ledger.Load().Changes[0].BackupPath!, "planted");
        _scopes.Clear();

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(conf));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Undo_restores_file_written_by_apply()
    {
        string conf = _tmp.WriteFile(@"nvidia\nvtopps\nvtopps.conf", "{ \"LogLevel\": 4 }");
        NewEngine().RunTask1Conf(Roots, Log);

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal("{ \"LogLevel\": 4 }", File.ReadAllText(conf));
        Assert.True(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Undo_skips_file_changed_after_apply()
    {
        string conf = _tmp.WriteFile(@"nvidia\nvtopps\nvtopps.conf", "{ \"LogLevel\": 4 }");
        NewEngine().RunTask1Conf(Roots, Log);
        File.WriteAllText(conf, "{ \"LogLevel\": 2, \"newDriver\": true }");

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.SkippedExternal);
        Assert.Equal(0, summary.Restored);
        Assert.Equal("{ \"LogLevel\": 2, \"newDriver\": true }", File.ReadAllText(conf));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
    }

    [Fact]
    public void Undo_walks_newest_first_so_double_changes_come_back_whole()
    {
        // #2 sets logLevel, then #10 kills the endpoint, both on the same NvTelemetry.json
        const string original = "{\n  \"logLevel\": 3,\n  \"endpoint\": \"https://prod.otel.kaizen.nvidia.com\"\n}";
        string json = _tmp.WriteFile(@"nvidia\NvTelemetry\NvTelemetry.json", original);
        var engine = NewEngine();
        engine.RunTask2Json(Roots, Log);
        engine.RunTask10TelemetryEndpoint(Roots, Log);
        Assert.Equal(2, _ledger.Load().Changes.Count);

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(2, summary.Restored);
        Assert.Equal(original, File.ReadAllText(json));
    }

    [Fact]
    public void Undo_restores_deleted_file()
    {
        string backup = _tmp.WriteFile(@"data\backups\s1\files\C\x\McpServerPlugin.dll", "dll bytes");
        string target = _tmp.Combine("nvidia", "Plugins", "aiuser", "McpServerPlugin.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileDeleted,
            IsLiveSystem = true,
            TargetPath = target,
            BackupPath = backup,
            OriginalSha256 = Hashing.Sha256File(backup)
        });

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal("dll bytes", File.ReadAllText(target));
    }

    // The second one is an old driver package: it used to be reported as a tampered changes.json.
    [Theory]
    [InlineData(@"nvidia\NVIDIA App\McpServer\NvAppMcpServer.exe")]
    [InlineData(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_old\Display.NvContainer\plugins\_NvTopps.dll")]
    public void Undo_does_not_bring_back_a_folder_that_was_uninstalled(string relative)
    {
        string backup = _tmp.WriteFile(@"data\backups\s1\files\C\x\deleted.bin", "bytes");
        string target = _tmp.Combine(relative);
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileDeleted,
            IsLiveSystem = true,
            TargetPath = target,
            BackupPath = backup,
            OriginalSha256 = Hashing.Sha256File(backup)
        });

        Assert.Equal(1, NewEngine().CheckHistory().Count(HistoryState.ChangedSince));
        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal((0, 1, 0), (summary.Restored, summary.SkippedExternal, summary.Failed));
        Assert.False(Directory.Exists(Path.GetDirectoryName(target)));
        Assert.Contains(_log, l => l.Contains("is gone"));
        Assert.DoesNotContain(_log, l => l.Contains("may have been edited"));
    }

    [Fact]
    public void Missing_backup_counts_as_failed()
    {
        string conf = _tmp.WriteFile(@"nvidia\nvtopps\nvtopps.conf", "{ \"LogLevel\": 4 }");
        NewEngine().RunTask1Conf(Roots, Log);
        File.Delete(_ledger.Load().Changes[0].BackupPath!);

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(conf));
        Assert.Contains(_log, l => l.Contains("backup", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Already_reverted_entries_are_left_alone()
    {
        string conf = _tmp.WriteFile(@"nvidia\nvtopps\nvtopps.conf", "{ \"LogLevel\": 4 }");
        NewEngine().RunTask1Conf(Roots, Log);
        NewEngine().UndoEntries(Log);
        File.WriteAllText(conf, "{ \"LogLevel\": 0 }");

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(0, summary.Restored + summary.AlreadyOriginal + summary.SkippedExternal + summary.Failed);
        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(conf));
    }

    [Fact]
    public void Undo_marks_failed_when_trustedinstaller_unavailable()
    {
        string conf = _tmp.WriteFile(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x\Display.NvContainer\x.conf", "{ \"LogLevel\": 4 }");
        var roots = new List<string> { _tmp.Combine("System32") };
        NewEngine().RunTask1Conf(roots, Log);
        _tiAvailable = false;
        _scopes.Clear();

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal(0, summary.Restored);
        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(conf));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.True(Assert.Single(_scopes).Disposed);
        Assert.Contains(_log, l => l.Contains("TrustedInstaller"));
    }

    [Fact]
    public void Undo_restores_driverstore_file_inside_trustedinstaller_scope()
    {
        string conf = _tmp.WriteFile(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x\Display.NvContainer\x.conf", "{ \"LogLevel\": 4 }");
        var roots = new List<string> { _tmp.Combine("System32") };
        NewEngine().RunTask1Conf(roots, Log);
        _scopes.Clear();

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal("{ \"LogLevel\": 4 }", File.ReadAllText(conf));
        Assert.True(Assert.Single(_scopes).Disposed);
    }
}
