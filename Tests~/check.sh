#!/usr/bin/env bash
set -eu
cd "$(dirname "$0")/.."
work=$(mktemp -d)
trap 'rm -f "$work/hair.exe"; rmdir "$work"' EXIT
mcs -langversion:latest -out:"$work/hair.exe" Tests~/*.cs \
    Editor/{HairGlossProcessor,HairGlossSettings,HairGlossPreviewRenderer,HairGlossBackupStore,HairTargetDetector,LilToonMaterialConfigurator}.cs
mono "$work/hair.exe"
