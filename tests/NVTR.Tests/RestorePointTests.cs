using Microsoft.Win32;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// Runs against a throwaway key under HKCU instead of the real SystemRestore key in HKLM.
public sealed class RestoreFrequencyOverrideTests : IDisposable
{
    private const string ValueName = "SystemRestorePointCreationFrequency";
    private readonly string _parent = $@"Software\NVTR-tests\{Guid.NewGuid():N}";
    private readonly string _subKey;
    private readonly List<string> _log = new();

    public RestoreFrequencyOverrideTests() => _subKey = _parent + @"\SystemRestore";

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_parent, throwOnMissingSubKey: false);
        using var root = Registry.CurrentUser.OpenSubKey(@"Software\NVTR-tests", writable: true);
        if (root != null && root.SubKeyCount == 0 && root.ValueCount == 0)
        {
            root.Close();
            Registry.CurrentUser.DeleteSubKey(@"Software\NVTR-tests", throwOnMissingSubKey: false);
        }
    }

    private void Log(string message, LogSeverity severity) => _log.Add(message);

    private RestoreFrequencyOverride Apply() =>
        RestoreFrequencyOverride.Apply(Registry.CurrentUser, _subKey, ValueName, Log);

    private object? ReadValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_subKey);
        return key?.GetValue(ValueName);
    }

    [Fact]
    public void Sets_zero_while_active()
    {
        using (Registry.CurrentUser.CreateSubKey(_subKey)) { }

        using (Apply())
        {
            Assert.Equal(0, ReadValue());
        }
    }

    [Fact]
    public void Puts_back_existing_value_and_kind()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_subKey))
        {
            key.SetValue(ValueName, 1440, RegistryValueKind.DWord);
        }

        using (Apply()) { }

        using var after = Registry.CurrentUser.OpenSubKey(_subKey)!;
        Assert.Equal(1440, after.GetValue(ValueName));
        Assert.Equal(RegistryValueKind.DWord, after.GetValueKind(ValueName));
    }

    [Fact]
    public void Removes_value_that_was_not_there()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_subKey))
        {
            key.SetValue("SomethingElse", "keep me");
        }

        using (Apply()) { }

        using var after = Registry.CurrentUser.OpenSubKey(_subKey)!;
        Assert.Null(after.GetValue(ValueName));
        Assert.Equal("keep me", after.GetValue("SomethingElse"));
    }

    [Fact]
    public void Removes_key_that_was_not_there()
    {
        using (Apply()) { }

        using var after = Registry.CurrentUser.OpenSubKey(_subKey);
        Assert.Null(after);
    }
}

public sealed class RestorePointOutputTests
{
    [Theory]
    [InlineData("Checkpoint-Computer : This command cannot be run due to the error: The service cannot be started because it is disabled. (0x80070422)")]
    [InlineData("System Restore is not enabled on this drive.")]
    [InlineData("Checkpoint-Computer : 0x80042302")]
    public void Recognises_protection_off(string output) =>
        Assert.True(RestorePoint.LooksLikeProtectionDisabled(output));

    [Fact]
    public void Other_failures_are_not_protection_off() =>
        Assert.False(RestorePoint.LooksLikeProtectionDisabled("Checkpoint-Computer : Access is denied."));
}
