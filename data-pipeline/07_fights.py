"""Adım 7: Takım savaşı analizi (DESIGN.md §4.10 F3, mini savaş simülasyonu)

raw/ maçlarının timeline'larından takım savaşları: motorun objektif ve son savaşını "kazanan + 1..n kill" zarından
ölüm ölüm ilerleyen bir mini savaşa çevirmek için gerçek oyundaki karşılıklar.

Savaş nasıl bulunur (kavram): kill'ler zaman sırasıyla zincirlenir; bir kill, zincirin son kill'inden en fazla
CHAIN_SECONDS sonra ve zincirin merkezinden en fazla CHAIN_DISTANCE uzakta olursa aynı savaştır. Savaşa katılanlar
kill'lerde görünenler (katil, kurban, asistler): kill'e karışmayan hayatta kalanlar görünmez, katılım az sayılır.
Takım savaşı: iki tarafta da en az TEAMFIGHT_SIDE kişi görünüyor.

Çıktı (ekranda tablo, out/fights.json):
  - maç başı takım savaşı, savaş başı kill dağılımı, takas oranı (kaybeden de kill aldı), ace oranı
  - ilk kill'i alan savaşı kazanıyor mu; savaşa altında önde giren kazanıyor mu (dilimlerle)
  - ilk düşenin ve bütün kurbanların rol dağılımı, ilk kill'i alanın rolü
  - objektif savaşı (savaştan ±30 sn ve yakında elit canavar): objektifi savaşı kazanan mı aldı
  - kill'ler arası süre (mini savaşta kill aralığı)

Kazanan: savaşta daha çok kill alan; eşitse savaş "berabere" (takas).
Sadece dereceli tek/çift (queue 420), 15 dakikadan uzun maçlar (05_economy.py ile aynı süzgeç).

Çalıştırma:  python data-pipeline/07_fights.py
"""
import json
import math
import sys
from pathlib import Path

HERE = Path(__file__).parent
RAW = HERE / "raw"
OUT = HERE / "out"

RANKED_SOLO = 420
MIN_SECONDS = 15 * 60
CHAIN_SECONDS = 12
CHAIN_DISTANCE = 2500
TEAMFIGHT_SIDE = 3
OBJECTIVE_SECONDS = 30
OBJECTIVE_DISTANCE = 3000
LEAD_BUCKETS = [0, 1500, 3000, 5000]
ROLES = ["TOP", "JUNGLE", "MIDDLE", "BOTTOM", "UTILITY"]


def pct(part: int, total: int) -> str:
    return "—" if total == 0 else f"%{100 * part / total:.1f}".replace(".", ",")


def margin(part: int, total: int) -> str:
    # %95 hata payı, denge aracıyla aynı.
    if total == 0:
        return ""
    p = part / total
    return f" ±{196 * math.sqrt(p * (1 - p) / total):.1f}".replace(".", ",")


def bucket(lead: float) -> int:
    return max(b for b in LEAD_BUCKETS if abs(lead) >= b)


def distance(a: dict, b: tuple[float, float]) -> float:
    return math.hypot(a["x"] - b[0], a["y"] - b[1])


def chains(kills: list[dict]) -> list[list[dict]]:
    """Kill'leri zaman ve konumla savaşlara zincirler (yukarıdaki kural)."""
    fights: list[list[dict]] = []
    for kill in kills:
        if fights:
            last = fights[-1]
            cx = sum(k["position"]["x"] for k in last) / len(last)
            cy = sum(k["position"]["y"] for k in last) / len(last)
            if (kill["timestamp"] - last[-1]["timestamp"] <= CHAIN_SECONDS * 1000
                    and distance(kill["position"], (cx, cy)) <= CHAIN_DISTANCE):
                last.append(kill)
                continue
        fights.append([kill])
    return fights


