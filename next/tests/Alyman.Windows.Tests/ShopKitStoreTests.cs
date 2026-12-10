using Alyman.Core.Pc;
using Alyman.Windows;

namespace Alyman.Windows.Tests;

public sealed class ShopKitStoreTests : IDisposable
{
    private readonly string _station = Path.Combine(Path.GetTempPath(), "alyman-kit-" + Guid.NewGuid().ToString("N"));

    public ShopKitStoreTests() => Directory.CreateDirectory(_station);
    public void Dispose() { if (Directory.Exists(_station)) Directory.Delete(_station, recursive: true); }

    [Fact]
    public void A_station_without_kit_json_is_not_a_kit() => Assert.Null(ShopKitStore.Read(_station));

    [Fact]
    public void A_broken_kit_json_is_ignored()
    {
        File.WriteAllText(ShopKitStore.ManifestPath(_station), "{ not json");
        Assert.Null(ShopKitStore.Read(_station));
        File.WriteAllText(ShopKitStore.ManifestPath(_station), "null");
        Assert.Null(ShopKitStore.Read(_station));
    }

    [Fact]
    public void An_edited_kit_json_comes_back_without_nulls()
    {
        File.WriteAllText(ShopKitStore.ManifestPath(_station),
            """{ "version": 1, "machine": "OLD", "created": "2026-12-09T20:15:00", "apps": [ null, { "name": "Odin3" }, { "name": "  " } ] }""");
        var k = ShopKitStore.Read(_station);
        Assert.NotNull(k);
        Assert.Equal("OLD", k.Machine);
        Assert.Equal(string.Empty, k.Source);
        Assert.Equal(string.Empty, k.DriverBackup);
        var app = Assert.Single(k.Apps);
        Assert.Equal("Odin3", app.Name);
        Assert.Equal(string.Empty, app.Version);
        Assert.True(app.ShopTool);
    }
}
