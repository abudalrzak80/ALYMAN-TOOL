using System.Collections.Concurrent;
using System.IO.Ports;
using System.Text;
using Alyman.Core.Devices;
using Alyman.Core.Phone;

namespace Alyman.Windows;

/// <summary>
/// Reads who each plugged-in phone is, without unlocking it and without its files. By itself, at every plug-in, only
/// quiet reads: what Windows keeps for the device (filled from MTP), the phone's MTP name, the name it gives over USB,
/// Samsung Download mode's own device info ("DVIF", read-only), fastboot's product name. When the technician asks
/// («اقرأ الموديل»), also a read-only question on the phone's modem port (AT+DEVCONINFO, AT+CGMM), which a locked
/// Samsung answers. adb is never started here: another tool's adb server must not be disturbed.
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
        id ??= FromWindows(rows);
        id ??= rows.Select(r => PhoneIdentify.FromUsbName(r.Model)).FirstOrDefault(x => x is not null);
        return id ?? PhoneIdentity.None(PhoneIdentify.NoteFor(mode));
    }

    /// <summary>What Windows keeps for the device, and the name of its MTP (portable device) part.</summary>
    private static PhoneIdentity? FromWindows(List<UsbDevice> rows)
    {
        string mtp = rows.FirstOrDefault(r => DeviceProps.ClassGuid(r.InstanceId).Equals(Alyman.Core.Drivers.DriverGuard.WpdClass, StringComparison.OrdinalIgnoreCase)
                                              && PhoneNames.Model(r.Name, string.Empty).Length > 0)?.Name ?? string.Empty;
        foreach (var r in rows)
        {
            var (number, name, _) = DeviceProps.ContainerModel(r.InstanceId);
            if (PhoneIdentify.FromWindows(number, name, mtp) is { } id) return id;
        }
        return PhoneIdentify.FromWindows(null, null, mtp);
    }

    /// <summary>
    /// «اقرأ الموديل»: asks the phone itself, read-only, through its own port: Samsung Download mode "DVIF", or on the
    /// modem port AT+DEVCONINFO (Samsung, also locked) then the standard AT+CGMM. Nothing on the phone changes.
    /// </summary>
    public static async Task<PhoneIdentity> AskAsync(string stationRoot, string instanceId, CancellationToken ct)
    {
        var phones = (await Task.Run(UsbScanner.Scan, ct).ConfigureAwait(false)).Where(d => d.Phone is not null).ToList();
        var me = phones.FirstOrDefault(d => d.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
        if (me is null) return PhoneIdentity.None("الجوال انفصل. وصّله وجرّب مرة تانية");
        string group = GroupOf(me);
        var rows = phones.Where(d => GroupOf(d) == group).ToList();
        var ports = rows.Select(r => r.ComPort).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        PhoneIdentity? id = null;
        if (me.Phone is { Brand: "Samsung" } && me.Phone.Mode.StartsWith("Download", StringComparison.Ordinal))
        {
            foreach (var p in ports) { id ??= await Task.Run(() => PhoneIdentify.FromDvif(Dvif(p, handshake: true)), ct).ConfigureAwait(false); }
        }
        else
        {
            foreach (var p in ports)
            {
                if (id is not null) break;
                id = await Task.Run(() => PhoneIdentify.FromDevconinfo(At(p, "AT+DEVCONINFO")) ?? PhoneIdentify.FromCgmm(At(p, "AT+CGMM")), ct).ConfigureAwait(false);
            }
        }
        if (id is null)
        {
            // nothing from the phone itself: what the quiet reads know, else why not
            id = await ReadOneAsync(stationRoot, rows, ct).ConfigureAwait(false);
            if (id.Model.Length == 0)
                id = PhoneIdentity.None(ports.Count == 0
                    ? "الجوال ما فتح منفذ مودم (COM) وهو بهالوضع، فما في طريقة أسأله فيها. شوف الموديل على الملصق أو بعلبته"
                    : "الجوال ما ردّ على سؤال الموديل (ممكن تكون الشركة مسكّرة هالمنفذ وهو مقفول، أو برنامج تاني فاتحه). سكّر برامج التفليش وجرّب مرة تانية، أو شوف الملصق");
        }
        if (id.Model.Length > 0) foreach (var r in rows) Cache[r.InstanceId] = id;
        AppLog.Info("قراءة الموديل: " + (id.Model.Length > 0 ? id.Model + " (" + id.Source + ")" : "ما طلع شي"));
        return id;
    }

    /// <summary>
    /// One read-only AT query on a modem port; the answer's lines. The port is held a few seconds at most; when another
    /// program has it open, nothing is read.
    /// </summary>
    private static List<string> At(string comPort, string command)
    {
        var lines = new List<string>();
        if (!IsComName(comPort)) return lines;
        try
        {
            using var sp = new SerialPort(comPort, 115200) { ReadTimeout = 500, WriteTimeout = 1000, DtrEnable = true, RtsEnable = true };
            sp.Open();
            sp.DiscardInBuffer();
            sp.Write(command + "\r");
            var got = new StringBuilder();
            var until = DateTime.UtcNow.AddSeconds(4);
            var buf = new byte[512];
            while (DateTime.UtcNow < until && got.Length < 8192)
            {
                try { int n = sp.Read(buf, 0, buf.Length); got.Append(Encoding.ASCII.GetString(buf, 0, n)); }
                catch (TimeoutException) { }
                string t = got.ToString();
                if (t.Contains("\nOK", StringComparison.Ordinal) || t.Contains("ERROR", StringComparison.Ordinal)) break;
            }
            lines.AddRange(got.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { }
        return lines;
    }

    private static bool IsComName(string p) => p.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && p.Length <= 7 && int.TryParse(p.AsSpan(3), out _);

    /// <summary>
    /// Asks Samsung Download mode for its device info ("DVIF"): a read-only question that changes nothing on the phone.
    /// The port is held for at most a couple of seconds; when Odin or another program has it open, nothing is read.
    /// </summary>
    private static string Dvif(string comPort, bool handshake = false)
    {
        if (!IsComName(comPort)) return string.Empty;
        try
        {
            using var sp = new SerialPort(comPort, 115200) { ReadTimeout = 600, WriteTimeout = 1000, DtrEnable = true, RtsEnable = true };
            sp.Open();
            sp.DiscardInBuffer();
            if (handshake)
            {
                // the greeting Odin itself sends first ("ODIN", answered "LOKE"); some phones only answer DVIF after it
                sp.Write("ODIN");
                var hello = new byte[64];
                try { _ = sp.Read(hello, 0, hello.Length); } catch (TimeoutException) { }
                sp.DiscardInBuffer();
            }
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
        // looked for again while fastboot is missing: the program may have fetched it in the meantime
        if (_tools?.FastbootPath is null) _tools = await AdbClient.LocateAsync(stationRoot, ct).ConfigureAwait(false);
        if (_tools.FastbootPath is null) return string.Empty;
        var r = await ProcessRunner.RunAsync(_tools.FastbootPath, ["-s", serial, "getvar", "product"], TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        return AdbParse.FastbootVars(r.Lines).GetValueOrDefault("product") ?? string.Empty;
    }
}
