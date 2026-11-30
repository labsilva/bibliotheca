"""Validate bundled manifests, layout and credential bindings."""
import json
from pathlib import Path

from jsonschema import Draft202012Validator


root = Path(__file__).resolve().parents[1]
packages = root / "extractors"
schema = json.loads((packages / "contracts" / "manifest-v1.schema.json").read_text())
Draft202012Validator.check_schema(schema)
validator = Draft202012Validator(schema)
installed = set()
for path in sorted(packages.glob("*/manifest.json")):
    manifest = json.loads(path.read_text())
    validator.validate(manifest)
    package = path.parent.name
    if manifest["id"] != package or not (path.parent / manifest["entry"]).is_file():
        raise ValueError(f"Invalid package layout: {path}")
    api = manifest.get("api", {})
    credential = api.get("credential")
    if api.get("requiresCredential") and (not credential or not credential.get("secretName")):
        raise ValueError(f"Missing credential binding or secret name for {package}")
    if credential and credential["origin"] not in manifest["resourceOrigins"]:
        raise ValueError(f"Credential origin is undeclared for {package}")
    installed.add(package)
print(f"Validated {len(installed)} bundled extractor manifests.")
