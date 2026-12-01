"""Adım 8: Konum ölçümleri (DESIGN.md §1 "Konumlu simülasyon", taslak docs/KONUM.md)

Motor konumlu simülasyona geçerken üç sorunun gerçek oyundaki cevabı:
  A. Savaşa katılım ↔ yürüme süresi: savaş başladığında X saniye yürüme uzağındaki oyuncu savaşa katılıyor mu, ne kadar geç?
  B. Kule: kuleler yanında şampiyon yokken (sadece minyonla) düşüyor mu?
  C. Rol × faz: oyuncular zamanlarının ne kadarını hangi bölgede geçiriyor (kendi/rakip adlandırmasıyla)?

Konum (kavram): timeline'da her oyuncunun dakikada bir konumu var (participantFrames). Arası boş; kill, kule ve
elit canavar olaylarında katil, kurban ve asistlerin o anki yeri de bilinir (olayın konumu). Bu örneklerin arasında
doğrusal ara değer. Kaba ama yön verir: dakikada bir konum, oyuncunun dakika içinde nereye gidip geldiğini bilmez.

Yürüme süresi: düz çizgi değil, haritanın yürünebilir ızgarasında (web/src/match/navgrid.json, ekranın kullandığı)
en kısa yol, LoL hızıyla (~345 birim/sn; harita biriminde 13,8/sn). Savaş merkezinden bir kez Dijkstra.

Savaş: 07_fights.py ile aynı (kill zinciri ≤ 12 sn, ≤ 2500 birim; iki tarafta en az 3 kişi görünen takım savaşı).
Katıldı: savaşın kill'lerinde katil, kurban ya da asist olarak görünüyor. Kill'e karışmadan orada duran görünmez
(katılım biraz az sayılır). Savaş başı: ilk kill'den SETUP sn önce (gerçek savaş kill'den önce başlar).
Ölü: kill'den sonra kaba yeniden doğma süresi kadar (dakikaya göre) sayılmaz.

Sadece dereceli tek/çift (queue 420), 15 dakikadan uzun maçlar (05, 07 ile aynı süzgeç).
Çalıştırma:  python data-pipeline/08_positions.py   → ekranda tablolar, out/positions.json
"""
import heapq
import json
import math
import sys
from bisect import bisect_left
from pathlib import Path

HERE = Path(__file__).parent
RAW = HERE / "raw"
OUT = HERE / "out"
NAVGRID = HERE.parent / "web" / "src" / "match" / "navgrid.json"

RANKED_SOLO = 420
MIN_SECONDS = 15 * 60
CHAIN_SECONDS = 12
CHAIN_DISTANCE = 2500
TEAMFIGHT_SIDE = 3
SETUP = 5                      # savaş başı: ilk kill'den bu kadar sn önce
WALK = 345 * 600 / 14990       # harita birimi / sn (geometry.ts WALK_SPEED)
WALK_BUCKETS = [0, 10, 20, 30, 45, 60, 90]
PHASES = [(0, 8), (8, 14), (14, 25), (25, 99)]
ROLES = ["TOP", "JUNGLE", "MIDDLE", "BOTTOM", "UTILITY"]
TOWER_NEAR = 15                # kuleye bu kadar sn yürüme içinde olan "yanında" sayılır


def respawn(minute: float) -> float:
    # Kaba yeniden doğma süresi (sn): erken ~10, 30. dk'da ~55. Ölü sayılan aralık için yeter.
    return min(60.0, 8 + 1.6 * minute)


def to_map(x: float, y: float) -> tuple[float, float]:
    # geometry.ts riot(): x -120…14870, y -120…14980, y ters.
    return (x + 120) / 14990 * 600, 600 - (y + 120) / 15100 * 600


# --- Yürünebilir ızgara ve en kısa yol ---
grid = json.loads(NAVGRID.read_text(encoding="utf-8"))
N, CELL = grid["size"], grid["cell"]
OPEN = [[c == "." for c in row] for row in grid["rows"]]
STEPS = [(1, 0, 1), (-1, 0, 1), (0, 1, 1), (0, -1, 1), (1, 1, 1.4142), (1, -1, 1.4142), (-1, 1, 1.4142), (-1, -1, 1.4142)]


