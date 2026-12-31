using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Alyman.Core.Drivers;
using Xunit;

namespace Alyman.Core.Tests;

public class DriverPolicyTests
{
    private const string Whcp = "CN=Microsoft Windows Hardware Compatibility Publisher, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private static readonly DateTime Now = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);

    // ---------- a policy file ----------

    /// <summary>Writes a policy the way Windows keeps it, to read it back.</summary>
    private sealed class Writer
    {
        private readonly List<byte> _s = [];
        public Writer Int(uint n) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, n); _s.AddRange(b); return this; }
        public Writer Long(ulong n) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, n); _s.AddRange(b); return this; }
        public Writer Block(byte[] b) { Int((uint)b.Length); _s.AddRange(b); _s.AddRange(new byte[-b.Length & 3]); return this; }
        public Writer Text(string t) => Block(Encoding.Unicode.GetBytes(t)).Int(0);
        public Writer Raw(byte[] b) { _s.AddRange(b); return this; }
        public byte[] Done() => [.. _s];
    }

    private static readonly byte[] CertA = [.. Enumerable.Repeat((byte)0xA1, 20)], CertB = [.. Enumerable.Repeat((byte)0xB2, 32)], CertC = [.. Enumerable.Repeat((byte)0xC3, 20)],
        FileA = [.. Enumerable.Repeat((byte)0xF1, 32)], FileB = [.. Enumerable.Repeat((byte)0xF2, 20)], Usage = [1, 10, 0x2B, 6, 1, 4, 1, 0x82, 0x37, 10, 3];

    private static byte[] Policy(uint options = 0x90850000) => new Writer()
        .Int(9).Raw(new byte[32]).Int(options)
        .Int(1).Int(3).Int(4).Int(2)                                                   // usages, files, signers, scenarios
        .Long((10UL << 48) | (29480UL << 32)).Int(76)
        .Block(Usage)
        .Int(1).Text("").Long(0).Block(FileA)                                          // allowed file
        .Int(0).Text("").Long(0).Block(FileB)                                          // refused file
        .Int(2).Text("mtk.sys").Long(1UL << 48).Block([])                              // only a description
        .Int(1).Int(8).Int(1).Int(0).Text("").Text("").Text("").Int(0)                 // a well-known root with a usage
        .Int(0).Block(CertA).Int(0).Text("").Text("").Text("").Int(0)
        .Int(0).Block(CertB).Int(0).Text("").Text("").Text("").Int(0)
        .Int(0).Block(CertC).Int(0).Text("").Text("Maker Inc.").Text("").Int(1).Int(2)     // one publisher, one file
        .Int(1).Int(1).Int(0)                                                          // who may renew it; who signs its programs
        .Int(131).Int(0).Int(0x800C)
            .Int(3).Int(0).Int(0).Int(1).Int(0).Int(3).Int(0).Int(0).Int(2).Int(0).Int(1)      // three signers, and two file rules
            .Int(0).Int(0).Int(0).Int(0).Int(0).Int(0)
        .Int(12).Int(0).Int(0x800C)
            .Int(1).Int(2).Int(0).Int(0).Int(0).Int(0).Int(0).Int(0).Int(0).Int(0).Int(0)      // programs, not drivers
        .Int(0)
        .Int(2).Text("PolicyInfo").Text("Information").Text("Name").Int(3).Text("Test").Text("a").Text("b").Text("c").Int(0).Int(1)
        .Int(3)
            .Long(ulong.MaxValue).Int(0).Long(0).Int(1).Text("app").Long(2UL << 48).Int(0)
            .Long(0).Long(0).Long(0).Long(0)
        .Int(4)
            .Text("").Text("").Text("").Text("").Text("").Text("").Text("mtk").Text("MediaTek driver").Text("Preloader")
        .Int(5)
        .Done();

    private static byte[] Signed(byte[] policy)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        {
            w.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
            using (w.PushSequence())
            {
                w.WriteInteger(1);
                using (w.PushSetOf()) { }
                using (w.PushSequence())
                {
                    w.WriteObjectIdentifier("1.3.6.1.4.1.311.79.1");
                    using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0))) w.WriteOctetString(policy);
                }
            }
        }
        return w.Encode();
    }

    [Fact]
    public void A_policy_file_is_read_to_the_end_signed_or_not()
    {
        foreach (var bytes in new[] { Policy(), Signed(Policy()) })
        {
            var p = CodePolicyFile.Read(bytes);
            Assert.True(p.Audit);
            Assert.Equal("10.29480.0.0", p.Version);
            Assert.Equal((3, 4, 2), (p.Files.Count, p.Signers.Count, p.Scenarios.Count));
            Assert.Equal("Maker Inc.", p.Signers[3].Publisher);
            Assert.Equal([2], p.Signers[3].Files);
            Assert.Equal(("mtk.sys", "1.0.0.0", "2.0.0.0", "MediaTek driver"), (p.Files[2].FileName, CodePolicyFile.VersionText(p.Files[2].From), CodePolicyFile.VersionText(p.Files[2].To), p.Files[2].Description));
            Assert.Equal([0, 1, 3], p.Scenarios[0].Allowed.Select(a => a.Signer));
        }
        Assert.False(CodePolicyFile.Read(Policy(0x90800000)).Audit);
    }

    [Fact]
    public void A_file_that_is_cut_off_or_something_else_is_refused_and_never_guessed()
    {
        var whole = Policy();
        for (int cut = 0; cut < whole.Length - 4; cut += 3)
            Assert.Throws<FormatException>(() => CodePolicyFile.Read(whole.AsMemory(0, cut)));
        Assert.Throws<FormatException>(() => CodePolicyFile.Read(new byte[500]));
        Assert.Throws<FormatException>(() => CodePolicyFile.Read(Enumerable.Repeat((byte)0xFF, 500).ToArray()));
        var signed = Signed(whole);
        Assert.Throws<FormatException>(() => CodePolicyFile.Read(signed.AsMemory(0, 200)));
        signed[10] ^= 0x55;
        Assert.Throws<FormatException>(() => CodePolicyFile.Read(signed));
    }

    [Fact]
    public void The_list_takes_what_drivers_may_have_and_nothing_that_is_for_programs()
    {
        var list = DriverAllowList.From(CodePolicyFile.Read(Policy()));
        Assert.True(list.OfThisWindows);
        string a = Convert.ToHexString(CertA), b = Convert.ToHexString(CertB), c = Convert.ToHexString(CertC), fa = Convert.ToHexString(FileA), fb = Convert.ToHexString(FileB);
        Assert.Equal(ListAnswer.Yes, list.Accepts(["00", a], []));
        Assert.Equal(ListAnswer.No, list.Accepts([b], []));                 // only for programs
        Assert.Equal(ListAnswer.Perhaps, list.Accepts([c], []));            // only one publisher and file: not certain
        Assert.Equal(ListAnswer.Yes, list.Accepts([], [fa.ToLowerInvariant()]));
        Assert.Equal(ListAnswer.No, list.Accepts([], [fb]));                // a refused file is not an accepted one
        Assert.Equal(ListAnswer.No, list.Accepts([], []));
    }

    [Fact]
    public void The_list_that_comes_with_the_program_is_whole()
    {
        var own = DriverAllowList.Shipped;
        Assert.False(own.OfThisWindows);
        Assert.True(own.Certificates > 600 && own.Files > 1100);
        Assert.StartsWith("10.", own.Version, StringComparison.Ordinal);
        Assert.Equal(10, own.Day.Length);
        Assert.All(own.Lines(), l => Assert.Matches("^[CF] ([0-9A-F]{40}|[0-9A-F]{64}|[0-9A-F]{96})$", l));
        // libusb0.sys of libusb-win32 1.2.6.0, which many flashing tools carry: a real Windows 2025 loaded it without a word
        Assert.Equal(ListAnswer.Yes, own.Accepts([], ["28557E165583BB28B7CBC08BC8880633365A484E"]));
        Assert.Equal(own.Certificates + own.Files, DriverAllowList.Parse(string.Join('\n', own.Lines())) is { } again ? again.Certificates + again.Files : 0);
    }

    // ---------- a driver file and its signatures ----------

    private static X509Certificate2 Make(string name, X509Certificate2? by, bool authority)
    {
        using var key = RSA.Create(2048);
        var r = new CertificateRequest(name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        r.CertificateExtensions.Add(new X509BasicConstraintsExtension(authority, false, 0, true));
        var from = new DateTimeOffset(2014, 1, 1, 0, 0, 0, TimeSpan.Zero);
        if (by is null) return r.CreateSelfSigned(from, from.AddYears(20));
        using var one = r.Create(by, from.AddDays(1), from.AddYears(10), RandomNumberGenerator.GetBytes(12) is var s && (s[0] &= 0x7F) >= 0 ? s : s);
        return one.CopyWithPrivateKey(key);
    }

    private static string Print(X509Certificate2 c) => Convert.ToHexString(SHA256.HashData(new AsnReader(c.RawData, AsnEncodingRules.DER).ReadSequence().ReadEncodedValue().Span));

    private static byte[] Signature(string content, byte[] digest, X509Certificate2 signer, X509Certificate2[] bag, byte[]? second = null)
    {
        var zero = new Asn1Tag(TagClass.ContextSpecific, 0);
        var w = new AsnWriter(AsnEncodingRules.BER);
        using (w.PushSequence())
        {
            w.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (w.PushSequence(zero))
            using (w.PushSequence())
            {
                w.WriteInteger(1);
                using (w.PushSetOf()) using (w.PushSequence()) w.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                using (w.PushSequence())
                {
                    w.WriteObjectIdentifier(content);
                    using (w.PushSequence(zero))
                    using (w.PushSequence())
                    {
                        using (w.PushSequence()) w.WriteObjectIdentifier("1.3.6.1.4.1.311.2.1.15");
                        using (w.PushSequence())
                        {
                            using (w.PushSequence()) w.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                            w.WriteOctetString(digest);
                        }
                    }
                }
                using (w.PushSetOf(zero)) foreach (var c in bag) w.WriteEncodedValue(c.RawData);
                using (w.PushSetOf())
                using (w.PushSequence())
                {
                    w.WriteInteger(1);
                    using (w.PushSequence())
                    {
                        w.WriteEncodedValue(signer.IssuerName.RawData);
                        w.WriteInteger(signer.SerialNumberBytes.Span);
                    }
                    using (w.PushSequence()) w.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                    using (w.PushSetOf(zero)) using (w.PushSequence()) w.WriteObjectIdentifier("1.2.840.113549.1.9.3");
                    using (w.PushSequence()) w.WriteObjectIdentifier("1.2.840.113549.1.1.1");
                    w.WriteOctetString(new byte[256]);
                    if (second is not null)
                        using (w.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 1)))
                        using (w.PushSequence())
                        {
                            w.WriteObjectIdentifier("1.3.6.1.4.1.311.2.4.1");
                            using (w.PushSetOf()) w.WriteEncodedValue(second);
                        }
                }
            }
        }
        return w.Encode();
    }

    /// <summary>A small driver file: enough of a header for Windows, some code, and the signatures at the end.</summary>
    private static byte[] Driver(bool wide, Func<byte[], byte[][]> sign)
    {
        const int pe = 0x80, end = 0x600;
        byte[] d = new byte[end];
        RandomNumberGenerator.Fill(d.AsSpan(0x200));
        d.AsSpan(0, 0x200).Clear();
        d[0] = (byte)'M'; d[1] = (byte)'Z'; d[0x3C] = pe;
        d[pe] = (byte)'P'; d[pe + 1] = (byte)'E';
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(pe + 4), (ushort)(wide ? 0x8664 : 0x14C));
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(pe + 24), (ushort)(wide ? 0x20B : 0x10B));
        int entry = pe + 24 + (wide ? 112 : 96) + 32;
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(d.AsSpan(0, pe + 24 + 64)); h.AppendData(d.AsSpan(pe + 24 + 68, entry - pe - 24 - 68)); h.AppendData(d.AsSpan(entry + 8));
        var all = new MemoryStream();
        foreach (var s in sign(h.GetHashAndReset()))
        {
            byte[] head = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(head, 8 + s.Length);
            head[4] = 0; head[5] = 2; head[6] = 2;
            all.Write(head); all.Write(s); all.Write(new byte[-(8 + s.Length) & 7]);
        }
        if (all.Length == 0) return d;
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(entry), end);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(entry + 4), (int)all.Length);
        d[pe + 24 + 64] = 0x77;                 // the checksum is written last and does not count
        return [.. d, .. all.ToArray()];
    }

    private const string Spc = "1.3.6.1.4.1.311.2.1.4";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_driver_file_shows_its_fingerprint_and_who_signed_it(bool wide)
    {
        using var root = Make("CN=Old Root", null, true);
        using var maker = Make("CN=\"MediaTek, Inc.\", O=MediaTek", root, false);
        using var other = Make("CN=Time Stamping", root, false);
        byte[] hash = [];
        var file = Driver(wide, d => { hash = d; return [Signature(Spc, d, maker, [other, root, maker])]; });
        var image = SignedImage.Read(file)!;
        Assert.Equal(wide, image.Machine == SignedImage.Amd64);
        Assert.Equal(Convert.ToHexString(hash), image.Sha256);
        var s = Assert.Single(image.Signatures);
        Assert.Equal("MediaTek, Inc.", DriverPolicy.CommonName(s.Signer));
        Assert.Contains(Print(maker), s.Chain);
        Assert.Contains(Print(root), s.Chain);
        Assert.DoesNotContain(Print(other), s.Chain);           // came along, but signed nothing here
        Assert.Equal(6, s.Chain.Count);

        file[0x300] ^= 1;                                        // changed after it was signed
        Assert.Empty(SignedImage.Read(file)!.Signatures);
    }

    [Fact]
    public void Every_signature_of_a_file_counts_a_second_one_inside_the_first_too()
    {
        using var root = Make("CN=Old Root", null, true);
        using var maker = Make("CN=Maker", root, false);
        using var microsoft = Make(Whcp, root, false);
        var inside = SignedImage.Read(Driver(true, d => [Signature(Spc, d, maker, [maker], Signature(Spc, d, microsoft, [microsoft]))]))!;
        Assert.Equal(["Maker", "Microsoft Windows Hardware Compatibility Publisher"], inside.Signatures.Select(s => DriverPolicy.CommonName(s.Signer)).Order());
        var beside = SignedImage.Read(Driver(true, d => [Signature(Spc, d, maker, [maker]), Signature(Spc, d, microsoft, [microsoft])]))!;
        Assert.Equal(2, beside.Signatures.Count);
        Assert.Equal(DriverFate.Microsoft, DriverPolicy.Judge(null, inside, DriverAllowList.Shipped));
        Assert.Empty(SignedImage.Read(Driver(true, _ => []))!.Signatures);
    }

    [Fact]
    public void Things_that_are_no_driver_or_a_broken_one_never_throw()
    {
        Assert.Null(SignedImage.Read(Array.Empty<byte>()));
        Assert.Null(SignedImage.Read(new byte[4000]));
        using var root = Make("CN=Old Root", null, true);
        var good = Driver(true, d => [Signature(Spc, d, root, [root])]);
        for (int cut = 0; cut < good.Length; cut += 97) _ = SignedImage.Read(good.AsMemory(0, cut));
        var random = new Random(7);
        for (int i = 0; i < 400; i++)
        {
            var bad = (byte[])good.Clone();
            for (int k = 0; k < 4; k++) bad[random.Next(2) == 0 ? random.Next(0x200) : random.Next(0x600, bad.Length)] = (byte)random.Next(256);
            _ = SignedImage.Read(bad);
        }
        Assert.Null(SignedImage.ReadCatalog(new byte[] { 0x30, 0x80, 1, 2, 3 }));
        var cat = SignedImage.ReadCatalog(Signature("1.3.6.1.4.1.311.10.1", new byte[32], root, [root]))!;
        Assert.Equal("CN=Old Root", cat.Signer);
    }

    // ---------- judging ----------

    private static SignedImage File(string hash, params CodeSignature[] signatures) => new(SignedImage.Amd64, new string('0', 40), hash, signatures);

    [Fact]
    public void Each_driver_gets_the_fate_its_signature_gives_it()
    {
        var list = DriverAllowList.Parse("version 1\nread 2026-12-29\nC AAAA\nF BBBB");
        var mtk = new CodeSignature("CN=MediaTek Inc.", ["1111"]);
        var listed = new CodeSignature("CN=Travis Lee Robinson", ["2222", "AAAA"]);
        var whcp = new CodeSignature(Whcp, ["3333"]);
        Assert.Equal(DriverFate.Microsoft, DriverPolicy.Judge(whcp, null, list));
        Assert.Equal(DriverFate.Microsoft, DriverPolicy.Judge(mtk, File("CC", mtk, whcp), list));       // Microsoft signed the file itself
        Assert.Equal(DriverFate.WillStop, DriverPolicy.Judge(mtk, File("CC", mtk), list));
        Assert.Equal(DriverFate.Listed, DriverPolicy.Judge(mtk, File("BBBB", mtk), list));
        Assert.Equal(DriverFate.Listed, DriverPolicy.Judge(listed, File("CC"), list));
        Assert.Equal(DriverFate.Unread, DriverPolicy.Judge(mtk, null, list));
        Assert.Equal(DriverFate.NotSigned, DriverPolicy.Judge(null, File("CC"), list));
        Assert.Equal(DriverFate.WillStop, DriverPolicy.Worst([DriverFate.Microsoft, DriverFate.WillStop, DriverFate.Listed]));
        Assert.Equal(DriverFate.Windows, DriverPolicy.Worst([]));
    }

    private static PolicyDriver Drv(string published, string provider, DriverFate fate, string[]? ids = null, string hash = "", bool phone = true) =>
        new(published, provider, "1.0", "Ports (COM)", phone, ["x.sys"], provider, fate, ids ?? [], hash.Length > 0 ? [hash] : []);

    private static string Hash(char c) => new(c, 64);

    [Fact]
    public void A_replacement_is_a_package_that_stays_and_names_the_same_phone_modes()
    {
        var all = DriverPolicy.WithReplacements(
        [
            Drv("oem1.inf", "Spreadtrum", DriverFate.WillStop, [@"USB\VID_1782&PID_4D00&REV_0100", @"USB\Vid_1782&Pid_4d00", @"USB\VID_0E8D&PID_0003"]),
            Drv("oem2.inf", "UNISOC", DriverFate.Microsoft, [@"USB\VID_1782&PID_4D00"]),
            Drv("oem3.inf", "Other old", DriverFate.WillStop, [@"USB\VID_0E8D&PID_0003"]),
            Drv("oem4.inf", "Dongle", DriverFate.WillStop, [@"ROOT\Dongle"], phone: false),
        ]);
        Assert.Equal("oem2.inf (UNISOC 1.0)", all[0].Replacement);
        Assert.Equal(1, all[0].Covered);
        Assert.Equal([@"USB\VID_0E8D&PID_0003"], all[0].Missing);                 // the other old one is no replacement
        Assert.Equal((string.Empty, 1), (all[2].Replacement, all[2].Missing.Count));
        Assert.Empty(all[3].Missing);
        Assert.Same(all[1].Ids, all[1].Ids);
    }

    // ---------- what Windows says ----------

    [Theory]
    [InlineData(19044, "", PolicyMode.NotHere)]
    [InlineData(22631, "", PolicyMode.NotHere)]
    [InlineData(26100, "", PolicyMode.NotYet)]
    [InlineData(26100, DriverPolicy.AuditId, PolicyMode.Evaluation)]
    [InlineData(26200, DriverPolicy.EnforceId, PolicyMode.Enforced)]
    public void The_mode_comes_from_the_policies_at_work(int build, string active, PolicyMode mode) => Assert.Equal(mode, DriverPolicy.Mode(build, [active.ToUpperInvariant()]));

    [Fact]
    public void CiTool_tells_which_policies_are_at_work()
    {
        const string json = """
            {"Policies":[{"PolicyID":"784c4414-79f4-4c32-a6a5-f0fb42a51d0d","FriendlyName":"Microsoft Windows Cross Certificates for Code Integrity Exceptions Policy","IsSystemPolicy":true,"IsOnDisk":true,"IsEnforced":true,"IsAuthorized":true,"PolicyOptions":["Enabled:Audit Mode"]},
            {"PolicyID":"{5951A96A-E0B5-4D3D-8FB8-3E5B61030784}","IsEnforced":false},{"PolicyID":3,"IsEnforced":true}],"OperationResult":0}
            """;
        Assert.Equal([DriverPolicy.AuditId], DriverPolicy.ActivePolicies(json)!);
        Assert.Null(DriverPolicy.ActivePolicies("Press Enter to Continue"));
        Assert.Null(DriverPolicy.ActivePolicies("[]"));
    }

    private static string Event(string id, string policy, string file, string hash, string at = "2026-12-29T14:23:29.0588556Z") =>
        "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Microsoft-Windows-CodeIntegrity' Guid='{4ee76bd8-3cf4-44a0-a0ac-3937643e37a3}'/><EventID>" + id
        + "</EventID><Version>5</Version><TimeCreated SystemTime='" + at + "'/><Computer>PC</Computer></System><EventData><Data Name='FileNameLength'>63</Data><Data Name='File Name'>" + file
        + "</Data><Data Name='Process Name'>System</Data><Data Name='SHA1 Hash'>4FA3</Data><Data Name='SHA256 Hash'>" + hash + "</Data><Data Name='FileDescription'>USBPcap Driver</Data><Data Name='ProductName'>USBPcap &amp; Sniffer</Data><Data Name='PolicyGUID'>{"
        + policy + "}</Data></EventData></Event>";

    [Fact]
    public void Windows_own_record_of_a_driver_is_understood_and_other_policies_are_left_out()
    {
        var e = DriverPolicy.Event(Event("3076", DriverPolicy.AuditId, @"\Device\HarddiskVolume3\Windows\System32\drivers\alyman-new.sys", "47508fcf"))!;
        Assert.Equal(("alyman-new.sys", "47508FCF", "USBPcap & Sniffer", false), (e.File, e.Hash, e.Product, e.Stopped));
        Assert.Equal(new DateTime(2026, 12, 29, 14, 23, 29, DateTimeKind.Utc), e.At, TimeSpan.FromSeconds(1));
        Assert.True(DriverPolicy.Event(Event("3077", DriverPolicy.EnforceId.ToUpperInvariant(), "a.sys", "1"))!.Stopped);
        Assert.Null(DriverPolicy.Event(Event("3077", "d2bda982-ccf6-4344-ac5b-0b44427b6816", "a.sys", "1")));       // the list of vulnerable drivers
        Assert.Null(DriverPolicy.Event(Event("3089", DriverPolicy.AuditId, "a.sys", "1")));
        Assert.Null(DriverPolicy.Event("<Event>"));
        Assert.Null(DriverPolicy.Event("<!DOCTYPE a [<!ENTITY x 'y'>]><Event/>"));
    }

    [Fact]
    public void What_Windows_wrote_stays_when_its_log_rolls_over_and_survives_the_file()
    {
        var at = Now.AddDays(-3);
        var m = DriverPolicy.Learn(PolicyMemory.Empty, PolicyMode.Evaluation, [new(at, "a.sys", Hash('A'), "Tool", false)], Now);
        Assert.Equal(("Evaluation", Now), (m.Mode, m.Since));
        Assert.Same(m, DriverPolicy.Learn(m, PolicyMode.Evaluation, [new(at, "a.sys", Hash('A'), "Tool", false)], Now.AddDays(1)));       // nothing new
        m = DriverPolicy.Learn(m, PolicyMode.Enforced, [new(Now, "a.sys", Hash('a'), "Tool", true)], Now.AddDays(2));
        var one = Assert.Single(m.Seen);
        Assert.Equal((at, Now, true), (one.First, one.Last, one.Stopped));
        Assert.Equal(Now.AddDays(2), m.Since);
        string json = DriverPolicy.Serialize(m);
        Assert.True(DriverPolicy.IsGood(json));
        Assert.Equal(json, DriverPolicy.Serialize(DriverPolicy.Parse(json)));
        Assert.False(DriverPolicy.IsGood("{}"));
        Assert.Equal(PolicyMemory.Empty, DriverPolicy.Parse("""{"Mode":null}"""));
        Assert.Empty(DriverPolicy.Parse("""{"Mode":"Enforced","Since":"2026-01-01T00:00:00Z","Seen":[null,{"File":null}],"Told":[null]}""").Seen);
    }

    [Fact]
    public void Windows_record_wins_over_the_list_unless_the_list_is_newer()
    {
        var seen = new[] { new PolicySeen("x.sys", Hash('A'), "Tool", Now, Now, false) };
        Assert.Equal(DriverFate.WillStop, DriverPolicy.WithRecord(Drv("oem1.inf", "M", DriverFate.Listed, hash: Hash('A')), seen, Now.AddDays(-1)).Fate);
        Assert.Equal(DriverFate.Listed, DriverPolicy.WithRecord(Drv("oem1.inf", "M", DriverFate.Listed, hash: Hash('A')), seen, Now.AddDays(1)).Fate);
        Assert.Equal(DriverFate.Stopped, DriverPolicy.WithRecord(Drv("oem1.inf", "M", DriverFate.WillStop, hash: Hash('A')), [seen[0] with { Stopped = true }], null).Fate);
        Assert.False(DriverPolicy.WithRecord(Drv("oem1.inf", "M", DriverFate.WillStop, hash: Hash('B')), seen, null).Recorded);
    }

    [Fact]
    public void What_was_learned_on_another_Windows_is_left_behind()
    {
        var m = DriverPolicy.Learn(PolicyMemory.Empty, PolicyMode.Evaluation, [new(Now, "a.sys", Hash('A'), "Tool", false)], Now, "one") with { Told = ["risk|x"] };
        Assert.Same(m, DriverPolicy.Learn(m, PolicyMode.Evaluation, [], Now.AddDays(1), "one"));
        var fresh = DriverPolicy.Learn(DriverPolicy.Parse(DriverPolicy.Serialize(m)), PolicyMode.Evaluation, [], Now.AddDays(40), "two");
        Assert.Equal(("two", Now.AddDays(40), 0, 0), (fresh.Windows, fresh.Since, fresh.Seen.Count, fresh.Told.Count));
    }

    [Fact]
    public void A_driver_a_tool_takes_out_again_when_it_ends_is_not_forgotten()
    {
        var m = DriverPolicy.Learn(PolicyMemory.Empty, PolicyMode.Evaluation, [new(Now, "boxtmp.sys", Hash('A'), "Box Tool", false), new(Now, "known.sys", Hash('B'), "", false), new(Now.AddDays(-90), "old.sys", Hash('C'), "Old", false)], Now);
        PolicyDriver[] d = [Drv("oem1.inf", "M", DriverFate.WillStop, hash: Hash('B'))];
        var all = DriverPolicy.WithPassing(d, m.Seen, DriverAllowList.Shipped, Now);
        Assert.Equal(["M", "Box Tool"], all.Select(x => x.Name));
        Assert.True(all[1] is { Risk: true, Recorded: true, Loose: true, Phone: false });
        Assert.Contains("Box Tool", DriverPolicy.Alarm(m, PolicyMode.Evaluation, Now, all, Now)!.Text, StringComparison.Ordinal);
        Assert.Same(d, DriverPolicy.WithPassing(d, m.Seen, DriverAllowList.Parse("F " + Hash('A')), Now));      // Microsoft put it on the list since
    }

    [Fact]
    public void Before_a_format_the_ones_without_a_replacement_are_named()
    {
        var old = Drv("oem1.inf", "MediaTek", DriverFate.WillStop, hash: Hash('A'));
        Assert.Equal(Alyman.Core.Pc.Readiness.Ok, Alyman.Core.Pc.FormatPlan.OldDrivers([Drv("oem2.inf", "Samsung", DriverFate.Microsoft)]).Level);
        var row = Alyman.Core.Pc.FormatPlan.OldDrivers([old]);
        Assert.Equal(Alyman.Core.Pc.Readiness.Info, row.Level);
        Assert.Contains("MediaTek", row.Detail, StringComparison.Ordinal);
        Assert.Equal(Alyman.Core.Pc.Readiness.Ok, Alyman.Core.Pc.FormatPlan.OldDrivers([old with { Replacement = "oem9.inf" }]).Level);
    }

    [Fact]
    public void The_first_page_speaks_up_only_when_time_runs_out()
    {
        PolicyDriver[] d = [Drv("oem1.inf", "MediaTek", DriverFate.WillStop, hash: Hash('A'))];
        var m = PolicyMemory.Empty with { Since = Now.AddDays(-5) };
        Assert.Empty(DriverPolicy.Notice(PolicyMode.NotHere, null, m, d, Now));
        Assert.Empty(DriverPolicy.Notice(PolicyMode.Evaluation, null, m, d, Now));
        Assert.Contains("MediaTek", DriverPolicy.Notice(PolicyMode.Evaluation, Now.AddDays(-21), m, d, Now), StringComparison.Ordinal);
        Assert.Contains("MediaTek", DriverPolicy.Notice(PolicyMode.Enforced, null, m, d, Now), StringComparison.Ordinal);
        Assert.Empty(DriverPolicy.Notice(PolicyMode.Enforced, null, m, [d[0] with { Replacement = "oem9.inf" }], Now));
        Assert.Contains("MediaTek (x.sys)", DriverPolicy.Fact(PolicyMode.NotHere, d), StringComparison.Ordinal);
        Assert.Empty(DriverPolicy.Fact(PolicyMode.Enforced, []));
        var open = d[0] with { Missing = [@"USB\VID_0E8D&PID_0003"] };
        Assert.Equal((true, false, false, false), (open.Open, d[0].Open, (open with { Phone = false }).Open, (open with { Fate = DriverFate.Listed }).Open));
    }

    // ---------- the alarm ----------

    [Fact]
    public void Each_new_driver_at_risk_is_told_once_and_never_on_windows_10()
    {
        PolicyDriver[] d = [Drv("oem1.inf", "MediaTek", DriverFate.WillStop, hash: Hash('A')), Drv("oem2.inf", "Samsung", DriverFate.Microsoft, hash: Hash('B'))];
        var m = DriverPolicy.Learn(PolicyMemory.Empty, PolicyMode.Evaluation, [], Now);
        Assert.Null(DriverPolicy.Alarm(m, PolicyMode.NotHere, null, d, Now));
        var a = DriverPolicy.Alarm(m, PolicyMode.Evaluation, Now, d, Now)!;
        Assert.Contains("MediaTek", a.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Samsung", a.Text, StringComparison.Ordinal);
        Assert.Null(DriverPolicy.Alarm(a.After, PolicyMode.Evaluation, Now, d, Now.AddDays(1)));
        d[0] = d[0] with { Published = "oem99.inf" };                         // Windows numbered it again: still the same driver
        Assert.Null(DriverPolicy.Alarm(a.After, PolicyMode.Evaluation, Now, d, Now.AddDays(1)));
        var more = DriverPolicy.Alarm(a.After, PolicyMode.Evaluation, Now, [.. d, Drv("oem5.inf", "SPRD", DriverFate.WillStop, hash: Hash('C'))], Now)!;
        Assert.Contains("SPRD", more.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("MediaTek", more.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stopped_driver_comes_first_and_says_which_one()
    {
        var m = DriverPolicy.Learn(PolicyMemory.Empty, PolicyMode.Enforced, [new(Now, "usb2ser.sys", Hash('A'), "VCOM", true), new(Now, "dongle.sys", Hash('D'), "Box Dongle", true)], Now);
        PolicyDriver[] d = [Drv("oem1.inf", "MediaTek", DriverFate.Stopped, hash: Hash('A')), Drv("oem3.inf", "SPRD", DriverFate.WillStop, hash: Hash('C'))];
        var first = DriverPolicy.Alarm(m, PolicyMode.Enforced, null, d, Now)!;
        Assert.Contains("MediaTek", first.Text, StringComparison.Ordinal);
        Assert.Contains("Box Dongle", first.Text, StringComparison.Ordinal);
        var second = DriverPolicy.Alarm(first.After, PolicyMode.Enforced, null, d, Now)!;
        Assert.Contains("تفعّلت", second.Title, StringComparison.Ordinal);
        Assert.Contains("SPRD", second.Text, StringComparison.Ordinal);
        Assert.Null(DriverPolicy.Alarm(second.After, PolicyMode.Enforced, null, d, Now.AddDays(30)));
    }

    [Fact]
    public void Near_the_end_it_reminds_once_a_week_while_a_replacement_is_missing()
    {
        var began = Now.AddDays(-25);
        PolicyDriver[] d = [Drv("oem1.inf", "MediaTek", DriverFate.WillStop, hash: Hash('A'))];
        var m = DriverPolicy.Learn(PolicyMemory.Empty, PolicyMode.Evaluation, [], began) with { Told = ["risk|" + Hash('A')] };
        Assert.Null(DriverPolicy.Alarm(m, PolicyMode.Evaluation, Now.AddDays(-10), d, Now));                 // plenty of time
        var a = DriverPolicy.Alarm(m, PolicyMode.Evaluation, began, d, Now)!;
        Assert.Contains("تذكير", a.Title, StringComparison.Ordinal);
        Assert.Null(DriverPolicy.Alarm(a.After, PolicyMode.Evaluation, began, d, Now.AddDays(6)));
        Assert.NotNull(DriverPolicy.Alarm(a.After, PolicyMode.Evaluation, began, d, Now.AddDays(8)));
        Assert.Null(DriverPolicy.Alarm(m, PolicyMode.Evaluation, began, [d[0] with { Replacement = "oem2.inf" }], Now));       // covered
        Assert.Null(DriverPolicy.Alarm(m, PolicyMode.Evaluation, began, [d[0] with { Phone = false }], Now));                 // a printer is not worth a reminder
    }

    [Fact]
    public void The_first_possible_day_follows_the_last_old_driver()
    {
        var began = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(began.AddDays(30), DriverPolicy.Earliest(began, []));
        Assert.Equal(began.AddDays(30), DriverPolicy.Earliest(began, [new("a", "", "", began, began.AddDays(5), false)]));
        Assert.Equal(began.AddDays(29).AddHours(250), DriverPolicy.Earliest(began, [new("a", "", "", began, began.AddDays(29), false)]));
    }

    [Fact]
    public void The_words_fit_the_windows()
    {
        var m = PolicyMemory.Empty with { Since = Now };
        Assert.Contains("ويندوز 11", DriverPolicy.Say(PolicyMode.NotHere, null, m, Now).Words, StringComparison.Ordinal);
        Assert.Contains("مو قبل", DriverPolicy.Say(PolicyMode.Evaluation, Now.AddDays(-2), m, Now).Words, StringComparison.Ordinal);
        Assert.Contains("بأي وقت", DriverPolicy.Say(PolicyMode.Evaluation, Now.AddDays(-60), m, Now).Words, StringComparison.Ordinal);
        Assert.Equal("بيوقف على ويندوز 11", DriverPolicy.Word(DriverFate.WillStop, PolicyMode.NotHere));
        Assert.Equal("MediaTek Inc.", DriverPolicy.CommonName("CN=MediaTek Inc., O=MediaTek Inc., C=TW"));
        Assert.Equal("مش اسم", DriverPolicy.CommonName("مش اسم"));
        Assert.Equal("usb2ser.sys", DriverPolicy.Leaf(@"%12%\usb2ser.sys"));
    }

    [Theory]
    [InlineData(@"\SystemRoot\System32\drivers\a.sys", @"C:\Windows\System32\drivers\a.sys")]
    [InlineData(@"system32\DRIVERS\a.sys", @"C:\Windows\system32\DRIVERS\a.sys")]
    [InlineData(@"\??\D:\Tools\Box\a.sys", @"D:\Tools\Box\a.sys")]
    [InlineData("\"C:\\Program Files\\X\\a.sys\"", @"C:\Program Files\X\a.sys")]
    [InlineData("%SystemRoot%\\System32\\a.sys", @"C:\Windows\System32\a.sys")]
    [InlineData(@"\Device\Something", null)]
    [InlineData(@"\\server\share\a.sys", null)]
    [InlineData("", @"C:\Windows\System32\drivers\usbfilter.sys")]
    public void The_file_of_a_driver_service_is_found(string image, string? file) => Assert.Equal(file, DriverPolicy.ServicePath(image, @"C:\Windows", "usbfilter"));

    [Fact]
    public void A_signature_of_Microsoft_itself_is_not_an_old_maker()
    {
        var own = new CodeSignature("CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", ["9"]);
        Assert.Equal(DriverFate.Microsoft, DriverPolicy.Judge(null, File("CC", own), DriverAllowList.Shipped));
        Assert.False(DriverPolicy.IsMicrosofts("CN=Microsoft Fan, O=Somebody"));
        Assert.False(DriverPolicy.IsMicrosofts("CN=\"x, O=Microsoft Corporation\", O=Somebody"));
    }
}
