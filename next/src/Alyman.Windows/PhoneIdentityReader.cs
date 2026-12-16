using System.Collections.Concurrent;
using System.IO.Ports;
using System.Text;
using Alyman.Core.Phone;

namespace Alyman.Windows;

/// <summary>
/// Reads who each plugged-in phone is, without unlocking it and without its files: the name it gives over USB,
/// Samsung Download mode's own device info ("DVIF", read-only), or fastboot's product name. adb is never started
/// here: another tool's adb server must not be disturbed by a phone being plugged in.
/// </summary>
public static class PhoneIdentityReader
{
    /// <summary>Phones already read, by instance ID; forgotten when unplugged.</summary>
    private static readonly ConcurrentDictionary<string, PhoneIdentity> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static AdbClient? _tools;

    /// <summary>One identity per instance ID. The note (when no model) is set only on the phone's first row, so it shows once.</summary>
    public static async Task<Dictionary<string, PhoneIdentity>> ReadAsync(string stationRoot, IReadOnlyList<UsbDevice> phones, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(phones);
        var present = phones.Select(p => p.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var k in Cache.Keys) if (!present.Contains(k)) Cache.TryRemove(k, out _);

        var result = new Dictionary<string, PhoneIdentity>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in phones.GroupBy(GroupOf, StringComparer.OrdinalIgnoreCase))
        {
            var rows = group.ToList();
            var known = rows.Select(r => Cache.GetValueOrDefault(r.InstanceId)).FirstOrDefault(x => x is not null);
            var id = known ?? await ReadOneAsync(stationRoot, rows, ct).ConfigureAwait(false);
            if (id.Model.Length > 0) foreach (var r in rows) Cache[r.InstanceId] = id;
            for (int i = 0; i < rows.Count; i++)
                result[rows[i].InstanceId] = i == 0 || id.Model.Length > 0 ? id : PhoneIdentity.None(string.Empty);
        }
        return result;
    }

    /// <summary>The rows of one phone: its USB serial, taken from the row or from the phone's own node above an interface.</summary>
    private static string GroupOf(UsbDevice d)
    {
        string serial = PhoneIdentify.SerialOf(d.InstanceId);
        if (serial.Length == 0 && DeviceProps.Locate(d.InstanceId, out uint dev) && DeviceProps.Parent(dev, out _, out string parentId))
            serial = PhoneIdentify.SerialOf(parentId);
        return serial.Length > 0 ? (Alyman.Core.Devices.UsbLinkAdvice.PhoneKey(d.InstanceId) ?? string.Empty) + "|" + serial : d.InstanceId;
    }

    private static async Task<PhoneIdentity> ReadOneAsync(string stationRoot, List<UsbDevice> rows, CancellationToken ct)
    {
        var mode = rows[0].Phone;
        PhoneIdentity? id = null;
        if (mode is { Brand: "Samsung" } && mode.Mode.StartsWith("Download", StringComparison.Ordinal)
            && rows.FirstOrDefault(r => r.ComPort.Length > 0) is { } port)
            id = await Task.Run(() => PhoneIdentify.FromDvif(Dvif(port.ComPort)), ct).ConfigureAwait(false);
        else if (mode is { Mode: "Fastboot" } && rows.Select(r => PhoneIdentify.SerialOf(r.InstanceId)).FirstOrDefault(s => s.Length > 0) is { } serial)
            id = PhoneIdentify.FromFastboot(await FastbootProductAsync(stationRoot, serial, ct).ConfigureAwait(false));
        id ??= rows.Select(r => PhoneIdentify.FromUsbName(r.Model)).FirstOrDefault(x => x is not null);
        return id ?? PhoneIdentity.None(PhoneIdentify.NoteFor(mode));
    }

    /// <summary>
    /// Asks Samsung Download mode for its device info ("DVIF"): a read-only question that changes nothing on the phone.
    /// The port is held for at most a couple of seconds; when Odin or another program has it open, nothing is read.
    /// </summary>
    private static string Dvif(string comPort)
    {
        if (!comPort.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || !int.TryParse(comPort.AsSpan(3), out _)) return string.Empty;
        try
        {
            using var sp = new SerialPort(comPort, 115200) { ReadTimeout = 600, WriteTimeout = 1000, DtrEnable = true, RtsEnable = true };
            sp.Open();
            sp.DiscardInBuffer();
            sp.Write("DVIF");
            var got = new StringBuilder();
            var until = DateTime.UtcNow.AddSeconds(2.5);
            var buf = new byte[512];
            while (DateTime.UtcNow < until && got.Length < 4096)
            {
                int n;
                try { n = sp.Read(buf, 0, buf.Length); }
                catch (TimeoutException) { if (got.Length > 0) break; continue; }
                got.Append(Encoding.ASCII.GetString(buf, 0, n));
                if (got.ToString().Contains("#@", StringComparison.Ordinal)) break;
            }
            return got.ToString();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return string.Empty;   // busy (Odin has it), gone, or not a serial port
        }
    }

    /// <summary>fastboot getvar product: the phone's code name, read from the bootloader. Empty when fastboot is missing.</summary>
    private static async Task<string> FastbootProductAsync(string stationRoot, string serial, CancellationToken ct)
    {
        _tools ??= await AdbClient.LocateAsync(stationRoot, ct).ConfigureAwait(false);
        if (_tools.FastbootPath is null) return string.Empty;
        var r = await ProcessRunner.RunAsync(_tools.FastbootPath, ["-s", serial, "getvar", "product"], TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        return AdbParse.FastbootVars(r.Lines).GetValueOrDefault("product") ?? string.Empty;
    }
}
