using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Text;

namespace Alyman.Core.Drivers;

/// <summary>What a rule about files says: forbidden, allowed, or only a description that a signer's rule points to.</summary>
public enum PolicyFileKind { Deny = 0, Allow = 1, Attribute = 2 }

/// <summary>One rule about a file. Versions are kept as one number (major.minor.build.revision, 16 bits each).</summary>
public sealed record PolicyFileRule(PolicyFileKind Kind, string FileName, ulong From, ulong To, string Hash, string InternalName, string Description, string Product);

/// <summary>One accepted (or refused) signature: whose certificate is in the chain, and for which files.</summary>
/// <param name="Root">The fingerprint (hex) of the signed part of a certificate in the chain; for a well-known root, its number.</param>
/// <param name="Usages">Key usages the leaf certificate must have (hex); empty when any will do.</param>
/// <param name="Publisher">The leaf certificate's common name; empty when any will do.</param>
/// <param name="Files">Which of the policy's file rules narrow this signature; empty when it covers every file.</param>
public sealed record PolicySigner(bool WellKnown, string Root, IReadOnlyList<string> Usages, string Issuer, string Publisher, string Oem, IReadOnlyList<int> Files);

/// <summary>A signature as a scenario uses it, with the file rules that are taken out of it.</summary>
public sealed record PolicySignerUse(int Signer, IReadOnlyList<int> Except);

/// <summary>What is accepted for one kind of code (131: drivers in the kernel, 12: programs).</summary>
public sealed record PolicyScenario(int Value, IReadOnlyList<PolicySignerUse> Allowed, IReadOnlyList<PolicySignerUse> Denied, IReadOnlyList<int> Files);

/// <summary>
/// A Windows code integrity policy, read from the file Windows itself uses (System32\CodeIntegrity\CiPolicies\Active\{…}.cip).
/// Only read: nothing here writes, changes or replaces a policy. The format is not documented by Microsoft; anything
/// that does not fit is refused with <see cref="FormatException"/>, never guessed.
/// </summary>
public sealed record CodePolicyFile(int Format, uint Options, string Version, IReadOnlyList<PolicyFileRule> Files, IReadOnlyList<PolicySigner> Signers, IReadOnlyList<PolicyScenario> Scenarios)
{
    /// <summary>Drivers that run in the kernel.</summary>
    public const int Kernel = 131;
    private const uint AuditBit = 0x00010000;
    private const int MostRules = 200_000;

    /// <summary>Only records what it would stop.</summary>
    public bool Audit => (Options & AuditBit) != 0;

    public static CodePolicyFile Read(ReadOnlyMemory<byte> file)
    {
        try { return Parse(Unwrap(file)); }
        catch (Exception e) when (e is AsnContentException or ArgumentException or OverflowException or IndexOutOfRangeException)
        { throw new FormatException("ليس ملف سياسة مفهوم", e); }
    }

    /// <summary>The policy inside Microsoft's signature (PKCS#7); a file without a signature is the policy itself.</summary>
    private static ReadOnlyMemory<byte> Unwrap(ReadOnlyMemory<byte> file)
    {
        if (file.Length < 64) throw new FormatException("ملف قصير");
        if (file.Span[0] != 0x30) return file;
        var signed = new AsnReader(file, AsnEncodingRules.BER).ReadSequence();
        if (signed.ReadObjectIdentifier() != "1.2.840.113549.1.7.2") throw new FormatException("مش ملف موقّع");
        var data = signed.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
        data.ReadInteger();
        data.ReadSetOf();
        var content = data.ReadSequence();
        content.ReadObjectIdentifier();
        return content.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadOctetString();
    }

