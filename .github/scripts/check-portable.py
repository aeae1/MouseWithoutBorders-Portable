"""Verify a current .NET single-file manifest without starting the executable."""
import io
import json
import pathlib
import struct
import sys
import zlib


def read_string(stream):
    size = 0
    for shift in range(0, 35, 7):
        byte = stream.read(1)[0]
        size |= (byte & 127) << shift
        if byte < 128:
            return stream.read(size).decode("utf8")
    raise ValueError("Invalid bundle string")


def inspect(data):
    marker = bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
    offset, = struct.unpack_from("<Q", data, data.index(marker) - 8)
    stream = io.BytesIO(data)
    stream.seek(offset)
    major, minor, count = struct.unpack("<III", stream.read(12))
    if major != 6 or count < 1:
        raise ValueError(f"Unsupported .NET bundle manifest {major}.{minor}")
    read_string(stream)
    stream.read(40)  # deps and runtime config offsets, sizes, flags
    entries = {}
    for _ in range(count):
        start, length, packed, kind = struct.unpack("<QQQB", stream.read(25))
        name = read_string(stream)
        if start + (packed or length) > offset or name in entries:
            raise ValueError(f"Bad file entry {name}")
        entries[name] = (start, length, packed, kind)
    return entries


def verify(data, compressed):
    files = inspect(data)
    stable_size = 53_795_428  # 1.2.1 self-contained x64
    delta = len(data) - stable_size
    print(f"Executable: {len(data):,} bytes ({delta:+,} from 1.2.1)")
    if delta > 1_000_000:
        print("::warning::The self-contained EXE grew by more than 1 MB. Review the bundle entries.")
    mandatory = {"MouseWithoutBorders.dll", "System.Private.CoreLib.dll", "System.Windows.Forms.dll",
                 "Microsoft.VisualStudio.Threading.dll", "StreamJsonRpc.dll",
                 "System.Drawing.Common.dll", "MouseWithoutBorders.runtimeconfig.json"}
    if mandatory - files.keys():
        raise ValueError(f"Missing assemblies: {mandatory - files.keys()}")
    start, size, packed, _ = files["MouseWithoutBorders.runtimeconfig.json"]
    payload = data[start:start + (packed or size)]
    config = json.loads(zlib.decompress(payload, -15) if packed else payload)["runtimeOptions"]
    if "framework" in config or "frameworks" in config:
        raise ValueError("Shared runtime dependency")
    if bool(files["System.Private.CoreLib.dll"][2]) != compressed:
        raise ValueError("Unexpected compression setting")
    print(f"Bundle test passed, {len(files)} files, compressed={compressed}, core and Windows Forms included")
    print("WPF present:", "PresentationFramework.dll" in files)
    ranked = sorted([(p or n, key) for key, (_, n, p, _) in files.items()], reverse=True)
    print("Largest entries:", ranked[:15])


if __name__ == "__main__":
    verify(pathlib.Path(sys.argv[1]).read_bytes(), sys.argv[2] == "portable")
