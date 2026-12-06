# -*- coding: utf-8 -*-
"""Записать ссылки загруженных файлов в local/coop_urls.json по sha256.
Ввод (stdin): строки "sha256 url" из ответа загрузки; файлы — из local/coop_upload.txt."""
import hashlib, io, json, os, sys
LOCAL = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "local"))
URLS = os.path.join(LOCAL, "coop_urls.json")
urls = json.load(io.open(URLS, encoding="utf-8")) if os.path.exists(URLS) else {}
by_sha = {}
for line in sys.stdin:
    p = line.split()
    if len(p) == 2:
        by_sha[p[0]] = p[1]
n = 0
for f in io.open(os.path.join(LOCAL, "coop_upload.txt"), encoding="utf-8").read().split("\n"):
    if f and os.path.exists(f):
        h = hashlib.sha256(open(f, "rb").read()).hexdigest()
        if h in by_sha:
            urls[os.path.basename(f)] = by_sha[h]; n += 1
io.open(URLS, "w", encoding="utf-8").write(json.dumps(urls, ensure_ascii=False, indent=0))
print("записано", n, "всего", len(urls))
