"""Adım 9: Koridor eşleşmeleri (counter) → out/counters.json (draft'ın ağırlığı, DENGE.md)

Kaynak: counterstats.net (MOBAFire), şampiyon başına bir sayfa: her koridorda şampiyonun genel kazanma oranı ve
rakiplerinin ona karşı kazanma oranı ("Win 55%") ile "Counter Rating" (kazanma oranından doğrusal: 6,0 = %55).
robots.txt şampiyon sayfalarına izin veriyor (2026-12-12 bakıldı); istekler arasında 3 sn beklenir, ham sayfalar
raw/counters/ altında önbellekte (tekrar çalıştırınca yeniden istenmez). Riot API anahtarı gerekmez.

Bu betik sadece ayrıştırır, normalleştirmez. Çıktı out/counters-<yama>.json (anlık görüntü; yenilemede eskiler
silinmez, 10_matchups.py hepsini ortalar). Yenilemek için raw/counters/ silinip betik yeniden çalıştırılır. İçerik:
  patch = sayfa başlığındaki yama ("for LoL Patch 16.24"; bütün sayfalarda aynı olmalı)
  base[koridor][şampiyon] = şampiyonun o koridordaki genel kazanma oranı (0-1)
  pairs = [{lane, champion, opponent, opponentWinRate, rating}]: rakip (opponent), şampiyona (champion) karşı
          o koridorda opponentWinRate kazanıyor. Her ikili iki sayfada da görünür (A'nın ve B'nin), ikisi de yazılır.
Örnek: Yasuo sayfası, mid: {"lane": "mid", "champion": "yasuo", "opponent": "annie", "opponentWinRate": 0.55, "rating": 6.0}

Sınırlar: oranlar tam yüzdeye yuvarlanmış, maç sayısı yok; sayfa sadece yeterince oynanan eşleşmeleri listeler.
Normalleştirme (şampiyonların genel gücünü çıkarmak) ve kademeler 10_matchups.py'de.

Kimlik: adın harfleri, küçük harf ("Kai'Sa" → "kaisa"), 06_champions.py ile aynı kural; sitenin adres biçimi
ayrı ("Aurelion Sol" → "aurelion-sol", "Kai'Sa" → "kaisa").

Çalıştırma:  python data-pipeline/09_counters.py
"""
import html
import json
import re
import sys
import time
from pathlib import Path

import requests

HERE = Path(__file__).parent
CACHE = HERE / "raw" / "counters"
OUT = HERE / "out"
POOL = HERE.parent / "data" / "champions.json"

SITE = "https://www.counterstats.net/league-of-legends"
HEADERS = {"User-Agent": "lol-draft-data-pipeline/1.0 (non-commercial hobby game; one request per champion)"}
DELAY = 3.0

# Sitenin koridor adı (bağlantıdaki) → bizim rol adlarımız (champions.json ile aynı).
LANES = {"top": "top", "jungle": "jg", "middle": "mid", "bottom": "adc", "support": "sup"}

# Bölüm başı: koridor adı ve şampiyonun o koridordaki genel kazanma oranı ("49.87% Win Rate").
PATCH = re.compile(r"for LoL Patch (\d+\.\d+)")
SECTION = re.compile(r'<span class="lane">([^<]+)</span><br/><span class="tag">([\d.]+)% Win Rate</span>')
# Rakip satırı: bağlantı (koridor oradan), rating ve rakibin kazanma oranı.
ROW = re.compile(
    r'href="/league-of-legends/[a-z0-9-]+/vs-([a-z0-9-]+)/([a-z]+)/all">.*?'
    r'<label>([\d.]+) <i.*?<span class="champion">([^<]+)</span>\s*<span class="win">Win <span class="b">(\d+)%',
    re.S)


def slug(name: str) -> str:
    """Sitenin adres biçimi: "Aurelion Sol" → "aurelion-sol", "Kai'Sa" → "kaisa", "Dr. Mundo" → "dr-mundo"."""
    return re.sub(r"[^a-z0-9]+", "-", name.lower().replace("'", "").replace(".", "")).strip("-")


def page(name: str) -> str:
    """Şampiyonun sayfası; önbellekte varsa oradan, yoksa siteden (ardından DELAY kadar bekler)."""
    CACHE.mkdir(parents=True, exist_ok=True)
    path = CACHE / f"{slug(name)}.html"
    if path.exists():
        return path.read_text(encoding="utf-8")
    r = requests.get(f"{SITE}/{slug(name)}", headers=HEADERS, timeout=30)
    r.raise_for_status()
    path.write_text(r.text, encoding="utf-8")
    time.sleep(DELAY)
    return r.text


def parse(text: str, champion: str, by_slug: dict[str, str]):
    """Sayfanın bölümleri: (koridor, genel kazanma oranı, [(rakip, rakibin kazanma oranı, rating)])."""
    starts = list(SECTION.finditer(text))
    for i, m in enumerate(starts):
        end = starts[i + 1].start() if i + 1 < len(starts) else len(text)
        rows, lane = {}, None
        for r in ROW.finditer(text, m.end(), end):
            opp_slug, site_lane, rating, _, win = r.groups()
            lane = LANES.get(site_lane)
            # "Best Picks" ve "Worst Picks" aynı listeyi iki sırayla verir: bağlantıyla tekilleştir. Havuz dışındaki
            # rakip (Locke, Zaahen, Yunara) atlanır.
            if opp_slug in by_slug and opp_slug not in rows:
                rows[opp_slug] = (by_slug[opp_slug], int(win) / 100, float(rating))
        if lane is not None:
            yield lane, float(m.group(2)) / 100, list(rows.values())


def main() -> int:
    # Windows konsolunda (cp1254) "→" yazılamıyor: çıktı UTF-8.
    sys.stdout.reconfigure(encoding="utf-8")
    pool =json.loads(POOL.read_text(encoding="utf-8"))
    champions = pool["champions"] if isinstance(pool, dict) else pool
    by_slug = {slug(c["name"]): c["id"] for c in champions}

    base: dict[str, dict[str, float]] = {lane: {} for lane in LANES.values()}
    pairs = []
    patches = set()
    for n, c in enumerate(champions, 1):
        text = html.unescape(page(c["name"]))
        if m := PATCH.search(text):
            patches.add(m.group(1))
        sections = list(parse(text, c["id"], by_slug))
        if not sections:
            print(f"UYARI: {c['name']} sayfasında koridor bölümü yok", file=sys.stderr)
        for lane, win_rate, rows in sections:
            base[lane][c["id"]] = win_rate
            for opponent, opp_win, rating in rows:
                pairs.append({"lane": lane, "champion": c["id"], "opponent": opponent,
                              "opponentWinRate": opp_win, "rating": rating})
        print(f"{n:3}/{len(champions)} {c['name']}: " + ", ".join(f"{lane} {len(rows)}" for lane, _, rows in sections))

    if len(patches) != 1:
        print(f"HATA: sayfalar tek bir yamadan değil: {sorted(patches)}", file=sys.stderr)
        return 1
    patch = patches.pop()

    OUT.mkdir(exist_ok=True)
    out = {"source": "counterstats.net", "patch": patch, "fetched": time.strftime("%Y-%m-%d"), "base": base, "pairs": pairs}
    target = OUT / f"counters-{patch}.json"
    target.write_text(json.dumps(out, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"{len(pairs)} satır, yama {patch} → out/{target.name}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
