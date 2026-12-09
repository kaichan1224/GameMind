#!/usr/bin/env python3
"""UPM パッケージの .meta ファイルを生成・検査する。

git URL で導入したパッケージは読み取り専用なので、Unity は .meta を作れない。.meta がないファイルは無視され、
シーンやアセットからスクリプトを GUID で参照できなくなる。そこで、パッケージ内のパスから決まる固定の GUID
（md5("com.gamemind.core/" + 相対パス)）で .meta を作っておく。

使い方:
  python3 tools/unity_meta.py          # 足りない .meta を作り、対応するファイルのない .meta を消す
  python3 tools/unity_meta.py --check  # 足りない・余分な .meta があれば一覧を出して終了コード 1（CI 用）
"""
import hashlib
import os
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Packages", "com.gamemind.core")
PACKAGE = "com.gamemind.core"
IMPORTER_SCRIPT = "Editor/GmmImporter.cs"


def guid(rel):
    return hashlib.md5((PACKAGE + "/" + rel).encode("utf-8")).hexdigest()


def footer():
    return "  userData: \n  assetBundleName: \n  assetBundleVariant: \n"


def meta_for(rel, is_dir):
    g = guid(rel)
    head = "fileFormatVersion: 2\nguid: " + g + "\n"
    if is_dir:
        return head + "folderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n" + footer()
    ext = os.path.splitext(rel)[1].lower()
    if ext == ".cs":
        return (head + "MonoImporter:\n  externalObjects: {}\n  serializedVersion: 2\n  defaultReferences: []\n"
                "  executionOrder: 0\n  icon: {instanceID: 0}\n" + footer())
    if ext == ".asmdef":
        return head + "AssemblyDefinitionImporter:\n  externalObjects: {}\n" + footer()
    if ext in (".json", ".md", ".txt"):
        return head + "TextScriptImporter:\n  externalObjects: {}\n" + footer()
    if ext == ".gmm":
        return (head + "ScriptedImporter:\n  internalIDToNameTable: []\n  externalObjects: {}\n  serializedVersion: 2\n" + footer()
                + "  script: {fileID: 11500000, guid: " + guid(IMPORTER_SCRIPT) + ", type: 3}\n"
                "  verifyOnImport: 1\n  tolerance: 0.001\n  lastVerifiedDifference: -1\n")
    if ext in (".ttf", ".otf"):
        return (head + "TrueTypeFontImporter:\n  externalObjects: {}\n  serializedVersion: 4\n  fontSize: 16\n"
                "  forceTextureCase: -2\n  characterSpacing: 0\n  characterPadding: 1\n  includeFontData: 1\n"
                "  fontNames: []\n  fallbackFontReferences: []\n  customCharacters: \n  fontRenderingMode: 0\n"
                "  ascentCalculationMode: 1\n  useLegacyBoundsCalculation: 0\n  shouldRoundAdvanceValue: 1\n"
                "  subsetRecipes: []\n" + footer())
    if ext == ".asset":
        return head + "NativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 11400000\n" + footer()
    return head + "DefaultImporter:\n  externalObjects: {}\n" + footer()


def walk():
    """(相対パス, ディレクトリか) を列挙する。Samples~ 自体は Unity が無視するので .meta を作らないが、中身には作る。"""
    for dirpath, dirnames, filenames in os.walk(ROOT):
        dirnames[:] = sorted(d for d in dirnames if not d.startswith(".") and d not in ("bin", "obj"))
        rel_dir = os.path.relpath(dirpath, ROOT)
        for d in dirnames:
            rel = os.path.normpath(os.path.join(rel_dir, d)).replace(os.sep, "/")
            if rel.endswith("~"):
                continue
            yield rel, True
        for f in sorted(filenames):
            if f.startswith(".") or f.endswith(".meta"):
                continue
            rel = os.path.normpath(os.path.join(rel_dir, f)).replace(os.sep, "/")
            yield rel, False


def main():
    check = "--check" in sys.argv
    missing, orphans = [], []
    expected = set()
    for rel, is_dir in walk():
        meta = os.path.join(ROOT, rel + ".meta")
        expected.add(os.path.normpath(meta))
        if not os.path.exists(meta):
            missing.append(rel)
            if not check:
                with open(meta, "w", newline="\n") as fp:
                    fp.write(meta_for(rel, is_dir))
    for dirpath, dirnames, filenames in os.walk(ROOT):
        dirnames[:] = [d for d in dirnames if not d.startswith(".")]
        for f in filenames:
            if f.endswith(".meta"):
                p = os.path.normpath(os.path.join(dirpath, f))
                if p not in expected:
                    orphans.append(os.path.relpath(p, ROOT))
                    if not check:
                        os.remove(p)
    if check:
        for m in missing:
            print("missing .meta: " + m)
        for o in orphans:
            print("orphan .meta: " + o)
        if missing or orphans:
            print("run: python3 tools/unity_meta.py")
            return 1
        print("all .meta files present")
        return 0
    print("created %d .meta, removed %d orphan .meta" % (len(missing), len(orphans)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