def cell_of(p: tuple[float, float]) -> tuple[int, int]:
    cx = min(N - 1, max(0, int(p[0] // CELL)))
    cy = min(N - 1, max(0, int(p[1] // CELL)))
    if OPEN[cy][cx]:
        return cx, cy
    for r in range(1, N):  # en yakın açık hücre
        for y in range(cy - r, cy + r + 1):
            for x in range(cx - r, cx + r + 1):
                if 0 <= x < N and 0 <= y < N and max(abs(x - cx), abs(y - cy)) == r and OPEN[y][x]:
                    return x, y
    return cx, cy


def walk_seconds_from(center: tuple[float, float]) -> list[list[float]]:
    """Merkezden her hücreye yürüme süresi (sn): Dijkstra."""
    inf = float("inf")
    dist = [[inf] * N for _ in range(N)]
    sx, sy = cell_of(center)
    dist[sy][sx] = 0.0
    heap = [(0.0, sx, sy)]
    while heap:
        d, x, y = heapq.heappop(heap)
        if d > dist[y][x]:
            continue
        for dx, dy, w in STEPS:
            nx, ny = x + dx, y + dy
            if not (0 <= nx < N and 0 <= ny < N) or not OPEN[ny][nx]:
                continue
            if dx and dy and (not OPEN[y][nx] or not OPEN[ny][x]):
                continue
            nd = d + w
            if nd < dist[ny][nx]:
                dist[ny][nx] = nd
                heapq.heappush(heap, (nd, nx, ny))
    return [[v * CELL / WALK for v in row] for row in dist]


def walk_time(table: list[list[float]], p: tuple[float, float]) -> float:
    x, y = cell_of(p)
    return table[y][x]


# --- Bölgeler (zones.json, 15×15, 1000 birim) ---
zones = json.loads((OUT / "zones.json").read_text(encoding="utf-8"))


def zone_name(x: float, y: float, team: int) -> str:
    col = min(zones["grid"] - 1, max(0, int(x // zones["cell"])))
    row = min(zones["grid"] - 1, max(0, int(y // zones["cell"])))
    name = zones["zones"][zones["cells"][row][col]]
    own, enemy = ("blue", "red") if team == 100 else ("red", "blue")
    return name.replace(f"_{own}", "_own").replace(f"_{enemy}", "_enemy")


# --- Konum örnekleri ---
class Track:
    def __init__(self) -> None:
        self.samples: list[tuple[float, float, float]] = []  # (t sn, x, y) Riot

    def add(self, t: float, x: float, y: float) -> None:
        self.samples.append((t, x, y))

    def done(self) -> None:
        self.samples.sort()
        self.times = [s[0] for s in self.samples]

    def at(self, t: float) -> tuple[float, float]:
        i = bisect_left(self.times, t)
        if i <= 0:
            return self.samples[0][1:]
        if i >= len(self.samples):
            return self.samples[-1][1:]
        (t0, x0, y0), (t1, x1, y1) = self.samples[i - 1], self.samples[i]
        f = 0 if t1 == t0 else (t - t0) / (t1 - t0)
        return x0 + (x1 - x0) * f, y0 + (y1 - y0) * f


def chains(kills: list[dict]) -> list[list[dict]]:
    fights: list[list[dict]] = []
    for kill in kills:
        if fights:
            last = fights[-1]
            cx = sum(k["position"]["x"] for k in last) / len(last)
            cy = sum(k["position"]["y"] for k in last) / len(last)
            if (kill["timestamp"] - last[-1]["timestamp"] <= CHAIN_SECONDS * 1000
                    and math.hypot(kill["position"]["x"] - cx, kill["position"]["y"] - cy) <= CHAIN_DISTANCE):
                last.append(kill)
                continue
        fights.append([kill])
    return fights


def bucket(seconds: float) -> int:
    return max(b for b in WALK_BUCKETS if seconds >= b)


def pct(part: float, total: float) -> str:
    return "—" if total == 0 else f"%{100 * part / total:.0f}"


def main() -> None:
    sys.stdout.reconfigure(encoding="utf-8")
    games = 0
    # A: kova → [aday, katıldı, gecikmeler]
    join = {b: [0, 0, []] for b in WALK_BUCKETS}
    join_obj = {b: [0, 0] for b in WALK_BUCKETS}
    fights_n = 0
    # B
    towers = 0
    tower_minion_only = 0
    tower_involved: list[int] = []
    tower_near: list[int] = []
    # C: (rol, faz) → bölge → saniye
    occupancy: dict[str, dict[str, float]] = {}

    for match_file in sorted(RAW.glob("*.json")):
        if match_file.name.endswith("_tl.json"):
            continue
        timeline_file = match_file.with_name(match_file.stem + "_tl.json")
        if not timeline_file.exists():
            continue
        match = json.loads(match_file.read_text(encoding="utf-8"))["info"]
        if match["queueId"] != RANKED_SOLO or match["gameDuration"] < MIN_SECONDS:
            continue
        frames = json.loads(timeline_file.read_text(encoding="utf-8"))["info"]["frames"]
        team_of = {p["participantId"]: p["teamId"] for p in match["participants"]}
        role_of = {p["participantId"]: p["teamPosition"] or "UTILITY" for p in match["participants"]}
        games += 1

        tracks = {pid: Track() for pid in team_of}
        for f in frames:
            for pid, pf in f["participantFrames"].items():
                if "position" in pf and int(pid) in tracks:
                    tracks[int(pid)].add(f["timestamp"] / 1000, pf["position"]["x"], pf["position"]["y"])
        events = [e for f in frames for e in f["events"]]
        for e in events:
            if e["type"] in ("CHAMPION_KILL", "BUILDING_KILL", "ELITE_MONSTER_KILL") and "position" in e:
                who = [e.get("killerId", 0), e.get("victimId", 0), *e.get("assistingParticipantIds", [])]
                for pid in who:
                    if pid in tracks:
                        tracks[pid].add(e["timestamp"] / 1000, e["position"]["x"], e["position"]["y"])
        for tr in tracks.values():
            tr.done()

        kills = [e for e in events if e["type"] == "CHAMPION_KILL" and e.get("killerId", 0) in team_of]
        deaths = [(e["timestamp"] / 1000, e["victimId"]) for e in kills]

        def alive(pid: int, t: float) -> bool:
            return not any(v == pid and d <= t < d + respawn(d / 60) for d, v in deaths)

        monsters = [e for e in events if e["type"] == "ELITE_MONSTER_KILL"]

        # --- A: savaşa katılım ---
        for fight in chains(kills):
            seen: dict[int, float] = {}
            for k in fight:
                for pid in [k["killerId"], k["victimId"], *k.get("assistingParticipantIds", [])]:
                    if pid in team_of:
                        seen.setdefault(pid, k["timestamp"] / 1000)
            per_side = {100: 0, 200: 0}
            for pid in seen:
                per_side[team_of[pid]] += 1
            if min(per_side.values()) < TEAMFIGHT_SIDE:
                continue
            fights_n += 1
            t0 = fight[0]["timestamp"] / 1000 - SETUP
            cx = sum(k["position"]["x"] for k in fight) / len(fight)
            cy = sum(k["position"]["y"] for k in fight) / len(fight)
            table = walk_seconds_from(to_map(cx, cy))
            near_monster = any(abs(m["timestamp"] / 1000 - t0) <= 40 and math.hypot(m["position"]["x"] - cx, m["position"]["y"] - cy) <= 3000 for m in monsters)
            for pid in team_of:
                if not alive(pid, t0):
                    continue
                # Konum: savaş başından 10 sn önce (savaşa gelirken kaydedilen kill konumu yolu kısaltmasın).
                b = bucket(walk_time(table, to_map(*tracks[pid].at(t0 - 10))))
                join[b][0] += 1
                if near_monster:
                    join_obj[b][0] += 1
                if pid in seen:
                    join[b][1] += 1
                    join[b][2].append(seen[pid] - t0)
                    if near_monster:
                        join_obj[b][1] += 1

        # --- B: kule ---
        for e in events:
            if e["type"] != "BUILDING_KILL" or e.get("buildingType") != "TOWER_BUILDING":
                continue
            towers += 1
            involved = [p for p in [e.get("killerId", 0), *e.get("assistingParticipantIds", [])] if p in team_of]
            tower_involved.append(len(involved))
            if not involved:
                tower_minion_only += 1
            t = e["timestamp"] / 1000
            attackers = [p for p, tm in team_of.items() if tm != e["teamId"] and alive(p, t)]
            table = walk_seconds_from(to_map(e["position"]["x"], e["position"]["y"]))
            tower_near.append(sum(1 for p in attackers if walk_time(table, to_map(*tracks[p].at(t))) <= TOWER_NEAR))

        # --- C: rol × faz bölgeleri (5 sn'lik adımlar, ölü zaman hariç) ---
        end = match["gameDuration"]
        for pid, tr in tracks.items():
            role = role_of[pid]
            for t in range(30, end, 5):
                if not alive(pid, t):
                    continue
                m = t / 60
                phase = next(f"{a}-{b}" for a, b in PHASES if a <= m < b)
                x, y = tr.at(t)
                key = f"{role}|{phase}"
                bucket_ = occupancy.setdefault(key, {})
                z = zone_name(x, y, team_of[pid])
                bucket_[z] = bucket_.get(z, 0) + 5

    # --- Çıktı ---
    print(f"Maç: {games}, takım savaşı: {fights_n}\n")
    print("A. Savaşa katılım ↔ savaş başında yürüme süresi")
    print("  yürüme (sn)   aday   katıldı   objektif savaşında   katılanın gecikmesi (medyan sn)")
    out_join = []
    for b in WALK_BUCKETS:
        n, j, delays = join[b]
        delays = sorted(delays)
        med = delays[len(delays) // 2] if delays else None
        nxt = WALK_BUCKETS[WALK_BUCKETS.index(b) + 1] if b != WALK_BUCKETS[-1] else None
        label = f"{b}-{nxt}" if nxt else f"{b}+"
        print(f"  {label:>10}   {n:5d}   {pct(j, n):>6}    {pct(join_obj[b][1], join_obj[b][0]):>6}             {med if med is None else round(med, 1)}")
        out_join.append({"walk": label, "n": n, "joined": j, "objN": join_obj[b][0], "objJoined": join_obj[b][1], "delayMedian": med})

    print("\nB. Kule yıkılışı")
    print(f"  kule: {towers}, sadece minyonla (katil/asist şampiyon yok): {pct(tower_minion_only, towers)}")
    hist = {k: tower_near.count(k) for k in range(6)}
    print(f"  yıkıldığı an {TOWER_NEAR} sn yürüme içinde saldıran sayısı: " + ", ".join(f"{k}: {pct(v, towers)}" for k, v in hist.items()))
    inv = {k: tower_involved.count(k) for k in range(6)}
    print("  katil + asist şampiyon sayısı: " + ", ".join(f"{k}: {pct(v, towers)}" for k, v in inv.items()))

    print("\nC. Rol × faz: zamanın en çok geçtiği bölgeler (ölü zaman hariç)")
    out_occ = {}
    for role in ROLES:
        for a, b in PHASES:
            key = f"{role}|{a}-{b}"
            zs = occupancy.get(key, {})
            total = sum(zs.values())
            top = sorted(zs.items(), key=lambda kv: -kv[1])[:5]
            out_occ[key] = {z: round(v / total, 3) for z, v in sorted(zs.items(), key=lambda kv: -kv[1])}
            print(f"  {key:<16} " + " · ".join(f"{z} {pct(v, total)}" for z, v in top))

    OUT.mkdir(exist_ok=True)
    (OUT / "positions.json").write_text(json.dumps({
        "version": 1, "matches": games, "teamfights": fights_n, "join": out_join,
        "towers": {"n": towers, "minionOnly": tower_minion_only, "nearAttackers": hist, "involved": inv},
        "occupancy": out_occ,
    }, ensure_ascii=False, indent=1), encoding="utf-8")


if __name__ == "__main__":
    main()
