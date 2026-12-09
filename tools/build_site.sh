#!/usr/bin/env bash
# GitHub Pages のサイト（gh-pages ブランチの中身）を組み立てる。
#
#   tools/build_site.sh <out> [--webgl <Unity の WebGL ビルドの出力>] [--no-lanes]
#
# <out> にできるもの:
#   index.html, play.html, tools.html, papers.html, assets/   … site/ のページ
#   assets/logo.svg                                           … docs/assets から
#   lanes/replay.html                                         … gamemind lanes で作るリプレイ
#   webgl/                                                    … Unity WebGL のビルド
#   .nojekyll
#
# WebGL は --webgl で渡さなければ、origin/gh-pages にいま公開されているビルドを使う
# （webgl/ があればそれを、なければ旧構成の直下の index.html・Build/ などを webgl/ に移す）。
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
out=""
webgl=""
lanes=1
while [ $# -gt 0 ]; do
  case "$1" in
    --webgl) webgl="$2"; shift 2 ;;
    --no-lanes) lanes=0; shift ;;
    -h|--help) sed -n '2,15p' "$0"; exit 0 ;;
    *) if [ -z "$out" ]; then out="$1"; shift; else echo "unknown argument: $1" >&2; exit 1; fi ;;
  esac
done
[ -n "$out" ] || { echo "usage: tools/build_site.sh <out> [--webgl <dir>] [--no-lanes]" >&2; exit 1; }

mkdir -p "$out"
out="$(cd "$out" && pwd)"

# 1. ページ
cp -R "$repo/site/." "$out/"
rm -f "$out/README.md"
cp "$repo/docs/assets/logo.svg" "$out/assets/logo.svg"
touch "$out/.nojekyll"

# 2. WebGL
rm -rf "$out/webgl"
mkdir -p "$out/webgl"
if [ -n "$webgl" ]; then
  cp -R "$webgl/." "$out/webgl/"
else
  git -C "$repo" fetch -q origin gh-pages
  tmp="$(mktemp -d)"
  trap 'rm -rf "$tmp"' EXIT
  git -C "$repo" archive origin/gh-pages | tar -x -C "$tmp"
  if [ -f "$tmp/webgl/index.html" ]; then
    cp -R "$tmp/webgl/." "$out/webgl/"
  else
    for f in index.html Build TemplateData StreamingAssets; do
      [ -e "$tmp/$f" ] && cp -R "$tmp/$f" "$out/webgl/"
    done
  fi
fi
[ -f "$out/webgl/index.html" ] || { echo "WebGL build not found (webgl/index.html)" >&2; exit 1; }

# 3. レーン攻城戦のリプレイ（play.html から開く）
if [ "$lanes" = 1 ]; then
  mkdir -p "$out/lanes"
  dotnet run --project "$repo/dotnet/GameMind.Cli" -c Release -- lanes --seed 7 --html "$out/lanes/replay.html"
fi

echo "site: $out"
