using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Alyman.Core.Drivers;

/// <summary>One signature: who signed, and the fingerprints of that certificate and of those above it in the file.</summary>
/// <param name="Signer">The signer's certificate subject.</param>
/// <param name="Chain">Fingerprints of the signed part of each certificate (SHA-1, SHA-256 and SHA-384, as a policy may name any of them).</param>
public sealed record CodeSignature(string Signer, IReadOnlyList<string> Chain);

/// <summary>
/// A driver file as Windows' code integrity sees it: the fingerprint of its code (Authenticode, without the signature
/// itself) and the signatures inside it. Only read, never run. A signature that belongs to another file does not count.
/// Whether Windows trusts the certificates is not asked here: Windows did that when it took the driver in.
/// </summary>
/// <param name="Machine">The processor it is for (<see cref="Amd64"/>, <see cref="Arm64"/>, or an older one).</param>
public sealed record SignedImage(ushort Machine, string Sha1, string Sha256, IReadOnlyList<CodeSignature> Signatures)
{
    public const ushort Amd64 = 0x8664, Arm64 = 0xAA64;
    private const string SignedData = "1.2.840.113549.1.7.2";
    private const string FileDigest = "1.3.6.1.4.1.311.2.1.4";
    private const string SecondSignature = "1.3.6.1.4.1.311.2.4.1";
    private static readonly Asn1Tag Zero = new(TagClass.ContextSpecific, 0, true), One = new(TagClass.ContextSpecific, 1, true);

    public IReadOnlyList<string> Hashes => [Sha1, Sha256];

    /// <summary>A .sys file; null when it is not one Windows could load.</summary>
    public static SignedImage? Read(ReadOnlyMemory<byte> file)
    {
        var d = file.Span;
        if (d.Length < 0x100 || d[0] != 'M' || d[1] != 'Z') return null;
        long pe = BinaryPrimitives.ReadUInt32LittleEndian(d[0x3C..]);
        if (pe + 0x100 > d.Length || BinaryPrimitives.ReadUInt32LittleEndian(d[(int)pe..]) != 0x4550) return null;
        int optional = (int)pe + 24;
        ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(d[optional..]);
        if (magic is not (0x10B or 0x20B)) return null;
        int checksum = optional + 64, entry = optional + (magic == 0x20B ? 112 : 96) + 4 * 8;
        long table = BinaryPrimitives.ReadUInt32LittleEndian(d[entry..]), size = BinaryPrimitives.ReadUInt32LittleEndian(d[(entry + 4)..]);
        if (size == 0) table = d.Length;
        else if (table < entry + 8 || table + size > d.Length) return null;

        string Digest(HashAlgorithmName name)
        {
            using var h = IncrementalHash.CreateHash(name);
            h.AppendData(file.Span[..checksum]);                                   // everything but the checksum,
            h.AppendData(file.Span[(checksum + 4)..entry]);                        // the place of the signatures,
            h.AppendData(file.Span[(entry + 8)..(int)table]);                      // and the signatures
            if (table + size < file.Length) h.AppendData(file.Span[(int)(table + size)..]);
            return Convert.ToHexString(h.GetHashAndReset());
        }

        string sha1 = Digest(HashAlgorithmName.SHA1), sha256 = Digest(HashAlgorithmName.SHA256);
        bool Mine(string digest) => digest.Length switch
        {
            40 => digest == sha1,
            64 => digest == sha256,
            96 => digest == Digest(HashAlgorithmName.SHA384),
            128 => digest == Digest(HashAlgorithmName.SHA512),
            _ => false,
        };

        var found = new List<CodeSignature>();
        for (long at = table; size > 0 && at + 8 < table + size;)
        {
            long length = BinaryPrimitives.ReadUInt32LittleEndian(d[(int)at..]);
            if (length <= 8 || at + length > table + size) break;
            Add(found, file.Slice((int)at + 8, (int)length - 8), Mine, 0);
            at += (length + 7) & ~7L;
        }
        return new SignedImage(BinaryPrimitives.ReadUInt16LittleEndian(d[((int)pe + 4)..]), sha1, sha256, found);
    }

