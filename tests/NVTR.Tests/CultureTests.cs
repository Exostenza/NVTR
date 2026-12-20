// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.Globalization;
using System.Text.RegularExpressions;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// A Turkish (or Thai, Persian...) Windows has to apply and undo exactly like en-US.
public sealed class CultureTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly List<string> _log = new();

    public void Dispose() => _tmp.Dispose();

    private void Log(string message, LogSeverity severity) => _log.Add(message);

    private static T UnderCulture<T>(string name, Func<T> run)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(name);
            return run();
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    // An uppercase host name has an I in it, which is what a Turkish culture breaks in a culture-aware ignore-case match.
    private (string applied, string undone, int restored) ApplyAndUndo(string culture, string sub)
    {
        string root = _tmp.Combine(sub, "nvidia");
        string file = _tmp.WriteFile($@"{sub}\nvidia\x\NvTelemetry.json", "{ \"endpoint\": \"https://PROD.OTEL.KAIZEN.NVIDIA.COM/v1\" }");
        string original = File.ReadAllText(file);
        var ledger = new LedgerStore(_tmp.Combine(sub, "data", "changes.json"));
        TelemetryEngine NewEngine() => new(_tmp.Combine(sub, "data", "backups"), ledger, _ => throw new InvalidOperationException("no TI here"),
            () => new UndoTargets(_tmp.Combine(sub, "data", "backups"), new[] { root }, new[] { _tmp.Combine(sub, "Windows") }));

        return UnderCulture(culture, () =>
        {
            NewEngine().RunTask10TelemetryEndpoint(new List<string> { root }, Log);
            string applied = File.ReadAllText(file);
            var summary = NewEngine().UndoEntries(Log);
            string undone = File.ReadAllText(file);
            Assert.Equal(original, undone);
            return (applied, undone, summary.Restored);
        });
    }

    [Fact]
    public void Apply_and_undo_plan_match_under_tr_TR_culture()
    {
        var english = ApplyAndUndo("en-US", "en");
        var turkish = ApplyAndUndo("tr-TR", "tr");

        Assert.Contains("https://0.0.0.0/v1", english.applied, StringComparison.Ordinal);
        Assert.Equal(english.applied, turkish.applied);
        Assert.Equal(english.undone, turkish.undone);
        Assert.Equal(english.restored, turkish.restored);
    }

    [Theory]
    [InlineData("th-TH")]
    [InlineData("ar-SA")]
    [InlineData("fa-IR")]
    [InlineData("fi-FI")]
    public void Session_id_and_ledger_stamps_ignore_the_calendar_and_time_separator(string culture)
    {
        string sessionId = UnderCulture(culture, () => new TelemetryEngine(
            _tmp.Combine("backups"), new LedgerStore(_tmp.Combine("changes.json")), _ => throw new InvalidOperationException("no TI here"),
            () => new UndoTargets(_tmp.Combine("backups"), Array.Empty<string>(), Array.Empty<string>())).SessionId);

        Assert.Matches(new Regex(@"^\d{8}_\d{6}$", RegexOptions.CultureInvariant), sessionId);
        Assert.StartsWith(DateTime.Now.Year.ToString(CultureInfo.InvariantCulture), sessionId, StringComparison.Ordinal);
    }
}
