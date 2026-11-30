"""Validate bundled manifests and confirm the deployment approves their required origins."""
import json
from pathlib import Path

from jsonschema import Draft202012Validator


root = Path(__file__).resolve().parents[1]
packages = root / "extractors"
schema = json.loads((packages / "contracts" / "manifest-v1.schema.json").read_text())
Draft202012Validator.check_schema(schema)
validator = Draft202012Validator(schema)
defaults = json.loads(
    (root / "src/Bibliotheca.Backend/Extractors/bundled-extractors.json").read_text()
)["Providers"]
installed = set()
for path in sorted(packages.glob("*/manifest.json")):
    manifest = json.loads(path.read_text())
    validator.validate(manifest)
    package = path.parent.name
    if manifest["id"] != package or not (path.parent / manifest["entry"]).is_file():
        raise ValueError(f"Invalid package layout: {path}")
    settings = defaults[package]
    for field in ("NavigationOrigins", "ResourceOrigins"):
        name = field[0].lower() + field[1:]
        if not set(manifest[name]).issubset(settings.get(field, [])):
            raise ValueError(f"Missing deployment approval for {package}: {field}")
    installed.add(package)
if installed != set(defaults):
    raise ValueError("Bundled settings and package inventory differ")
print(f"Validated {len(installed)} bundled extractor manifests.")
