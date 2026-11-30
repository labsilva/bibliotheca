#!/usr/bin/env python3
"""Install a Bibliotheca extractor from GitHub without cloning the repository."""

import argparse
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory
from urllib.error import URLError
from urllib.parse import quote
from urllib.request import urlopen


def download(url, filename, limit):
    with urlopen(f"{url}/{filename}", timeout=30) as response:
        data = response.read(limit + 1)
    if not data or len(data) > limit:
        raise ValueError(f"{filename} is empty or exceeds {limit} bytes")
    return data.decode("utf-8")


def install(name, ref):
    base = "https://raw.githubusercontent.com/labsilva/bibliotheca"
    url = f"{base}/{quote(ref, safe='')}/extractors/{name}"
    manifest_text = download(url, "manifest.json", 16_384)
    manifest = json.loads(manifest_text)
    if (
        not isinstance(manifest, dict)
        or manifest.get("id") != name
        or manifest.get("contractVersion") != 1
        or manifest.get("entry") != "extract.js"
    ):
        raise ValueError(f"invalid version 1 manifest for {name}")
    source = download(url, "extract.js", 131_072)

    root = Path.cwd() / "extractors"
    root.mkdir(exist_ok=True)
    target = root / name
    # Stage below the package root so the backend cannot discover partial files.
    with TemporaryDirectory(prefix=f".{name}-", dir=root) as temporary:
        package = Path(temporary) / name
        package.mkdir(mode=0o755)
        for filename, content in (("manifest.json", manifest_text), ("extract.js", source)):
            path = package / filename
            path.write_text(content, encoding="utf-8")
            path.chmod(0o644)

        if target.is_symlink() or (target.exists() and not target.is_dir()):
            raise ValueError(f"{target} must be a local directory")
        previous = Path(temporary) / "previous"
        if target.exists():
            target.rename(previous)
        try:
            package.rename(target)
        except OSError:
            if previous.exists():
                previous.rename(target)
            raise
    return target


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("name", help="extractor ID, for example abebooks")
    parser.add_argument("--ref", default="master", help="Git branch, tag or commit (default: master)")
    args = parser.parse_args()
    if not re.fullmatch(r"[a-z][a-z0-9-]{0,63}", args.name):
        parser.error("invalid extractor ID")
    try:
        target = install(args.name, args.ref)
    except (OSError, URLError, ValueError) as error:
        parser.exit(1, f"Could not install {args.name} from {args.ref}: {error}\n")
    print(f"Installed {args.name} from {args.ref} in {target}")


if __name__ == "__main__":
    main()