    /// <summary>The signature of a driver package's catalog (.cat); null when there is none in it.</summary>
    public static CodeSignature? ReadCatalog(ReadOnlyMemory<byte> file)
    {
        var found = new List<CodeSignature>();
        Add(found, file, null, 0);
        return found.FirstOrDefault();
    }

    private static void Add(List<CodeSignature> found, ReadOnlyMemory<byte> der, Func<string, bool>? mine, int depth)
    {
        try
        {
            var outer = new AsnReader(der, AsnEncodingRules.BER).ReadSequence();
            if (outer.ReadObjectIdentifier() != SignedData) return;
            var data = outer.ReadSequence(Zero).ReadSequence();
            data.ReadInteger();
            data.ReadSetOf();
            var content = data.ReadSequence();
            if (content.ReadObjectIdentifier() == FileDigest)
            {
                var spc = content.ReadSequence(Zero).ReadSequence();
                spc.ReadSequence();
                var digest = spc.ReadSequence();
                digest.ReadSequence();
                if (mine is not null && !mine(Convert.ToHexString(digest.ReadOctetString()))) return;
            }
            else if (mine is not null) return;

            var bag = new List<X509Certificate2>();
            try
            {
                if (data.HasData && data.PeekTag().HasSameClassAndValue(Zero))
                {
                    var certificates = data.ReadSetOf(true, Zero);
                    while (certificates.HasData)
                    {
                        bool plain = certificates.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence);
                        var raw = certificates.ReadEncodedValue();
                        if (plain) bag.Add(X509CertificateLoader.LoadCertificate(raw.Span));
                    }
                }
                if (data.HasData && data.PeekTag().HasSameClassAndValue(One)) data.ReadSetOf(true, One);
                var signers = data.ReadSetOf(true);
                while (signers.HasData)
                {
                    var signer = signers.ReadSequence();
                    signer.ReadInteger();
                    var who = signer.ReadSequence();
                    byte[] issuer = who.ReadEncodedValue().ToArray(), serial = who.ReadIntegerBytes().ToArray();
                    if (bag.Find(c => c.SerialNumberBytes.Span.SequenceEqual(serial) && c.IssuerName.RawData.AsSpan().SequenceEqual(issuer)) is { } leaf)
                        found.Add(new CodeSignature(leaf.Subject, Chain(leaf, bag)));
                    signer.ReadSequence();
                    if (signer.PeekTag().HasSameClassAndValue(Zero)) signer.ReadSetOf(true, Zero);
                    signer.ReadSequence();
                    signer.ReadOctetString();
                    if (depth > 0 || !signer.HasData || !signer.PeekTag().HasSameClassAndValue(One)) continue;
                    var extras = signer.ReadSetOf(true, One);
                    while (extras.HasData)
                    {
                        var extra = extras.ReadSequence();
                        if (extra.ReadObjectIdentifier() != SecondSignature) continue;
                        var more = extra.ReadSetOf(true);
                        while (more.HasData) Add(found, more.ReadEncodedValue(), mine, depth + 1);
                    }
                }
            }
            finally { foreach (var c in bag) c.Dispose(); }
        }
        catch (Exception e) when (e is AsnContentException or CryptographicException or InvalidOperationException or ArgumentException) { }      // what was read until there counts
    }

    private static List<string> Chain(X509Certificate2 leaf, List<X509Certificate2> bag)
    {
        var chain = new List<string>();
        var line = new List<X509Certificate2> { leaf };
        for (int i = 0; i < line.Count; i++)
        {
            var signedPart = new AsnReader(line[i].RawDataMemory, AsnEncodingRules.DER).ReadSequence().ReadEncodedValue().Span;
#pragma warning disable CA5350 // the policy names old certificates by the fingerprint of their own time
            chain.Add(Convert.ToHexString(SHA1.HashData(signedPart)));
#pragma warning restore CA5350
            chain.Add(Convert.ToHexString(SHA256.HashData(signedPart)));
            chain.Add(Convert.ToHexString(SHA384.HashData(signedPart)));
            // several may bear the issuer's name (its own certificate, and Microsoft's cross-certificate for it): all count
            byte[] above = line[i].IssuerName.RawData;
            line.AddRange(bag.Where(x => !line.Contains(x) && x.SubjectName.RawData.AsSpan().SequenceEqual(above)));
        }
        return chain;
    }
}
