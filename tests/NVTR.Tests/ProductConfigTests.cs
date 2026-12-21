using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// m_w_h's guide, .JSON section 3 (found by u/TRTSC): in every product-config.json, "level": "debug" -> "error".
public sealed class ProductConfigTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly LedgerStore _ledger;
    private readonly List<string> _log = new();

    public ProductConfigTests() => _ledger = new LedgerStore(_tmp.Combine("data", "changes.json"));

    public void Dispose() => _tmp.Dispose();

    private TelemetryEngine NewEngine() => new(_tmp.Combine("data", "backups"), _ledger, _ => throw new InvalidOperationException("no TI here"),
        () => new UndoTargets(_tmp.Combine("data", "backups"), new[] { _tmp.Combine("nvidia") }, new[] { _tmp.Combine("Windows") }));

    private List<string> Roots => new() { _tmp.Combine("nvidia") };

    private void Log(string message, LogSeverity severity) => _log.Add(message);

    private const string ProductConfig = "{\n  \"logging\": {\n    \"level\": \"debug\",\n    \"file\": \"app.log\"\n  }\n}";

    [Fact]
    public void Debug_level_becomes_error_in_product_config()
    {
        string file = _tmp.WriteFile(@"nvidia\NVIDIA App\product-config.json", ProductConfig);

        NewEngine().RunTask2Json(Roots, Log);

        Assert.Equal(ProductConfig.Replace("\"level\": \"debug\"", "\"level\": \"error\""), File.ReadAllText(file));
    }

    [Fact]
    public void Spacing_around_the_colon_is_kept()
    {
        string file = _tmp.WriteFile(@"nvidia\x\product-config.json", "{\"level\"  :   \"debug\"}");

        NewEngine().RunTask2Json(Roots, Log);

        Assert.Equal("{\"level\"  :   \"error\"}", File.ReadAllText(file));
    }

    [Fact]
    public void Other_json_files_keep_their_debug_level()
    {
        string other = _tmp.WriteFile(@"nvidia\x\settings.json", "{\"level\": \"debug\"}");

        NewEngine().RunTask2Json(Roots, Log);

        Assert.Equal("{\"level\": \"debug\"}", File.ReadAllText(other));
        Assert.Empty(_ledger.Load().Changes);
    }

    [Fact]
    public void Other_levels_are_left_alone()
    {
        string file = _tmp.WriteFile(@"nvidia\x\product-config.json", "{\"level\": \"warning\"}");

        NewEngine().RunTask2Json(Roots, Log);

        Assert.Equal("{\"level\": \"warning\"}", File.ReadAllText(file));
    }

    [Fact]
    public void Undo_puts_debug_back()
    {
        string file = _tmp.WriteFile(@"nvidia\NVIDIA App\product-config.json", ProductConfig);
        NewEngine().RunTask2Json(Roots, Log);

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal(ProductConfig, File.ReadAllText(file));
    }
}