    private static CodePolicyFile Parse(ReadOnlyMemory<byte> bytes)
    {
        var r = new Cursor(bytes);
        int format = r.Int();
        if (format is < 1 or > 64) throw new FormatException("نسخة غير معروفة: " + format);
        r.Skip(32);                                   // the kind of policy, and its platform
        uint options = r.UInt();
        int usageCount = r.Count(), fileCount = r.Count(), signerCount = r.Count(), scenarioCount = r.Count();
        string version = VersionText(r.Version());
        r.Int();                                      // length of the header

        var usages = new string[usageCount];
        for (int i = 0; i < usageCount; i++) usages[i] = Convert.ToHexString(r.Block());

        var files = new PolicyFileRule[fileCount];
        for (int i = 0; i < fileCount; i++)
        {
            int kind = r.Int();
            if (kind is < 0 or > 2) throw new FormatException("نوع قاعدة غير معروف");
            string name = r.Text();
            ulong from = r.Version();
            files[i] = new PolicyFileRule((PolicyFileKind)kind, name, from, 0, Convert.ToHexString(r.Block()), string.Empty, string.Empty, string.Empty);
        }

        var signers = new PolicySigner[signerCount];
        for (int i = 0; i < signerCount; i++)
        {
            int root = r.Int();
            if (root is < 0 or > 1) throw new FormatException("نوع شهادة غير معروف");
            string value = root == 0 ? Convert.ToHexString(r.Block()) : (r.UInt() & 0xFF).ToString("X2", System.Globalization.CultureInfo.InvariantCulture);
            var needs = r.Indexes(usageCount).Select(u => usages[u]).ToArray();
            signers[i] = new PolicySigner(root == 1, value, needs, r.Text(), r.Text(), r.Text(), r.Indexes(fileCount));
        }
        r.Indexes(signerCount);                       // who may replace the policy
        r.Indexes(signerCount);                       // who may sign its programs

        var scenarios = new PolicyScenario[scenarioCount];
        for (int i = 0; i < scenarioCount; i++)
        {
            int value = r.Int() & 0xFF;
            r.Indexes(MostRules);                     // scenarios it takes over
            r.Int();                                  // the weakest fingerprint it accepts
            PolicyScenario? product = null;
            for (int part = 0; part < 3; part++)      // real signatures, then two kinds of test signatures
            {
                var allowed = r.Uses(signerCount, fileCount);
                var denied = r.Uses(signerCount, fileCount);
                var rules = r.Indexes(fileCount);
                product ??= new PolicyScenario(value, allowed, denied, rules);
            }
            scenarios[i] = product!;
        }

        r.Int();                                      // memory integrity options
        for (int i = r.Count(); i > 0; i--)           // settings
        {
            r.Text(); r.Text(); r.Text();
            switch (r.Int())
            {
                case 0: case 1: r.Int(); break;
                case 2: r.Block(); break;
                case 3: r.Text(); break;
                default: throw new FormatException("إعداد غير معروف");
            }
        }

        // later versions of the format add their parts after this, each behind its own number
        if (format >= 3)
        {
            r.Part(3);
            for (int i = 0; i < fileCount; i++)
            {
                files[i] = files[i] with { To = r.Version() };
                for (int m = r.Count(); m > 0; m--) r.Text();
            }
            for (int i = 0; i < signerCount; i++) r.Skip(8);
        }
        if (format >= 4)
        {
            r.Part(4);
            for (int i = 0; i < fileCount; i++) files[i] = files[i] with { InternalName = r.Text(), Description = r.Text(), Product = r.Text() };
        }
        return new CodePolicyFile(format, options, version, files, signers, scenarios);
    }

    public static string VersionText(ulong v) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{v >> 48}.{(v >> 32) & 0xFFFF}.{(v >> 16) & 0xFFFF}.{v & 0xFFFF}");

    /// <summary>Reads forward and never past the end; a count that the rest of the file cannot hold is refused.</summary>
    private sealed class Cursor(ReadOnlyMemory<byte> bytes)
    {
        private int _at;

        public void Part(int number)
        {
            if (Int() != number) throw new FormatException("ناقص الجزء " + number);
        }

        private ReadOnlySpan<byte> Take(int n)
        {
            if (n < 0 || n > bytes.Length - _at) throw new FormatException("الملف مقطوع");
            var s = bytes.Span.Slice(_at, n);
            _at += n;
            return s;
        }

        public void Skip(int n) => Take(n);
        public int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public uint UInt() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public ulong Version() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

        public int Count()
        {
            uint n = UInt();
            if (n > MostRules || n > (uint)(bytes.Length - _at)) throw new FormatException("عدد غير منطقي");
            return (int)n;
        }

        /// <summary>A length, the bytes, and up to three more so the next number starts on a multiple of four.</summary>
        public byte[] Block()
        {
            int n = Count();
            byte[] b = Take(n).ToArray();
            Take(-n & 3);
            return b;
        }

        /// <summary>A text (UTF-16), always followed by an empty number.</summary>
        public string Text()
        {
            string s = Encoding.Unicode.GetString(Block()).TrimEnd('\0');
            Skip(4);
            return s;
        }

        public int[] Indexes(int below)
        {
            var list = new int[Count()];
            for (int i = 0; i < list.Length; i++)
            {
                uint n = UInt();
                if (n >= below) throw new FormatException("إشارة لقاعدة غير موجودة");
                list[i] = (int)n;
            }
            return list;
        }

        public PolicySignerUse[] Uses(int signers, int files)
        {
            var list = new PolicySignerUse[Count()];
            for (int i = 0; i < list.Length; i++)
            {
                uint n = UInt();
                if (n >= signers) throw new FormatException("إشارة لتوقيع غير موجود");
                list[i] = new PolicySignerUse((int)n, Indexes(files));
            }
            return list;
        }
    }
}
