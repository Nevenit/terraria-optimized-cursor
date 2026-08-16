#!/bin/bash
# Builds OptimizedCursor against the local Linux (FNA) Terraria install and
# deploys it to TerrariaModder/mods/optimized-cursor/.
set -e
cd "$(dirname "$0")"

T=/mnt/ssd512/SteamLibrary/steamapps/common/Terraria
CORE="$T/TerrariaModder/core"

# ReLogic.dll ships embedded inside Terraria.exe — extract once for compiling
if [ ! -f ReLogic.dll ]; then
    csharp -e '
var asm = System.Reflection.Assembly.LoadFile("'"$T"'/Terraria.exe");
using (var s = asm.GetManifestResourceStream("Terraria.Libraries.ReLogic.ReLogic.dll"))
using (var f = System.IO.File.Create("ReLogic.dll")) s.CopyTo(f);
Console.WriteLine("extracted ReLogic.dll");'
fi

csc -nologo -t:library -out:OptimizedCursor.dll \
    -r:"$T/Terraria.exe" -r:"$T/FNA.dll" -r:ReLogic.dll \
    -r:"$CORE/TerrariaModder.Core.dll" -r:"$CORE/deps/0Harmony.dll" \
    -r:System.dll -r:System.Core.dll \
    Mod.cs OptimizedCursorConfig.cs

mkdir -p "$T/TerrariaModder/mods/optimized-cursor"
cp OptimizedCursor.dll manifest.json README.md "$T/TerrariaModder/mods/optimized-cursor/"
echo "built and deployed to $T/TerrariaModder/mods/optimized-cursor/"
