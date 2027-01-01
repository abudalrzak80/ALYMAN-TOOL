namespace Alyman.Core.Devices;

/// <summary>The speed a USB device runs at right now (USB_DEVICE_SPEED from the hub, plus SuperSpeedPlus).</summary>
public enum UsbSpeed { Unknown, Low, Full, High, Super, SuperPlus }

/// <summary>What the hub says about one connection. Null fields could not be read.</summary>
/// <param name="ThroughHub">True when the parent is a hub, not the PC's root hub (it may be a hub inside the PC: the front panel often is).</param>
/// <param name="PortUsb3">The port itself can do USB 3.</param>
/// <param name="DeviceUsb3">The device can do USB 3.</param>
public sealed record UsbLinkFacts(UsbSpeed Speed, bool? ThroughHub, bool? PortUsb3, bool? DeviceUsb3)
{
    /// <summary>
    /// Puts a hub's answers together. Its first answer knows no speed above USB 2: whether a device runs at USB 3 stands
    /// only in the flags of the second one.
    /// </summary>
    /// <param name="speed">USB_DEVICE_SPEED of the first answer; null when there was none.</param>
    /// <param name="more">SupportedUsbProtocols and Flags of the second answer; null when there was none.</param>
    /// <param name="otherHalfUsb3">A blue socket is two ports to Windows, one for USB 2 and one for USB 3: whether the other one is that.</param>
    public static UsbLinkFacts From(byte? speed, (uint Protocols, uint Flags)? more, bool? otherHalfUsb3, bool? throughHub)
    {
        var s = speed switch { 0 => UsbSpeed.Low, 1 => UsbSpeed.Full, 2 => UsbSpeed.High, 3 => UsbSpeed.Super, _ => UsbSpeed.Unknown };
        if (more is not var (protocols, flags)) return new(s, throughHub, null, null);
        // 1 runs at SuperSpeed or higher, 2 can do it, 4 runs at SuperSpeedPlus or higher
        if ((flags & 4) != 0) s = UsbSpeed.SuperPlus;
        else if ((flags & 1) != 0) s = UsbSpeed.Super;
        bool fast = s is UsbSpeed.Super or UsbSpeed.SuperPlus;
        return new(s, throughHub, fast || (protocols & 4) != 0 || otherHalfUsb3 == true, fast || (flags & 2) != 0);
    }
}

/// <summary>The verdict shown on a phone's row. Level is ok, info, warn or bad; Advice is empty when there is nothing to do.</summary>
public sealed record LinkVerdict(string Level, string Chip, string Advice);

/// <summary>Judges a phone's USB link: speed, hub, and how often it dropped.</summary>
public static class UsbLinkAdvice
{
    /// <summary>Drops in <see cref="LinkWatch.Window"/> from which the link is called unstable, and bad.</summary>
    public const int WarnDrops = 2, BadDrops = 4;

    public static string SpeedName(UsbSpeed s) => s switch
    {
        UsbSpeed.Low => "USB 1.0",
        UsbSpeed.Full => "USB 1.1",
        UsbSpeed.High => "USB 2.0",
        UsbSpeed.Super => "USB 3",
        UsbSpeed.SuperPlus => "USB 3.1+",
        _ => string.Empty,
    };

    /// <summary>
    /// Phones that run at USB 2.0 (high speed) or more in their normal mode, so a slow link there is the cable's or
    /// the port's fault. Not flash modes (some run at full speed by design), not Unisoc feature phones or MediaTek's
    /// generic VCOM (often full speed), and not a vendor matched by its ID alone that may be a keyboard or a modem.
    /// </summary>
    public static bool ExpectsHighSpeed(PhoneMode? mode) =>
        // a vendor matched by its ID alone with no named mode (Lenovo, Asus, LG…) may well be a keyboard or a dock
        mode is { Service: false, Family: DriverFamily.Samsung or DriverFamily.Adb or DriverFamily.Huawei or DriverFamily.Apple, Mode.Length: > 0 };

    /// <summary>
    /// Device classes a phone maker also sells as peripherals (keyboards, mice, monitors, cameras, audio, printers,
    /// Bluetooth): these are not phones, so they get no cable verdict and the driver guard leaves them alone.
    /// </summary>
    public static bool IsPeripheralClass(string? classGuid) => (classGuid ?? string.Empty).ToLowerInvariant() switch
    {
        "{745a17a0-74d3-11d0-b6fe-00a0c9133f8b}" => true,   // HIDClass
        "{4d36e96b-e325-11ce-bfc1-08002be10318}" => true,   // Keyboard
        "{4d36e96f-e325-11ce-bfc1-08002be10318}" => true,   // Mouse
        "{4d36e96c-e325-11ce-bfc1-08002be10318}" => true,   // Media (audio)
        "{4d36e96e-e325-11ce-bfc1-08002be10318}" => true,   // Monitor
        "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}" => true,   // Bluetooth
        "{4d36e979-e325-11ce-bfc1-08002be10318}" => true,   // Printer
        "{53d29ef7-377c-4d14-864b-eb3a85769359}" => true,   // Biometric
        "{ca3e7ab9-b4c3-4ae6-8251-579ef933890f}" => true,   // Camera
        "{6bdd1fc6-810f-11d0-bec7-08002be2092f}" => true,   // Image (scanners, webcams)
        _ => false,
    };

