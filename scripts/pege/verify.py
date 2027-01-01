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
    native.pege_search_v1.argtypes = native.pege_predict_v1.argtypes
    native.pege_search_v1.restype = ctypes.c_char_p

    def search(address, name=b""):
        return json.loads(native.pege_search_v1(engine, address, name)).get("System")

    if search(0, b"sol") != {
        "Name": "Sol", "SystemAddress": "10477373803", "Position": {"X": 0, "Y": 0, "Z": 0}
    }:
        raise SystemExit("PEGE search origin mismatch")
    if search(0, b"Dryio Flyuae AA-A h0") or search(5367098788688):
        raise SystemExit("PEGE search returned a nonexistent system")
    if (search(2522295)["Name"] != "Herschel 36"
            or search(5368172530512)["SystemAddress"] != "22960358574928"
            or search(2194695)["Name"] != "Eord Flyuae AA-A h2"):
        raise SystemExit("PEGE search did not return the first populated system number")
finally:
    native.pege_close_v1(engine)
