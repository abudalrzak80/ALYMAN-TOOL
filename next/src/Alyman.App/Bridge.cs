using System.Text.Json;
using System.Text.Json.Serialization;
using Alyman.Core.Drivers;
using Alyman.Windows;

namespace Alyman.App;

/// <summary>
/// The page asks, the bridge answers. Messages are JSON over WebView2 postMessage:
/// no HTTP server and no open port. Request {id, cmd, args}; reply {id, ok, data} or {id, ok:false, error}.
/// </summary>
internal sealed class Bridge : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _stationRoot;
    private readonly SemaphoreSlim _adbLock = new(1, 1);
    private AdbClient? _adb;

    public Bridge(string stationRoot) => _stationRoot = stationRoot;

    public void Dispose() => _adbLock.Dispose();

    private async Task<AdbClient> AdbAsync(CancellationToken ct)
    {
        await _adbLock.WaitAsync(ct).ConfigureAwait(false);
        try { return _adb ??= await AdbClient.LocateAsync(_stationRoot, ct).ConfigureAwait(false); }
        finally { _adbLock.Release(); }
    }

    /// <summary>Handles one request and returns the reply JSON. Never throws.</summary>
    public async Task<string> HandleAsync(string requestJson, CancellationToken ct)
    {
        int id = 0;
        try
        {
            using var doc = JsonDocument.Parse(requestJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Fail(0, "طلب غير صالح");
            if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number) id = idEl.GetInt32();
            string cmd = root.TryGetProperty("cmd", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : string.Empty;
            root.TryGetProperty("args", out var args);
            object? data = cmd switch
            {
                "app.info" => new
                {
                    version = typeof(Bridge).Assembly.GetName().Version?.ToString(3),
                    machine = Environment.MachineName,
                    os = Environment.OSVersion.VersionString,
                    station = _stationRoot,
                },
                "usb.scan" => await Task.Run(UsbScanner.Scan, ct).ConfigureAwait(false),
                "phone.list" => await PhoneListAsync(ct).ConfigureAwait(false),
                "phone.read" => await (await AdbAsync(ct).ConfigureAwait(false)).ReadCardAsync(Serial(args), ct).ConfigureAwait(false),
                "fastboot.read" => await (await AdbAsync(ct).ConfigureAwait(false)).ReadFastbootAsync(Serial(args), ct).ConfigureAwait(false),
                "drivers.health" => DriverHealth.Evaluate(await DriverStore.ReadAsync(ct).ConfigureAwait(false)),
                _ => throw new BridgeException("أمر غير معروف: " + cmd),
            };
            return JsonSerializer.Serialize(new { id, ok = true, data }, Json);
        }
        catch (OperationCanceledException) { return Fail(id, "أُلغي الطلب"); }
        catch (BridgeException e) { return Fail(id, e.Message); }
        catch (JsonException) { return Fail(id, "طلب غير صالح"); }
#pragma warning disable CA1031 // the page must always get an answer; the details go to the reply
        catch (Exception e) { return Fail(id, "خطأ غير متوقّع: " + e.Message); }
#pragma warning restore CA1031
    }

    private async Task<object> PhoneListAsync(CancellationToken ct)
    {
        var adb = await AdbAsync(ct).ConfigureAwait(false);
        var devices = await adb.DevicesAsync(ct).ConfigureAwait(false);
        var fastboot = await adb.FastbootDevicesAsync(ct).ConfigureAwait(false);
        return new { adbFound = adb.AdbPath is not null, adb = devices, fastboot };
    }

    private static string Serial(JsonElement args)
    {
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("serial", out var s) && s.ValueKind == JsonValueKind.String)
        {
            string v = s.GetString()!;
            // a serial is short and plain; anything else is refused before it reaches adb
            if (v.Length is > 0 and <= 64 && v.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or ':'))
                return v;
        }
        throw new BridgeException("رقم الجهاز غير صالح");
    }

    private static string Fail(int id, string error) => JsonSerializer.Serialize(new { id, ok = false, error }, Json);
}

internal sealed class BridgeException(string message) : Exception(message);
