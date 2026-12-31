"""Verify actual imported ratings in a closed test catalog without modifying it."""
import argparse
import json
from pathlib import Path, PureWindowsPath
import sqlite3

parser = argparse.ArgumentParser()
parser.add_argument("catalog", type=Path)
parser.add_argument("manifest", type=Path)
parser.add_argument("--output", type=Path)
args = parser.parse_args()
catalog = args.catalog.resolve()
if Path(str(catalog) + ".lock").exists() or (Path(str(catalog) + "-wal").exists() and Path(str(catalog) + "-wal").stat().st_size):
    raise SystemExit("Close Lightroom and checkpoint the test catalog before verification.")
manifest = json.loads(args.manifest.read_text(encoding="utf-8-sig"))

def normalized(path):
    return str(PureWindowsPath(path)).casefold()

connection = sqlite3.connect(catalog.as_uri() + "?mode=ro&immutable=1", uri=True)
try:
    connection.execute("PRAGMA query_only=ON")
    rows = connection.execute("""
        SELECT r.absolutePath, d.pathFromRoot, f.idx_filename, i.rating
        FROM Adobe_images i JOIN AgLibraryFile f ON f.id_local=i.rootFile
        JOIN AgLibraryFolder d ON d.id_local=f.folder
        JOIN AgLibraryRootFolder r ON r.id_local=d.rootFolder
        WHERE i.masterImage IS NULL
    """)
    actual = {normalized(str(PureWindowsPath(root) / (folder or "") / filename)): rating for root, folder, filename, rating in rows}
finally:
    connection.close()
results = []
for case in manifest["Cases"]:
    rating = actual.get(normalized(case["Path"]))
    results.append({"Path": case["Path"], "Found": normalized(case["Path"]) in actual, "Expected": case["ExpectedRating"], "Actual": rating,
                    "Passed": rating == case["ExpectedRating"]})
report = {"Catalog": str(catalog), "ReadOnlyImmutable": True, "Cases": results,
          "AllPassed": bool(results) and all(case["Passed"] for case in results)}
text = json.dumps(report, ensure_ascii=True, indent=2)
if args.output:
    with args.output.open("x", encoding="utf-8") as output:
        output.write(text + "\n")
print(text)
raise SystemExit(0 if report["AllPassed"] else 1)
