#!/usr/bin/env python3
"""Render packaging/linux AppStream metainfo with release version metadata."""

import re
import sys
from pathlib import Path

VERSION_PATTERN = re.compile(
    r"^[0-9]+\.[0-9]+\.[0-9]+(\.[0-9]+)?(-rc\.[1-9][0-9]*(\.(0|[1-9][0-9]*))?)?$"
)


def main(argv: list[str]) -> int:
    if len(argv) not in (6, 7):
        print(
            f"Usage: {argv[0]} SOURCE_METAINFO OUTPUT_METAINFO VERSION RELEASE_TAG RELEASE_DATE [REPOSITORY]",
            file=sys.stderr,
        )
        return 2

    source_path = Path(argv[1])
    output_path = Path(argv[2])
    version = argv[3]
    release_tag = argv[4]
    release_date = argv[5]
    repository = argv[6] if len(argv) == 7 else "Fenris159/SrvSurvey"

    if not VERSION_PATTERN.fullmatch(version):
        print(f"Invalid release version for AppStream metainfo: '{version}'.", file=sys.stderr)
        return 2

    appstream_version = version.replace("-rc.", "~rc.", 1)
    release_type = "development" if "-rc." in version else "stable"

    content = source_path.read_text(encoding="utf-8")
    if "<releases>" not in content:
        release_block = (
            "  <releases>\n"
            f'    <release version="{appstream_version}" type="{release_type}" date="{release_date}">\n'
            f'      <url type="details">https://github.com/{repository}/releases/tag/{release_tag}</url>\n'
            "    </release>\n"
            "  </releases>\n"
        )
        if "</component>" not in content:
            print(f"Metainfo template is missing </component>: '{source_path}'.", file=sys.stderr)
            return 1
        content = content.replace("</component>", release_block + "</component>", 1)

    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(content, encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
