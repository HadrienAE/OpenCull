"""Exercise the read-only catalog verifier with disposable SQLite fixtures."""
import json
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import unittest


class LightroomVerifierTests(unittest.TestCase):
    def test_matching_missing_and_wrong_ratings_are_distinguished(self):
        with tempfile.TemporaryDirectory(prefix="OpenCullCatalogVerifier-") as folder:
            root = Path(folder)
            catalog = root / "test.lrcat"
            connection = sqlite3.connect(catalog)
            connection.executescript("""
                CREATE TABLE Adobe_images(rootFile INTEGER, rating INTEGER, masterImage INTEGER);
                CREATE TABLE AgLibraryFile(id_local INTEGER, folder INTEGER, idx_filename TEXT);
                CREATE TABLE AgLibraryFolder(id_local INTEGER, rootFolder INTEGER, pathFromRoot TEXT);
                CREATE TABLE AgLibraryRootFolder(id_local INTEGER, absolutePath TEXT);
                INSERT INTO AgLibraryRootFolder VALUES(1, 'B:/fixtures/');
                INSERT INTO AgLibraryFolder VALUES(1,1,'jpeg/');
                INSERT INTO AgLibraryFile VALUES(1,1,'rating-4.jpg');
                INSERT INTO Adobe_images VALUES(1,4,NULL);
            """)
            connection.close()
            manifest = root / "manifest.json"
            verifier = Path(__file__).resolve().parents[1] / "scripts" / "Verify-LightroomCatalog.py"
            for path, expected, exit_code, found in [
                (r"b:\fixtures\jpeg\RATING-4.JPG", 4, 0, True),
                (r"B:\fixtures\jpeg\rating-4.jpg", 5, 1, True),
                (r"B:\fixtures\raw\rating-4.RAF", 4, 1, False),
            ]:
                manifest.write_text(json.dumps({"Cases": [{"Path": path, "ExpectedRating": expected}]}))
                before = catalog.read_bytes()
                result = subprocess.run([sys.executable, str(verifier), str(catalog), str(manifest)], capture_output=True, text=True)
                self.assertEqual(exit_code, result.returncode, result.stderr)
                self.assertEqual(found, json.loads(result.stdout)["Cases"][0]["Found"])
                self.assertEqual(before, catalog.read_bytes())


if __name__ == "__main__":
    unittest.main()
