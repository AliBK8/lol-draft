"""Adım 10: Koridor eşleşme kademeleri → data/matchups.json (oyunun okuduğu dosya; draft'ın ağırlığı, DENGE.md)

Girdi: out/counters-<yama>.json anlık görüntüleri (09_counters.py). Hepsi ortalanır: tek bir yamanın tuhaflığı kalıcı
counter'a dönüşmesin (yenileme: 09'u yeni yamada çalıştır, sonra bunu).

Her anlık görüntüde, her koridorda, her ikili {X, Y} için saf eşleşme etkisi (kazanma oranı puanı):
  m = Y'nin X'e karşı kazanma oranı (iki sayfanın ortalaması: X'in sayfasından w, Y'nin sayfasından 1 − w')
  beklenen = 0,5 + (Y'nin koridordaki genel oranı − X'in genel oranı)   (şampiyonların genel gücü, yani meta)
  etki = m − beklenen
Genel gücü çıkarmak meta'nın büyük kısmını atar: kalan kitin kite karşı durumu (range vs melee, true damage vs tank),
yamalar boyunca daha durağan. Şampiyonun genel gücü oyunda kendi tasarımımız (e/m/l, etiketler), veriden gelmez.

Kademe (motor ham sayıyı değil kademeyi kullanır; küçük yama kaymaları kademeyi değiştirmez):
  |etki| ≥ 5 puan → 2 (sert counter) · ≥ 2,5 → 1 (counter) · altı → yazılmaz (nötr)
Örnek: Kled vs Olaf, top: Kled %59 kazanıyor, ikisinin genel oranı yakın → etki +9 → Kled > Olaf, kademe 2.

Koridorlar: top, mid, adc (adc vs adc), sup (sup vs sup). Jungle sonraki adımda (orman farmı ve istila; DENGE.md).
Sadece havuzdaki şampiyonlar. Koridorda verisi olmayan ikili (seyrek eşleşme, rol dışı) oyunda 0.

Çıktı biçimi (koridor: top, jg, mid, adc, sup): lanes[koridor] = [[kazanan, kaybeden, kademe, etki], ...] (etki bilgi için; motor kademeye bakar).

Çalıştırma:  python data-pipeline/10_matchups.py
"""
import json
import sys
from collections import defaultdict
from pathlib import Path

HERE = Path(__file__).parent
OUT = HERE / "out"
POOL = HERE.parent / "data" / "champions.json"
TARGET = HERE.parent / "data" / "matchups.json"

LANES = ["top", "jg", "mid", "adc", "sup"]  # jg: 2026-12-13 ormancı eşleşmesi (§8.80)
COUNTER = 0.025   # kademe 1 eşiği (kazanma oranı, 2,5 puan)
HARD = 0.05       # kademe 2 eşiği (5 puan)


def effects(snapshot: dict, pool: set[str]) -> dict[tuple[str, str, str], float]:
    """(koridor, X, Y) → Y'nin X'e karşı saf etkisi; X < Y sırasıyla tek kayıt (ters yön = eksi)."""
    base = snapshot["base"]
    won = {(p["lane"], p["champion"], p["opponent"]): p["opponentWinRate"] for p in snapshot["pairs"]}
    result = {}
    for (lane, x, y), w in won.items():
        if lane not in LANES or x > y or x not in pool or y not in pool:
            continue
        if x not in base[lane] or y not in base[lane]:
            continue
        back = won.get((lane, y, x))
        m = (w + (1 - back)) / 2 if back is not None else w
        result[(lane, x, y)] = m - (0.5 + base[lane][y] - base[lane][x])
    # Sadece Y'nin sayfasında görünen ikili (X'in sayfası listelememiş): tersinden.
    for (lane, y, x), w in won.items():
        if lane in LANES and x < y and (lane, x, y) not in result and x in pool and y in pool \
                and x in base[lane] and y in base[lane]:
            result[(lane, x, y)] = (1 - w) - (0.5 + base[lane][y] - base[lane][x])
    return result


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8")
    snapshots = sorted(OUT.glob("counters-*.json"))
    if not snapshots:
        print("out/counters-*.json yok: önce 09_counters.py", file=sys.stderr)
        return 1

    pool_file = json.loads(POOL.read_text(encoding="utf-8"))
    champions = pool_file["champions"] if isinstance(pool_file, dict) else pool_file
    pool = {c["id"] for c in champions}

    # Anlık görüntülerin ortalaması: ikili hangi görüntülerde varsa onların ortalaması.
    sums: dict[tuple[str, str, str], list[float]] = defaultdict(list)
    patches = []
    for path in snapshots:
        snapshot = json.loads(path.read_text(encoding="utf-8"))
        patches.append(snapshot["patch"])
        for key, e in effects(snapshot, pool).items():
            sums[key].append(e)

    lanes: dict[str, list] = {lane: [] for lane in LANES}
    for (lane, x, y), values in sums.items():
        e = sum(values) / len(values)
        tier = 2 if abs(e) >= HARD else 1 if abs(e) >= COUNTER else 0
        if tier:
            winner, loser = (y, x) if e > 0 else (x, y)
            lanes[lane].append([winner, loser, tier, round(abs(e) * 100, 1)])

    for lane in LANES:
        lanes[lane].sort(key=lambda r: (-r[3], r[0], r[1]))
        hard = sum(1 for r in lanes[lane] if r[2] == 2)
        known = sum(1 for k in sums if k[0] == lane)
        print(f"{lane}: {known} ikili verili, {len(lanes[lane]) - hard} counter, {hard} sert counter")

    # Elle okunabilsin: koridor başına satır satır.
    lines = ["{",
             f'  "source": "counterstats.net",',
             f'  "patches": {json.dumps(patches)},',
             f'  "thresholds": {{ "counter": {COUNTER * 100}, "hard": {HARD * 100} }},',
             '  "lanes": {']
    for i, lane in enumerate(LANES):
        rows = ",\n".join(f"      {json.dumps(r)}" for r in lanes[lane])
        lines.append(f'    "{lane}": [\n{rows}\n    ]' + ("," if i < len(LANES) - 1 else ""))
    lines += ["  }", "}", ""]
    TARGET.write_text("\n".join(lines), encoding="utf-8")
    print(f"yamalar {', '.join(patches)} → data/matchups.json")
    return 0


if __name__ == "__main__":
    sys.exit(main())
