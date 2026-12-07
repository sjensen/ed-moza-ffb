import sys
from pathlib import Path

# Ensure the package under test is importable regardless of how pytest is
# invoked (rootdir or from a subdir).  This keeps `pytest` working without an
# installed build.
ROOT = Path(__file__).parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))