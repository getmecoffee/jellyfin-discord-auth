#!/usr/bin/env bash
# Builds the plugin and produces a Jellyfin-ready zip + install folder.
# Usage: ./build-plugin.sh [output-dir]
set -euo pipefail

export PATH="$HOME/.dotnet:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

cd "$(dirname "$0")"
OUT="${1:-dist}"
VERSION="$(grep -o '<Version>[^<]*' JellyfinDiscordAuth/JellyfinDiscordAuth.csproj | head -1 | cut -d'>' -f2)"
FOLDER="Discord Authentication_${VERSION}"

dotnet build -c Release JellyfinDiscordAuth/JellyfinDiscordAuth.csproj

rm -rf "$OUT/$FOLDER" "$OUT/JellyfinDiscordAuth.zip"
mkdir -p "$OUT/$FOLDER"
BIN="JellyfinDiscordAuth/bin/Release/net10.0"

cp "$BIN/JellyfinDiscordAuth.dll" "$OUT/$FOLDER/"
cp "$BIN"/Discord.Net.*.dll "$OUT/$FOLDER/"
cp JellyfinDiscordAuth/meta.json "$OUT/$FOLDER/"

(cd "$OUT" && zip -q "JellyfinDiscordAuth.zip" "$FOLDER")

echo "Built $VERSION -> $OUT/$FOLDER and $OUT/JellyfinDiscordAuth.zip"
ls -la "$OUT/$FOLDER"
