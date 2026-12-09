#!/usr/bin/env python3
"""サンプル（レーン攻城戦・コマンドバトル）に入れる日本語フォントを、使う字だけに絞って作る。

WebGL の既定のフォントには日本語の字がない（M6）。そこで SIL Open Font License のフォントを同梱するが、
そのままだと 1 本 3 MB 前後あるので、サンプルと説明可能 AI の文章に出てくる字（＋かな・英数字・記号）だけに絞る。

元のフォント（どちらも OFL 1.1）:
  M PLUS Rounded 1c Medium  https://github.com/coz-m/MPLUS_FONTS          （本文）
  Dela Gothic One           https://github.com/syakuzen/DelaGothic         （見出し・数字）

使い方（fontTools が必要: pip install fonttools）:
  python3 tools/subset_fonts.py --src <元のフォントのあるフォルダ>   # 作り直す
  python3 tools/subset_fonts.py --check                               # 同梱のフォントに足りない字がないか調べる

文字の集め方: Packages/com.gamemind.core の Samples~ と Runtime/Explainability の .cs の文字列、
dotnet/GameMind.Samples の .cs、それにかな・英数字・よく使う記号。UI の文字列を足したら作り直すこと。
"""
import argparse
import glob
import os
import shutil
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
PKG = os.path.join(ROOT, "Packages", "com.gamemind.core")
TARGETS = [os.path.join(PKG, "Samples~", "Lanes", "Fonts"), os.path.join(PKG, "Samples~", "CommandBattle", "Fonts")]
FONTS = [
    # (元のファイル名, 同梱するファイル名, ライセンスのファイル名)
    ("MPLUSRounded1c-Medium.ttf", "MPLUSRounded1c-Medium-Subset.ttf", "OFL-MPLUSRounded1c.txt"),
    ("DelaGothicOne-Regular.ttf", "DelaGothicOne-Subset.ttf", "OFL-DelaGothicOne.txt"),
]
SOURCES = [
    os.path.join(PKG, "Samples~", "**", "*.cs"),
    os.path.join(PKG, "Runtime", "Explainability", "*.cs"),
    os.path.join(ROOT, "dotnet", "GameMind.Samples", "**", "*.cs"),
]


def base_chars():
    chars = set(chr(c) for c in range(0x20, 0x7F))
    chars |= set(chr(c) for c in range(0x3041, 0x3097))  # ひらがな
    chars |= set(chr(c) for c in range(0x30A1, 0x30FB))  # カタカナ
    chars |= set(chr(c) for c in range(0x3000, 0x3020))  # 和文の約物
    chars |= set(chr(c) for c in range(0xFF01, 0xFF5F))  # 全角英数字・記号
    chars |= set("ー〜・…‥―─│×÷±→←↑↓▲▼▶◀△▽○●◎◇◆□■☆★♪％")
    return chars


def source_chars():
    chars = set()
    for pattern in SOURCES:
        for path in glob.glob(pattern, recursive=True):
            with open(path, encoding="utf-8") as fp:
                chars |= set(fp.read())
    return set(c for c in chars if ord(c) >= 0x20 and c not in "\t\r\n")


def wanted():
    return base_chars() | source_chars()


def subset(src, dst, chars):
    from fontTools import subset as fts
    from fontTools.ttLib import TTFont
    font = TTFont(src)
    cmap = font.getBestCmap()
    have = [c for c in sorted(chars) if ord(c) in cmap]
    missing = [c for c in sorted(chars) if ord(c) not in cmap and ord(c) > 0x7F]
    opts = fts.Options()
    opts.layout_features = ["*"]
    opts.name_IDs = ["*"]
    opts.notdef_outline = True
    opts.glyph_names = False
    opts.hinting = False
    sub = fts.Subsetter(options=opts)
    sub.populate(text="".join(have))
    sub.subset(font)
    font.save(dst)
    return missing


def check():
    from fontTools.ttLib import TTFont
    chars = wanted()
    bad = 0
    for target in TARGETS:
        for _, name, _ in FONTS:
            path = os.path.join(target, name)
            if not os.path.exists(path):
                print("missing font:", os.path.relpath(path, ROOT))
                bad += 1
                continue
            cmap = TTFont(path).getBestCmap()
            lack = [c for c in sorted(chars) if ord(c) not in cmap and ord(c) > 0x7F and not c.isspace()]
            # 元のフォントにない字は作り直しても入らないので、本文のフォントだけ厳しく見る
            if lack and "MPLUS" in name:
                print(os.path.relpath(path, ROOT), "lacks", len(lack), "chars:", "".join(lack[:80]))
                bad += 1
    if bad:
        print("フォントを作り直してください: python3 tools/subset_fonts.py --src <dir>")
        return 1
    print("fonts ok (" + str(len(chars)) + " chars)")
    return 0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", help="元のフォントのあるフォルダ")
    ap.add_argument("--check", action="store_true")
    args = ap.parse_args()
    if args.check:
        return check()
    if not args.src:
        ap.error("--src か --check を指定してください")
    chars = wanted()
    for target in TARGETS:
        os.makedirs(target, exist_ok=True)
    for src_name, dst_name, license_name in FONTS:
        src = os.path.join(args.src, src_name)
        first = os.path.join(TARGETS[0], dst_name)
        missing = subset(src, first, chars)
        for target in TARGETS[1:]:
            shutil.copyfile(first, os.path.join(target, dst_name))
        lic = os.path.join(args.src, license_name)
        if os.path.exists(lic):
            for target in TARGETS:
                shutil.copyfile(lic, os.path.join(target, license_name))
        print(f"{dst_name}: {os.path.getsize(first):,} bytes, {len(chars)} chars wanted, {len(missing)} not in the font"
              + (": " + "".join(missing[:60]) if missing else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
