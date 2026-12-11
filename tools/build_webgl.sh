#!/usr/bin/env bash
# ブラウザ版デモ（Unity WebGL）を作る。Unity 6 のプロジェクトを用意し、パッケージのサンプルと demo/WebGL/Assets を入れてビルドする。
#
#   tools/build_webgl.sh <Unity のプロジェクト> <出力> [--unity <Unity の実行ファイル>] [--scenes-only] [--tests]
#
#   <Unity のプロジェクト>  なければ作る（Unity の -createProject）。何度でも使い回せる
#   <出力>                  WebGL のビルド（index.html, Build/ ...）。tools/build_site.sh --webgl に渡す
#   --scenes-only           シーンを作り直してリポジトリに書き戻すだけで、ビルドしない
#   --tests                 ビルドの前に EditMode テストを走らせる（結果は <プロジェクト>/editmode-results.xml）
#
# やること:
#   1. manifest.json にパッケージ（file:<repo>/Packages/com.gamemind.core）と testables を足す
#   2. Samples~/* を Assets/Samples/GameMind/ に、demo/WebGL/Assets を Assets/ に同期する（.meta ごと。GUID を保つ）
#   3. SampleScenes.Create でレーン攻城戦・コマンドバトル・五目並べのシーンを作り（モデルとフォントを割り当てる）、Samples~ に書き戻す
#   4. BuildDemo.WebGL でビルドする
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
unity="${UNITY:-/Applications/Unity/Hub/Editor/6000.6.3f1/Unity.app/Contents/MacOS/Unity}"
project="" out="" scenes_only=0 tests=0
while [ $# -gt 0 ]; do
  case "$1" in
    --unity) unity="$2"; shift 2 ;;
    --scenes-only) scenes_only=1; shift ;;
    --tests) tests=1; shift ;;
    -h|--help) sed -n '2,16p' "$0"; exit 0 ;;
    *) if [ -z "$project" ]; then project="$1"; elif [ -z "$out" ]; then out="$1"; else echo "unknown argument: $1" >&2; exit 1; fi; shift ;;
  esac
done
[ -n "$project" ] || { echo "usage: tools/build_webgl.sh <project> <out> [--unity <path>] [--scenes-only] [--tests]" >&2; exit 1; }
[ "$scenes_only" = 1 ] || [ -n "$out" ] || { echo "output folder is required" >&2; exit 1; }
[ -x "$unity" ] || { echo "Unity not found: $unity (set UNITY or --unity)" >&2; exit 1; }

run_unity() { # <ログ> <引数...>
  local log="$1"; shift
  if ! "$unity" -batchmode -nographics -projectPath "$project" -logFile "$log" "$@"; then
    echo "Unity failed; see $log" >&2
    grep -E "error CS|Exception|BuildDemo|SampleScenes" "$log" | head -40 >&2 || true
    exit 1
  fi
}

# 1. プロジェクト
if [ ! -d "$project/Assets" ]; then
  "$unity" -batchmode -nographics -createProject "$project" -quit -logFile "$project.create.log"
fi
project="$(cd "$project" && pwd)"
python3 - "$project/Packages/manifest.json" "$repo/Packages/com.gamemind.core" <<'EOF'
import json, sys
path, pkg = sys.argv[1], sys.argv[2]
with open(path) as fp:
    m = json.load(fp)
m.setdefault("dependencies", {})["com.gamemind.core"] = "file:" + pkg
m["dependencies"].setdefault("com.unity.test-framework", "1.6.0")
tests = m.setdefault("testables", [])
if "com.gamemind.core" not in tests:
    tests.append("com.gamemind.core")
with open(path, "w") as fp:
    json.dump(m, fp, indent=2)
    fp.write("\n")
EOF

# 2. サンプルとデモのファイル
mkdir -p "$project/Assets/Samples/GameMind"
rsync -a --delete "$repo/Packages/com.gamemind.core/Samples~/" "$project/Assets/Samples/GameMind/"
rsync -a "$repo/demo/WebGL/Assets/" "$project/Assets/"

# 3. シーン
run_unity "$project/scenes.log" -executeMethod SampleScenes.Create -quit
for game in Lanes CommandBattle Gomoku; do
  cp "$project/Assets/Samples/GameMind/$game/$game.unity" "$repo/Packages/com.gamemind.core/Samples~/$game/$game.unity"
done
python3 "$repo/tools/unity_meta.py" >/dev/null
[ "$scenes_only" = 1 ] && { echo "scenes written to Samples~"; exit 0; }

if [ "$tests" = 1 ]; then
  "$unity" -batchmode -nographics -projectPath "$project" -runTests -testPlatform EditMode \
    -testResults "$project/editmode-results.xml" -logFile "$project/tests.log" || { echo "EditMode tests failed; see $project/editmode-results.xml" >&2; exit 1; }
  grep -o 'total="[0-9]*" passed="[0-9]*" failed="[0-9]*"' "$project/editmode-results.xml" | head -1
fi

# 4. ビルド
mkdir -p "$out"
out="$(cd "$out" && pwd)"
GAMEMIND_DEMO_OUT="$out" run_unity "$project/build.log" -executeMethod BuildDemo.WebGL -quit
grep "BuildDemo:" "$project/build.log" || true
echo "WebGL build: $out"
