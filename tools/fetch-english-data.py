#!/usr/bin/env python3
"""下载并生成英文单词补全词频数据。

数据来源：
  * SCOWL 2020.12.07（en-wl/wordlist）——英文词表与缩写词，许可为
    「任何目的均可使用，保留版权声明」的宽松条款（见 Data/licenses/scowl-COPYRIGHT.txt）；
  * google-10000-english——按 Google Web Trillion Word Corpus 词频排序的
    前 1 万英文词，仓库未附 LICENSE，README 说明其来源与公有领域主张；
    上游 Google n-gram 数据允许任何用途（建议致谢，见 sources.json 记录）。

生成物：
  src/HandwritingIme.Core/Data/english/frequency.txt.gz
    每行：小写单词<TAB>整数词频，按词频降序；仅含 a-z、撇号、连字符。

脚本只生成运行期派生数据，原始下载文件放在 tools/.cache/（已 gitignore）。
用法：
  python tools/fetch-english-data.py
  python tools/fetch-english-data.py --offline
  python tools/fetch-english-data.py --force
"""

from __future__ import annotations

import argparse
import collections
import gzip
import hashlib
import json
import re
import sys
import tarfile
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CACHE = ROOT / "tools" / ".cache"
DATA = ROOT / "src" / "HandwritingIme.Core" / "Data"
OUTPUT = DATA / "english" / "frequency.txt.gz"

SOURCES = {
    "scowl": {
        "project": "en-wl/wordlist (SCOWL 2020.12.07)",
        "url": "https://downloads.sourceforge.net/wordlist/scowl-2020.12.07.tar.gz",
        "file": "scowl-2020.12.07.tar.gz",
        "licenseUrl": "https://raw.githubusercontent.com/en-wl/wordlist/master/Copyright",
        "license": "Permissive: use/copy/modify/distribute/sell for any purpose, keep copyright notice.",
    },
    "google10000": {
        "project": "first20hours/google-10000-english",
        "url": "https://raw.githubusercontent.com/first20hours/google-10000-english/master/google-10000-english.txt",
        "file": "google-10000-english.txt",
        "licenseUrl": "https://github.com/first20hours/google-10000-english",
        "license": (
            "Repo carries no LICENSE file; README states the list is the 10k most common "
            "English words from Google's Trillion Word Corpus. Upstream Google n-gram data "
            "may be freely used for any purpose with appreciated acknowledgement."
        ),
    },
}

# SCOWL size 越小越常用；文件是「增量」而不是累计，需要全部读入后取最小 size。
WORD_SIZES = [(10, "english-words.10"), (20, "english-words.20"), (35, "english-words.35"),
              (40, "english-words.40"), (50, "english-words.50")]
CONTRACTION_SIZES = [(10, "english-contractions.10"), (35, "english-contractions.35"),
                     (40, "english-contractions.40"), (50, "english-contractions.50")]

# 未进入 Google 前 1 万时，按 SCOWL 常用度档位给一个低于真实词频的兜底值。
TIER_FREQUENCIES = {10: 8_000_000, 20: 6_000_000, 35: 4_000_000, 40: 2_000_000, 50: 500_000}

# SCOWL 的缩写词文件覆盖面有限，补一些日常输入常见、拼写无争议的缩写。
CURATED_CONTRACTIONS = {
    "i'm", "i've", "i'll", "i'd", "who's", "who're", "who've", "who'll", "who'd",
    "you're", "you've", "you'll", "you'd", "he's", "she's", "it's", "we're", "we've",
    "we'll", "we'd", "they're", "they've", "they'll", "they'd", "that's", "there's",
    "what's", "here's", "let's", "y'all", "ma'am", "o'clock", "don't", "can't",
    "won't", "isn't", "aren't", "wasn't", "weren't", "hasn't", "haven't", "hadn't",
    "doesn't", "didn't", "couldn't", "shouldn't", "wouldn't", "mustn't", "needn't",
    "ain't",
}

# SCOWL 主词表不含连字符复合词；保留少量高频、拼写固定的词，保证 well-known 可补全。
CURATED_HYPHENS = {
    "well-known", "e-mail", "e-commerce", "up-to-date", "long-term", "short-term",
    "real-time", "high-quality", "low-cost", "self-service", "user-friendly",
    "state-of-the-art", "twenty-one", "twenty-two", "mother-in-law", "check-in",
    "sign-in", "sign-up", "log-in", "follow-up", "on-line", "off-line",
    "co-operate", "re-enter", "re-use", "one-third", "two-thirds",
}