def team_gold_at(frames: list, team: set[int], t_ms: int) -> float:
    # Dakika kareleri arasında doğrusal (savaş anındaki altın).
    i = min(len(frames) - 1, t_ms // 60000)
    j = min(len(frames) - 1, i + 1)
    a = (t_ms - i * 60000) / 60000
    gold = lambda f: sum(pf["totalGold"] for pid, pf in f["participantFrames"].items() if int(pid) in team)
    return gold(frames[i]) * (1 - a) + gold(frames[j]) * a


def main() -> None:
    sys.stdout.reconfigure(encoding="utf-8")
    games = 0
    fights_total = 0
    kills_hist: dict[int, int] = {}
    trades = aces = decided = 0
    first_kill_wins = 0
    lead_curve: dict[int, list[int]] = {}           # dilim → [savaş, öndeki kazandı]
    first_victim: dict[str, int] = {r: 0 for r in ROLES}
    victims: dict[str, int] = {r: 0 for r in ROLES}
    first_killer: dict[str, int] = {r: 0 for r in ROLES}
    gaps: list[float] = []
    objective_fights = objective_winner_took = 0
    by_minute: dict[str, int] = {"<15": 0, "15-25": 0, "25+": 0}
    lone_first_winner_kills = 0
    loser_kills_hist: dict[int, int] = {}
    turns = 0   # ilk kill'i alan savaşı kaybetti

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
        teams = {100: {pid for pid, t in team_of.items() if t == 100}, 200: {pid for pid, t in team_of.items() if t == 200}}
        events = [e for f in frames for e in f["events"]]
        kills = [e for e in events if e["type"] == "CHAMPION_KILL" and e.get("killerId", 0) in team_of]
        monsters = [e for e in events if e["type"] == "ELITE_MONSTER_KILL" and e.get("killerTeamId") in teams]
        games += 1

        for fight in chains(kills):
            seen = {100: set(), 200: set()}
            for k in fight:
                for pid in [k["killerId"], k["victimId"], *k.get("assistingParticipantIds", [])]:
                    if pid in team_of:
                        seen[team_of[pid]].add(pid)
            if min(len(seen[100]), len(seen[200])) < TEAMFIGHT_SIDE:
                continue

            fights_total += 1
            start = fight[0]["timestamp"]
            minute = start / 60000
            by_minute["<15" if minute < 15 else "15-25" if minute < 25 else "25+"] += 1
            got = {100: 0, 200: 0}
            dead = {100: set(), 200: set()}
            for k in fight:
                side = team_of[k["killerId"]]
                got[side] += 1
                dead[team_of[k["victimId"]]].add(k["victimId"])
                victims[role_of[k["victimId"]]] += 1
            for a, b in zip(fight, fight[1:]):
                gaps.append((b["timestamp"] - a["timestamp"]) / 1000)

            total = got[100] + got[200]
            kills_hist[total] = kills_hist.get(total, 0) + 1
            if len(dead[100]) == 5 or len(dead[200]) == 5:
                aces += 1
            first = fight[0]
            first_side = team_of[first["killerId"]]
            first_victim[role_of[first["victimId"]]] += 1
            first_killer[role_of[first["killerId"]]] += 1
            if got[100] == got[200]:
                trades += 1     # berabere: takas sayılır, kazanan yok
                continue

            decided += 1
            winner = 100 if got[100] > got[200] else 200
            loser_kills = got[300 - winner]
            loser_kills_hist[loser_kills] = loser_kills_hist.get(loser_kills, 0) + 1
            if loser_kills > 0:
                trades += 1
            if first_side == winner:
                first_kill_wins += 1
            else:
                turns += 1

            lead = team_gold_at(frames, teams[100], start) - team_gold_at(frames, teams[200], start)
            if abs(lead) >= 1:
                b = bucket(lead)
                row = lead_curve.setdefault(b, [0, 0])
                row[0] += 1
                if (lead > 0) == (winner == 100):
                    row[1] += 1

            cx = sum(k["position"]["x"] for k in fight) / len(fight)
            cy = sum(k["position"]["y"] for k in fight) / len(fight)
            end = fight[-1]["timestamp"]
            near = [m for m in monsters
                    if start - OBJECTIVE_SECONDS * 1000 <= m["timestamp"] <= end + OBJECTIVE_SECONDS * 1000
                    and distance(m["position"], (cx, cy)) <= OBJECTIVE_DISTANCE]
            if near:
                objective_fights += 1
                if near[0]["killerTeamId"] == winner:
                    objective_winner_took += 1

    gaps.sort()
    result = {
        "games": games,
        "teamfights": fights_total,
        "perGame": fights_total / max(1, games),
        "byMinute": by_minute,
        "killsPerFight": dict(sorted(kills_hist.items())),
        "loserKills": dict(sorted(loser_kills_hist.items())),
        "tradeShare": trades / max(1, fights_total),
        "aceShare": aces / max(1, fights_total),
        "firstKillWins": first_kill_wins / max(1, decided),
        "leadWins": {str(b): row[1] / row[0] for b, row in sorted(lead_curve.items())},
        "firstVictim": {r: n / max(1, fights_total) for r, n in first_victim.items()},
        "victims": {r: n / max(1, sum(victims.values())) for r, n in victims.items()},
        "firstKiller": {r: n / max(1, fights_total) for r, n in first_killer.items()},
        "gapMedian": gaps[len(gaps) // 2] if gaps else None,
        "objectiveWinnerTook": objective_winner_took / max(1, objective_fights),
    }
    OUT.mkdir(exist_ok=True)
    (OUT / "fights.json").write_text(json.dumps(result, indent=2), encoding="utf-8")

    print(f"## Takım savaşları ({games} maç; iki tarafta en az {TEAMFIGHT_SIDE} kişi görünen savaş)")
    print(f"  Maç başı takım savaşı           {result['perGame']:.1f}  (<15 dk {by_minute['<15']}, 15-25 {by_minute['15-25']}, 25+ {by_minute['25+']})")
    print("  Savaş başı kill                 " + ", ".join(f"{k}: {pct(n, fights_total)}" for k, n in sorted(kills_hist.items())))
    print("  Kazananın aldığı kill farkı yok (berabere) " + pct(fights_total - decided, fights_total))
    print("  Kaybedenin kill'i               " + ", ".join(f"{k}: {pct(n, decided)}" for k, n in sorted(loser_kills_hist.items())))
    print(f"  Takas (kaybeden de kill aldı ya da berabere) {pct(trades, fights_total)}")
    print(f"  Ace (bir taraf 5 kişi düştü)    {pct(aces, fights_total)}")
    print(f"  İlk kill'i alan kazanıyor       {pct(first_kill_wins, decided)}{margin(first_kill_wins, decided)}  (dönen savaş {pct(turns, decided)})")
    print("  Altında önde giren kazanıyor    " + ", ".join(
        f"{b}+: {pct(row[1], row[0])}{margin(row[1], row[0])} ({row[0]})" for b, row in sorted(lead_curve.items())))
    print("  İlk düşen (rol)                 " + ", ".join(f"{r}: {pct(n, fights_total)}" for r, n in first_victim.items()))
    print("  Bütün kurbanlar (rol)           " + ", ".join(f"{r}: {pct(n, sum(victims.values()))}" for r, n in victims.items()))
    print("  İlk kill'i alan (rol)           " + ", ".join(f"{r}: {pct(n, fights_total)}" for r, n in first_killer.items()))
    print(f"  Kill'ler arası süre (medyan)    {result['gapMedian']:.1f} sn" if gaps else "")
    print(f"  Objektif savaşı: objektifi savaşı kazanan aldı {pct(objective_winner_took, objective_fights)} ({objective_fights} savaş)")


if __name__ == "__main__":
    main()
