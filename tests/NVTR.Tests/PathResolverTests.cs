using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class PathResolverTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Missing_folders_go_back_on_as_written()
    {
        string path = _tmp.Combine(@"missing\x.json");

        Assert.Equal(PathResolver.FinalPath(_tmp.Path) + @"\missing\x.json", PathResolver.FinalPath(path));
    }

    [Fact]
    public void Junction_is_followed()
    {
        Directory.CreateDirectory(_tmp.Combine("real"));
        _tmp.CreateJunction("link", _tmp.Combine("real"));

        Assert.Equal(PathResolver.FinalPath(_tmp.Combine("real")) + @"\x.json", PathResolver.FinalPath(_tmp.Combine(@"link\x.json")));
    }

    // A write through a dangling link would create its target, wherever that is.
    [Fact]
    public void Dangling_junction_cant_be_resolved()
    {
        _tmp.CreateJunction("link", _tmp.Combine("gone"));

        Assert.Null(PathResolver.FinalPath(_tmp.Combine(@"link\x.json")));
    }

    // Only "not there" means walk up; any other error (bad name, access denied, offline share) means don't know.
    [Fact]
    public void Other_open_errors_cant_be_resolved() =>
        Assert.Null(PathResolver.FinalPath(_tmp.Combine("a<b")));
}
