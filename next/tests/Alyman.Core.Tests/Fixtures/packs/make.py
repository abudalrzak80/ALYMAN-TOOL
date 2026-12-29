# Makes the small packages the tests open: the kinds in which PC makers hand out drivers, with files made up here.
# Needs 7z. Run in this folder: python3 make.py
import hashlib, lzma, os, shutil, struct, subprocess, zipfile, zlib


def noise(n, seed):
    out = bytearray()
    while len(out) < n:
        seed = (seed * 1103515245 + 12345) & 0x7FFFFFFF
        out.append(seed >> 16 & 0xFF)
    return bytes(out)


def program(n):
    """Looks like machine code: calls that go forwards and backwards, also over the end of a 64 KB page."""
    b = bytearray((noise(3001, 7) * (n // 3001 + 1))[:n])
    for i in range(0, n - 5, 23):
        b[i] = 0xE8 if i % 2 else 0xE9
        b[i + 1:i + 5] = struct.pack('<i', (i // 700 * 977 % 60000 - i) * (-1 if i % 3 else 1))
    return bytes(b)


INF = ('[Version]\r\nSignature="$WINDOWS NT$"\r\nClass=Net\r\nClassGuid={4d36e972-e325-11ce-bfc1-08002be10318}\r\nProvider=%P%\r\nCatalogFile=test.cat\r\n'
       'DriverVer=03/05/2024,1.2.3.4\r\n[Manufacturer]\r\n%P%=M,NTamd64.10.0\r\n[M.NTamd64.10.0]\r\n%P%=I,PCI\\VEN_10EC&DEV_8168\r\n[Strings]\r\nP="Test"\r\n')
FILES = {
    'drivers/x64/test.inf': INF.encode('utf-16'),
    'drivers/x64/test.sys': program(150_000),
    'drivers/x64/empty.txt': b'',
    'drivers/long.txt': b'the same line again and again\r\n' * 9000,
    'read me.txt': 'مرحبا'.encode('utf-8'),
}


def sevenzip(name, *options):
    if os.path.exists(name): os.remove(name)
    subprocess.run(['7z', 'a', '-bd', '-mtm=off', *options, os.path.abspath(name), '.'], cwd='files', check=True, stdout=subprocess.DEVNULL)


def raw(data, method):
    f = {'id': lzma.FILTER_LZMA1 if method == 3 else lzma.FILTER_LZMA2, 'dict_size': 1 << 16, 'lc': 3, 'lp': 0, 'pb': 2}
    packed = lzma.compress(data, lzma.FORMAT_RAW, filters=[f])
    # LZMA2: 2^16 is dictionary code 8; LZMA1: lc 3, lp 0, pb 2 is 0x5D
    return (b'\x08' if method == 4 else b'\x5d' + struct.pack('<I', 1 << 16)) + packed


def calls(b):
    """What the setup compiler does to a program before it packs it: calls by their target, which repeats more often."""
    b = bytearray(b)
    for page in range(0, len(b), 0x10000):
        end = min(page + 0x10000, len(b))
        i = page
        while i + 5 <= end:
            if b[i] & 0xFE == 0xE8:
                if b[i + 4] in (0, 0xFF):
                    rel = b[i + 1] | b[i + 2] << 8 | b[i + 3] << 16
                    if rel & 0x800000: b[i + 4] ^= 0xFF
                    b[i + 1:i + 4] = struct.pack('<I', rel + i + 5 & 0xFFFFFF)[:3]
                i += 4
            i += 1
    return bytes(b)


def inno(name, late, wide, method, encrypted=False):
    """An Inno Setup program's resource: table, header, files. One of each kind of entry in front of the files, to be stepped over."""
    text = lambda s: struct.pack('<I', len(s.encode('utf-16-le' if wide else 'latin1'))) + s.encode('utf-16-le' if wide else 'latin1')
    texts = lambda n: b''.join(text('text %d' % i) for i in range(n))
    items = [(n, b) for n, b in FILES.items() if n != 'read me.txt']
    h = texts(27 + late + 3 + 1) + (b'' if wide else bytes(32))
    h += struct.pack('<16I', 1, 1, 1, 1, 1, 1, 1, len(items) + 2, len(items), 0, 0, 0, 0, 0, 0, 0)
    h += bytes(20 + 8 + (1 if late else 4) + 28 + 12 + 5) + bytes([method]) + bytes(2 + 2 + 8)
    h += (1 << 37 if encrypted else 0).to_bytes(6, 'little')
    h += texts(10) + bytes(4 + (0 if wide else 4) + 16 + 1) + texts(2) + bytes(4) + texts(1) + texts(4) + bytes(30) + texts(5) + bytes(42) + texts(6) + bytes(26) + texts(7) + bytes(27)
    entry = lambda to, where: text('') + text(to) + texts(8) + bytes(20) + struct.pack('<i', where) + bytes(19)
    h += b''.join(entry('{code:GetExtractPath|}\\' + n.replace('/', '\\'), i) for i, (n, _) in enumerate(items))
    h += entry('{app}\\copy\\test.inf', 0) + entry('{app}\\unins000.exe', -1)
    # one chunk for all, and the last one stored on its own
    solid, data, sums, at = items[:-1], b'', b'', 0
    plain = b''.join(calls(b) if n.endswith('.sys') else b for n, b in solid)
    packed = raw(plain, method)
    data = b'zlb\x1a' + packed
    for n, b in solid:
        sums += struct.pack('<iiIqqq', 0, 0, 0, at, len(b), len(packed)) + hashlib.sha1(b).digest() + bytes(16) + bytes([0x80 | (0x10 if n.endswith('.sys') else 0), 0])
        at += len(b)
    b = items[-1][1][:3000]
    items[-1] = (items[-1][0], b)
    sums += struct.pack('<iiIqqq', 0, 0, len(data), 0, len(b), len(b)) + hashlib.sha1(b).digest() + bytes(16) + bytes([0, 0])
    data += b'zlb\x1a' + b

    def block(plain, pack=True):
        body = raw(plain, 3) if pack else plain
        pieces = b''.join(struct.pack('<I', zlib.crc32(body[i:i + 4096])) + body[i:i + 4096] for i in range(0, len(body), 4096))
        size = struct.pack('<IB', len(pieces), pack)
        return struct.pack('<I', zlib.crc32(size)) + size + pieces
    word = 'Inno Setup Setup Data (5.5.%d)%s' % (7 if late else 0, ' (u)' if wide else '')
    head = word.encode().ljust(64, b'\0') + block(h) + block(sums, pack=wide)
    start = 1536 + 44       # the tests put it there in their program; the table counts from the program's start
    table = b'rDlPtS\xcd\xe6\xd7{\x0b*' + bytes(20) + struct.pack('<II', start, start + len(head))
    open(name, 'wb').write(table + struct.pack('<I', zlib.crc32(table)) + head + data)


shutil.rmtree('files', ignore_errors=True)
for n, b in FILES.items():
    os.makedirs(os.path.dirname('files/' + n) or '.', exist_ok=True)
    open('files/' + n, 'wb').write(b)
sevenzip('lzma2.7z', '-m0=LZMA2')
sevenzip('lzma2-bcj.7z', '-m0=BCJ', '-m1=LZMA2')
sevenzip('lzma2-arm64.7z', '-m0=ARM64', '-m1=LZMA2')     # 7-Zip 23 or newer
sevenzip('lzma1-parts.7z', '-m0=LZMA', '-ms=off', '-mhc=off')
sevenzip('stored.7z', '-m0=Copy', '-x!drivers/long.txt', '-x!drivers/x64/test.sys')
sevenzip('ppmd.7z', '-m0=PPMd')
for name, files in (('plain.zip', FILES), ('evil.zip', {'../outside.txt': b'no'})):
    open(name, 'wb').write(bytes(1636))     # as Dell's are: every place counted from the start of the program they lie behind
    with zipfile.ZipFile(name, 'a') as z:
        for n, b in files.items(): z.writestr(zipfile.ZipInfo(n), b, zipfile.ZIP_DEFLATED)
    whole = open(name, 'rb').read()
    open(name, 'wb').write(whole[1636:])
inno('inno557u-lzma2.bin', 1, 1, 4)
inno('inno557-lzma1.bin', 1, 0, 3)
inno('inno550u-lzma2.bin', 0, 1, 4)
inno('inno557u-locked.bin', 1, 1, 4, encrypted=True)
with open('sums.txt', 'w', newline='\n') as s:
    for n, b in FILES.items(): s.write(hashlib.sha256(b).hexdigest() + ' ' + str(len(b)) + ' ' + n + '\n')
shutil.rmtree('files')
