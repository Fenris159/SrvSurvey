import ctypes
import hashlib
import json
import os
import sys
from pathlib import Path

package = Path(sys.argv[1]).resolve()
library = package / ("pege.dll" if os.name == "nt" else "libpege.so")
if {item.name for item in package.iterdir()} != {library.name, "PEGE-LICENSE", "QuickJS-LICENSE"}:
    raise SystemExit("Unexpected PEGE package contents")
with library.open("rb") as stream:
    if hashlib.file_digest(stream, "sha256").hexdigest() != sys.argv[2]:
        raise SystemExit("PEGE library checksum mismatch")

native = ctypes.CDLL(str(library))
native.pege_open_v1.restype = ctypes.c_void_p
native.pege_predict_v1.argtypes = [ctypes.c_void_p, ctypes.c_int64, ctypes.c_char_p]
native.pege_predict_v1.restype = ctypes.c_char_p
native.pege_close_v1.argtypes = [ctypes.c_void_p]
native.pege_close_v1.restype = None
engine = native.pege_open_v1()
if not engine:
    raise SystemExit("Could not initialize PEGE")
try:
    for mass, count in zip("abcdefgh", [0, 6, 263, 647, 152, 46, 898, 492]):
        name = f"Dryio Flyuae AA-A {mass}0".encode()
        result = json.loads(native.pege_predict_v1(engine, 0, name))
        if not result["Complete"] or len(result["Systems"]) != count:
            raise SystemExit(f"PEGE population mismatch for mass code {mass}")
    sparse = json.loads(native.pege_predict_v1(engine, 2522295, b"Bleia Dryiae AA-A h0"))
    if not sparse["Complete"] or sparse["Systems"] != {
        "2522295": "Herschel 36", "10910903": "Thor's Eye", "287734967": None
    }:
        raise SystemExit("PEGE sparse target mismatch")
finally:
    native.pege_close_v1(engine)
