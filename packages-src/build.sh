#!/usr/bin/env bash
# Builds packages-src/SolcitePackage_<name>.zip from each packages-src/<name>/ folder.
cd "$(dirname "$0")" || exit 1
for dir in */; do
  name="${dir%/}"
  rm -f "SolcitePackage_$name.zip"
  (cd "$name" && python3 -c "
import sys, zipfile, os
with zipfile.ZipFile(sys.argv[1], 'w', zipfile.ZIP_DEFLATED) as z:
    for root, _, files in os.walk('.'):
        for f in sorted(files):
            p = os.path.join(root, f); z.write(p, os.path.relpath(p, '.').replace(os.sep, '/'))
" "../SolcitePackage_$name.zip") && echo "built SolcitePackage_$name.zip"
done