WORD_PATTERN = re.compile(r"^[a-z][a-z'\-]*$")
CONTRACTION_PATTERN = re.compile(r"n't$|'re$|'ve$|'ll$|'d$|'m$")


def log(message: str) -> None:
    print(message, flush=True)


def download(name: str, force: bool, offline: bool) -> Path:
    source = SOURCES[name]
    path = CACHE / source["file"]
    if path.exists() and not force:
        return path
    if offline:
        raise SystemExit(f"缺少缓存文件 {path}；请去掉 --offline 重新运行。")

    CACHE.mkdir(parents=True, exist_ok=True)
    log(f"下载 {source['project']} …")
    tmp = path.with_suffix(path.suffix + ".part")
    with urllib.request.urlopen(source["url"], timeout=180) as response, tmp.open("wb") as handle:
        while True:
            chunk = response.read(1 << 20)
            if not chunk:
                break
            handle.write(chunk)
    tmp.replace(path)
    return path


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def load_rank(path: Path) -> dict[str, int]:
    """Google 前 1 万词 → 名词频排名（0 为最高频）。"""
    ranks: dict[str, int] = {}
    with path.open(encoding="utf-8") as handle:
        for index, line in enumerate(handle):
            word = line.strip().lower()
            if word:
                ranks.setdefault(word, index)
    return ranks


def load_scowl(path: Path) -> tuple[dict[str, int], str]:
    """返回 {小写单词: 最小 size 档位} 与 SCOWL Copyright 原文。"""
    words: dict[str, int] = {}
    copyright_text = ""
    with tarfile.open(path, "r:gz") as archive:
        # SCOWL 词表是 ISO-8859-1；ASCII 以外的字符随后会被过滤。
        for size, filename in WORD_SIZES + CONTRACTION_SIZES:
            member = next((m for m in archive.getmembers() if m.name.endswith("/final/" + filename)), None)
            if member is None:
                raise SystemExit(f"SCOWL 包中未找到 final/{filename}")
            for raw in archive.extractfile(member).read().decode("latin-1").splitlines():
                word = raw.strip().lower()
                if word and (word not in words or size < words[word]):
                    words[word] = size

        copyright_member = next((m for m in archive.getmembers() if m.name.endswith("/Copyright")), None)
        if copyright_member is not None:
            copyright_text = archive.extractfile(copyright_member).read().decode("latin-1")
    return words, copyright_text


def keep_word(word: str) -> bool:
    if not 1 <= len(word) <= 24 or not WORD_PATTERN.match(word):
        return False
    if len(word) == 1:
        return word in {"a", "i"}
    if "'" in word:
        if word in CURATED_CONTRACTIONS:
            return True
        # 撇号只保留缩写，丢弃 ability's / d'art 这类所有格与外来词。
        return bool(CONTRACTION_PATTERN.search(word)) and not word.endswith("'s")
    if "-" in word:
        return word in CURATED_HYPHENS
    return True


def build_entries(scowl: dict[str, int], ranks: dict[str, int]) -> list[tuple[str, int]]:
    kept = {word: size for word, size in scowl.items() if keep_word(word)}
    for word in CURATED_CONTRACTIONS | CURATED_HYPHENS:
        kept.setdefault(word, 10)

    def frequency(word: str, size: int) -> int:
        # Google 词表把撇号/连字符去掉了（don't → dont），这里按同样方式对齐。
        rank = ranks.get(word.replace("'", "").replace("-", ""))
        if rank is not None:
            return 10_000_000 - rank * 100
        return TIER_FREQUENCIES[size]

    entries = [(word, frequency(word, size)) for word, size in kept.items()]
    entries.sort(key=lambda item: (-item[1], item[0]))
    return entries


