"""Download the Indian-road models used by Test Town from Sketchfab.

Sketchfab only serves downloads to a signed-in account, so this needs YOUR API token:
  1. Sign in at https://sketchfab.com, open Settings > Password & API, copy the API token.
  2. Add a line  SKETCHFAB_API_TOKEN=...  to DetectionServer/.env  (that file is git-ignored).
  3. From the project folder, with Unity closed:  python tools/sketchfab_fetch.py
     (or  python tools/sketchfab_fetch.py --list  to see what would be downloaded).

Each model is unpacked (glTF) into Assets/Models/sketchfab/<name>/ with a LICENSE.txt
holding its author, link and licence. All picks below are CC Attribution: keep the credits
(Assets/Models/sketchfab/CREDITS.md) with the project. glTF import needs Unity's glTFast
package; the script adds it to Packages/manifest.json if it is missing.
"""

import argparse
import io
import json
import os
import sys
import urllib.request
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "Assets", "Models", "sketchfab")
GLTFAST = ("com.unity.cloud.gltfast", "6.19.0")

# name -> (uid, what it is used for)
MODELS = {
    "tata_se_lorry": ("b86c47f6a28347b3a942e33dae1af6f5", "goods truck (Tata SE lorry)"),
    "indian_truck_low": ("03e2dee9950f41128bcb2608aa964c67", "goods truck, low poly"),
    "indian_bus": ("a76faa90aa424a44aa28449c11133ea2", "city bus, low poly"),
    "autorickshaw_lowpoly": ("c7c87455ad014b3f9fc8c9fb2d164a61", "auto-rickshaw, low poly"),
    "scooter_rider": ("8dee814d538b45b38798ebdb4352903d", "rider for two-wheelers"),
    "hyundai_i20": ("c1f8bb74d4ef4ec9aa56a6ad159476c3", "hatchback car (use sparingly: 200k faces)"),
    # Town dressing (TestTownDressing.cs): buildings in place of the plain blocks, street props.
    "indian_house": ("3f2b22855bd14cbf877b1ab5f6689582", "house"),
    "indian_house_old": ("3beb064c1ae841c5beb556b5aa267036", "older house"),
    "village_house": ("4d15eafa23a741c4acefa3f56cd88852", "small old house"),
    "house_under_construction": ("ad11b6a28b8c43bd8c9d1f3c1b9c088a", "house under construction"),
    "indian_street_shop": ("a7476a895cb841709ccbd5d9d8b96f36", "street shop"),
    "asian_tower_block": ("694adf5094fa41f99a245ed822293f47", "apartment tower"),
    "lowpoly_apartment": ("af9b702de4ed4eabafab877518613592", "apartment block"),
    "electric_pole": ("19be5e32d7a44fcf8c6eb4f83e17bd25", "electric pole along the roads"),
    "coconut_tree": ("d141941578044b0f861ca83b36d4c411", "roadside tree"),
    "water_tank": ("1745c92e50b441c6bf6588e11cdba538", "rooftop water tank"),
    "street_lamp": ("6881aa1e84b047d79860fa9297e05e22", "street lamp"),
    "trash_can": ("269cc79ce7ca4dcf88030e7b7151dc36", "dustbin"),
}

API = "https://api.sketchfab.com/v3/models/"
USER_AGENT = "Capstone174-TestTown/1.0"


def read_token():
    token = os.getenv("SKETCHFAB_API_TOKEN")
    env_file = os.path.join(ROOT, "DetectionServer", ".env")
    if not token and os.path.exists(env_file):
        with open(env_file, encoding="utf-8") as f:
            for line in f:
                key, _, value = line.strip().partition("=")
                if key.strip() == "SKETCHFAB_API_TOKEN":
                    token = value.strip().strip('"').strip("'")
    return token


def get_json(url, token=None):
    request = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    if token:
        request.add_header("Authorization", f"Token {token}")
    with urllib.request.urlopen(request, timeout=60) as response:
        return json.load(response)


def ensure_gltfast():
    path = os.path.join(ROOT, "Packages", "manifest.json")
    with open(path, encoding="utf-8") as f:
        manifest = json.load(f)
    if GLTFAST[0] in manifest["dependencies"]:
        return
    manifest["dependencies"][GLTFAST[0]] = GLTFAST[1]
    manifest["dependencies"] = dict(sorted(manifest["dependencies"].items()))
    with open(path, "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2)
        f.write("\n")
    print(f"Added {GLTFAST[0]} {GLTFAST[1]} to Packages/manifest.json")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--list", action="store_true", help="show the models and their licences, download nothing")
    parser.add_argument("names", nargs="*", help="subset of model names (default: all)")
    args = parser.parse_args()
    names = args.names or list(MODELS)

    credits = []
    token = None if args.list else read_token()
    if not args.list and not token:
        sys.exit("SKETCHFAB_API_TOKEN is not set (see the instructions at the top of this file).")

    for name in names:
        uid, purpose = MODELS[name]
        info = get_json(API + uid)
        licence = (info.get("license") or {}).get("label", "?")
        author = info["user"]["displayName"] or info["user"]["username"]
        line = f"- {info['name']} by {author} ({info['viewerUrl']}), {licence}. Used as: {purpose}."
        credits.append(line)
        print(line)
        if args.list:
            continue
        target = os.path.join(OUT, name)
        if os.path.isdir(target):
            print(f"  already downloaded: {os.path.relpath(target, ROOT)}")
            continue
        download = get_json(API + uid + "/download", token)
        archive = download.get("gltf")
        if not archive:
            print(f"  no glTF download offered for {name}; skipped")
            continue
        print(f"  downloading {archive.get('size', 0) / 1e6:.1f} MB ...")
        request = urllib.request.Request(archive["url"], headers={"User-Agent": USER_AGENT})
        with urllib.request.urlopen(request, timeout=600) as response:
            data = response.read()
        os.makedirs(target)
        with zipfile.ZipFile(io.BytesIO(data)) as zf:
            for member in zf.namelist():
                resolved = os.path.realpath(os.path.join(target, member))
                if not resolved.startswith(os.path.realpath(target) + os.sep):
                    sys.exit(f"Refusing unsafe path in archive: {member}")
            zf.extractall(target)
        with open(os.path.join(target, "LICENSE.txt"), "w", encoding="utf-8") as f:
            f.write(line + "\n")

    if not args.list:
        ensure_gltfast()
        os.makedirs(OUT, exist_ok=True)
        with open(os.path.join(OUT, "CREDITS.md"), "w", encoding="utf-8") as f:
            f.write("# Sketchfab models (CC Attribution)\n\n" + "\n".join(credits) + "\n")


if __name__ == "__main__":
    main()
