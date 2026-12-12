"""Write a NuGet v3 registration index for the latest pair of .NET tools.

The registration leaf points to a versioned GitHub Release asset. Only the small
JSON files are deployed to Pages. Older builds remain available in Releases.
"""
import json
from datetime import datetime, timezone
from pathlib import Path
import re
import sys

site = "https://jnormen.github.io/kugg/"
releases = "https://github.com/jnormen/kugg/releases/download"
version = sys.argv[1]
if not re.fullmatch(r"0\.2\.[0-9]+", version):
    raise ValueError(f"Unexpected version: {version}")
output = Path("artifacts/pages")
published = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def write(path, data):
    dest = output / path
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


write("index.json", {
    "version": "3.0.0",
    "resources": [{"@id": site + "registration/", "@type": "RegistrationsBaseUrl/3.6.0"}],
})

for name in ("Kugg.Cli", "Kugg.Runner"):
    filename = f"{name}.{version}.nupkg"
    if not (Path("artifacts/nuget") / filename).is_file():
        raise FileNotFoundError(filename)
    package = f"{releases}/v{version}/{filename}"
    folder = f"registration/{name.lower()}/"
    index = site + folder + "index.json"
    leaf = {
        "@id": site + folder + version + ".json",
        "@type": "Package",
        "listed": True,
        "packageContent": package,
        "registration": index,
        "catalogEntry": {
            "@type": "PackageDetails",
            "id": name,
            "version": version,
            "authors": "unSquared",
            "description": f"{name} global .NET tool",
            "dependencyGroups": [],
            "listed": True,
            "packageContent": package,
            "published": published,
        },
    }
    write(folder + version + ".json", leaf)
    write(folder + "index.json", {
        "@id": index,
        "count": 1,
        "items": [{
            "@id": index + "#page",
            "lower": version,
            "upper": version,
            "count": 1,
            "items": [leaf],
        }],
    })