def write_gzip(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("wb") as raw:
        with gzip.GzipFile(fileobj=raw, mode="wb", compresslevel=9, mtime=0) as handle:
            handle.write(text.encode("utf-8"))


def update_sources(payload: dict, *, scowl_path: Path, google_path: Path,
                   output_path: Path, entries: list[tuple[str, int]]) -> None:
    path = DATA / "sources.json"
    metadata = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {}
    metadata["english"] = payload
    metadata["english"]["sources"]["scowl"]["sha256"] = sha256(scowl_path)
    metadata["english"]["sources"]["google10000"]["sha256"] = sha256(google_path)
    metadata["english"]["output"] = {
        "path": "english/frequency.txt.gz",
        "sha256": sha256(output_path),
        "bytes": output_path.stat().st_size,
        "words": len(entries),
    }
    path.write_text(json.dumps(metadata, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(description="生成英文单词补全词频数据")
    parser.add_argument("--offline", action="store_true", help="只使用 tools/.cache 中的缓存文件")
    parser.add_argument("--force", action="store_true", help="强制重新下载")
    args = parser.parse_args()

    scowl_path = download("scowl", args.force, args.offline)
    google_path = download("google10000", args.force, args.offline)

    log("解析词表 …")
    ranks = load_rank(google_path)
    scowl, copyright_text = load_scowl(scowl_path)
    entries = build_entries(scowl, ranks)
    log(f"  Google 排名词 {len(ranks)}，SCOWL 候选 {len(scowl)}，最终词条 {len(entries)}")

    text = "".join(f"{word}\t{frequency}\n" for word, frequency in entries)
    write_gzip(OUTPUT, text)

    # 许可证原文随数据分发，便于再分发时一并保留。
    licenses = DATA / "licenses"
    licenses.mkdir(parents=True, exist_ok=True)
    (licenses / "scowl-COPYRIGHT.txt").write_text(copyright_text, encoding="utf-8")
    (licenses / "google-10000-english-NOTICE.txt").write_text(
        "google-10000-english\n"
        "===================\n\n"
        "URL: https://github.com/first20hours/google-10000-english\n"
        "原始文件: google-10000-english.txt\n"
        "SHA-256: " + sha256(google_path) + "\n\n"
        "该仓库未附 LICENSE 文件。README 说明：本列表是 Google Web Trillion Word\n"
        "Corpus 中词频最高的 1 万个英文词，按 n-gram 词频排序；仓库以公有领域/无限制\n"
        "使用的主张发布（README 未附加许可限制）。上游 Google n-gram 数据的使用条款为\n"
        "「any purpose 均可自由使用，致谢 Google Books Ngram Viewer 与链接\n"
        "http://books.google.com/ngrams 会被感谢」。\n\n"
        "本工程只使用其词序（排名）作为词频信号，不复制任何 Google 原始语料；\n"
        "词表本身来自 SCOWL（宽松许可，见 scowl-COPYRIGHT.txt）。\n",
        encoding="utf-8",
    )

    payload = {
        "generatedBy": "tools/fetch-english-data.py",
        "license": "SCOWL 宽松许可 + google-10000-english 公有领域主张（详见 sources）",
        "sources": {
            name: {
                "project": source["project"],
                "url": source["url"],
                "licenseUrl": source["licenseUrl"],
                "license": source["license"],
            }
            for name, source in SOURCES.items()
        },
        "counts": {
            "words": len(entries),
            "googleRanked": sum(1 for word, _ in entries
                                if word.replace("'", "").replace("-", "") in ranks),
            "apostropheWords": sum(1 for word, _ in entries if "'" in word),
            "hyphenWords": sum(1 for word, _ in entries if "-" in word),
        },
        "transformations": [
            "词表：SCOWL english-words 10/20/35/40/50 与 english-contractions 10/35/40/50 的并集；"
            "仅保留小写 ASCII 字母、撇号、连字符，长度 1..24（单字母只保留 a/i）。",
            "撇号：只保留常见缩写（n't/'re/'ve/'ll/'d/'m 及人工白名单），丢弃所有格 ability's 与外来词。",
            "连字符：SCOWL 主词表不含复合词，仅补入人工挑选的 27 个高频固定拼写（如 well-known）。",
            "词频：命中 google-10000-english 排名 r 时取 10,000,000-100r；否则按 SCOWL size 档位取 8M/6M/4M/2M/0.5M。"
            "Google 排名的查表键会去掉撇号与连字符（don't → dont）。",
            "压缩：gzip level 9，mtime=0，运行期 .NET GZipStream 解压。",
        ],
    }
    update_sources(payload, scowl_path=scowl_path, google_path=google_path,
                   output_path=OUTPUT, entries=entries)

    raw_bytes = len(text.encode("utf-8"))
    log("生成完成：")
    log(f"  {OUTPUT.relative_to(ROOT)}  {OUTPUT.stat().st_size / 1024:.1f} KiB "
        f"(raw {raw_bytes / 1024:.1f} KiB, {len(entries)} 词条)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