    /// <param name="expectsHighSpeed">See <see cref="ExpectsHighSpeed"/>: only then is a slow link blamed on the cable.</param>
    /// <param name="drops">Times this phone fell off and came straight back in the last few minutes.</param>
    public static LinkVerdict Judge(UsbLinkFacts? facts, bool expectsHighSpeed, int drops)
    {
        var f = facts ?? new UsbLinkFacts(UsbSpeed.Unknown, null, null, null);
        string chip = SpeedName(f.Speed);
        string hub = f.ThroughHub == true ? " الجوال موصول عبر Hub: وصّله بمنفذ خلفي مباشر بالكمبيوتر." : " جرّب منفذ خلفي مباشر بالكمبيوتر.";
        if (drops >= WarnDrops)
            return new LinkVerdict(drops >= BadDrops ? "bad" : "warn", "وصلة متقطّعة",
                "الجوال فصل ورجع " + drops + " مرات بآخر 3 دقايق لحاله. غالباً الكابل أو المنفذ: بدّل الكابل." + hub);
        if (f.Speed is UsbSpeed.Low or UsbSpeed.Full && expectsHighSpeed)
            return new LinkVerdict("warn", chip + " · بطيئة",
                "الوصلة بطيئة. غالباً الكابل للشحن بس أو تعبان، أو المنفذ ضعيف: بدّل الكابل بكابل بيانات أصلي." + hub);
        if (f.Speed == UsbSpeed.High && f.DeviceUsb3 == true && f.PortUsb3 == true)
            return new LinkVerdict("info", chip, "الجوال والمنفذ بيدعموا USB 3، بس الكابل USB 2. الشغل سليم بس أبطأ؛ كابل USB 3 بيسرّع النسخ والتفليش.");
        if (f.ThroughHub == true)
            return new LinkVerdict("info", chip.Length > 0 ? chip + " · عبر Hub" : "عبر Hub", "إذا صار تقطيع أو ما تعرّف، وصّله بمنفذ خلفي مباشر بالكمبيوتر.");
        return new LinkVerdict(chip.Length > 0 ? "ok" : "plain", chip, string.Empty);
    }

    /// <summary>The phone as a whole, without its interface: "USB\VID_05C6&amp;PID_9008". Null for non-USB devices.</summary>
    public static string? PhoneKey(string? instanceId)
    {
        string? k = Alyman.Core.Drivers.DriverGuard.Key(instanceId);
        return k is null ? null : k[..21];      // "USB\VID_xxxx&PID_yyyy" is 21 characters; "&MI_nn" is dropped
    }

    /// <summary>
    /// A device Windows could not even read: "Unknown USB Device (Device Descriptor Request Failed)", port reset or
    /// set-address failed. Windows names those VID_0000. Almost always the cable or the port.
    /// </summary>
    public static bool IsFailedLink(string? instanceId) =>
        (instanceId ?? string.Empty).StartsWith(@"USB\VID_0000&PID_", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Counts drops: a phone that disappears and is back within <see cref="QuickReturn"/> with exactly the same
/// interfaces is a link that fell off by itself. A new mode is a new USB ID, and switching the phone's USB mode
/// (charging, file transfer, USB debugging) brings it back with other interfaces: neither is counted.
/// </summary>
public sealed class LinkWatch
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan QuickReturn = TimeSpan.FromSeconds(10);

    private Dictionary<string, string> _present = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime At, string Shape)> _gone = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<DateTime>> _drops = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The phone's key and its "shape": the sorted list of its interfaces (MI_00, MI_01 …).</summary>
    private static Dictionary<string, string> Shapes(IEnumerable<string> instanceIds)
    {
        var parts = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in instanceIds)
        {
            if (UsbLinkAdvice.PhoneKey(id) is not { } key) continue;
            string full = Alyman.Core.Drivers.DriverGuard.Key(id)!;
            if (!parts.TryGetValue(key, out var set)) parts[key] = set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(full.Length > key.Length ? full[(key.Length + 1)..] : "-");
        }
        return parts.ToDictionary(p => p.Key, p => string.Join(',', p.Value), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Called at every scan with the instance IDs of the phones (and their interfaces) that are there now.</summary>
    public void Observe(DateTime now, IEnumerable<string> instanceIds)
    {
        ArgumentNullException.ThrowIfNull(instanceIds);
        var cur = Shapes(instanceIds);
        foreach (var (k, shape) in _present) if (!cur.ContainsKey(k)) _gone[k] = (now, shape);
        foreach (var (k, shape) in cur)
        {
            if (_present.ContainsKey(k) || !_gone.Remove(k, out var left)) continue;
            if (now - left.At <= QuickReturn && left.Shape == shape)
            {
                if (!_drops.TryGetValue(k, out var list)) _drops[k] = list = [];
                list.Add(now);
            }
        }
        _present = cur;
        foreach (var k in _gone.Where(g => now - g.Value.At > Window).Select(g => g.Key).ToList()) _gone.Remove(k);
        foreach (var (k, list) in _drops.ToList())
        {
            list.RemoveAll(t => now - t > Window);
            if (list.Count == 0) _drops.Remove(k);
        }
    }

    public int Drops(string key, DateTime now) =>
        _drops.TryGetValue(key, out var list) ? list.Count(t => now - t <= Window) : 0;
}
