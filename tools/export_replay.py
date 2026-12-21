"""Simülasyonları adım adım kaydeder ve Unity'de oynatılacak JSON dosyalarını yazar.

    uv run python tools/export_replay.py

Senaryolar ve yöntemler configs/export_replay.yaml dosyasından okunur. Her senaryo her yöntemle ayrı ayrı
çalıştırılır. Aynı senaryoda siparişler aynıdır. Unity hiçbir şey hesaplamaz, sadece bu kayıtları oynatır.
Kayıtlar unity/Assets/StreamingAssets/replays/ altına yazılır. index.json senaryo listesini ve her adımın
özet metriklerini tutar. <senaryo>_<yöntem>.json dosyaları ise simülasyonların tam kaydıdır
(konumlar, planlar, siparişler ve kararların gerekçesi).
"""

from __future__ import annotations

import json
import random
import shutil
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

from warehouse_mapf.assignment import greedy_assign
from warehouse_mapf.config import events, load_config
from warehouse_mapf.orders import generate_orders
from warehouse_mapf.policies import policy_options
from warehouse_mapf.sim import Simulation
from warehouse_mapf.stations import LearnedStation, QueueAwareStation
from warehouse_mapf.warehouse import generate_warehouse, load_movingai

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "unity" / "Assets" / "StreamingAssets" / "replays"
CONFIG = load_config(__file__)    # configs/export_replay.yaml
WARMUP, HORIZON = CONFIG["warmup"], CONFIG["horizon"]
POLICIES = {p["id"]: p for p in CONFIG["policies"]}
SCENARIOS = {s["id"]: s for s in CONFIG["scenarios"]}
PHASES = {"idle": 0, "to_pick": 1, "to_drop": 2, "to_home": 3}


def warehouse(layout: str):
    if layout == "movingai":
        return load_movingai(ROOT / "maps" / "warehouse-10-20-10-2-1.map")
    return generate_warehouse(density=layout)


def xy(cells):
    return [{"x": x, "y": y} for x, y in sorted(cells)]


def decision_modes(options: dict) -> dict:
    """Yöntemin atama, masa seçimi ve planlama sırası kararlarını nasıl verdiği. Arayüz bunu metne çevirir."""
    station, priority = options.get("station"), options.get("priority")
    if isinstance(station, QueueAwareStation):
        station_mode = "rule"
    elif isinstance(station, LearnedStation):
        station_mode = "learned"
    else:
        station_mode = "order"                       # masa siparişle birlikte rastgele gelir
    if options.get("planner") != "windowed":
        priority_mode = "none"                       # bağımsız A*'ta planlama sırası yok
    elif priority is None:
        priority_mode = "random"
    else:
        priority_mode = "learned" if priority.name == "learned" else "rule"
    return {
        "assignment": options.get("allocation", "greedy"),
        "stationMode": station_mode,
        "alpha": getattr(station, "alpha", 0.0),
        "priorityMode": priority_mode,
    }


def record(job):
    sid, policy = job
    sc = SCENARIOS[sid]
    w = warehouse(sc["layout"])
    grid = w.grid
    robots = sc["robots"]
    orders = generate_orders(w, sc["rate"], WARMUP + HORIZON, random.Random(sc["seed"]))
    options = policy_options(policy)
    sim = Simulation(w, orders, robots, greedy_assign, horizon=HORIZON, warmup=WARMUP, seed=sc["seed"],
                     events=events(sc["events"]), **options)

    # Planlar bir kez yazılır, her adımda robot için sadece (plan no, plandaki yeri) tutulur.
    # Dosya böyle küçük kalıyor, kalan rota Unity tarafında bundan bulunur.
    plans: list[dict] = []
    active: list[tuple[int, list]] = [(-1, [])] * robots

    def plan_ref(r):
        path = list(r.path)
        if not path:
            return -1, 0
        pid, cells = active[r.id]
        start = len(cells) - len(path)
        if pid < 0 or start < 0 or cells[start:] != path:
            plans.append({"xs": [c[0] for c in path], "ys": [c[1] for c in path]})
            pid, cells, start = len(plans) - 1, path, 0
            active[r.id] = (pid, cells)
        return pid, start

    def frame():
        refs = [plan_ref(r) for r in sim.robots]
        return {
            "plan": [p for p, _ in refs],
            "planOffset": [o for _, o in refs],
            "order": [r.order.id if r.order else -1 for r in sim.robots],
            "next": [r.next_order.id if r.next_order else -1 for r in sim.robots],
            "tx": [r.target[0] for r in sim.robots],
            "ty": [r.target[1] for r in sim.robots],
            "xs": [r.pos[0] for r in sim.robots],
            "ys": [r.pos[1] for r in sim.robots],
            # robotun bir sonraki adımda gitmek istediği hücre, yolu yoksa kendi hücresi
            "nx": [(r.path[0] if r.path else r.pos)[0] for r in sim.robots],
            "ny": [(r.path[0] if r.path else r.pos)[1] for r in sim.robots],
            "phase": [PHASES[r.phase] for r in sim.robots],
            "blocked": [r.blocked_for for r in sim.robots],
            "failed": [r.id for r in sim.robots if r.failed(sim.t)],
            # açık artırmada mevcut siparişi kazandığı teklif, açık artırma yoksa -1
            "bid": [sim.winning_bids.get(r.order.id, -1) if r.order else -1 for r in sim.robots],
            # WHCA*'ta son toplu planlamadaki sırası (0 ilk), bağımsız A*'ta -1
            "rank": [sim.plan_rank.get(r.id, -1) for r in sim.robots],
            "closed": xy(sim.temp_blocked),
            "openPicks": xy({o.pick for o in sim.open_orders}),
            "arrived": sim._next_order,
            "open": len(sim.open_orders),
            "completed": len(sim.completion_times),
            "conflicts": sim.conflicts,
        }

    # Isınma bittikten sonraki adımların özeti. Tanımlar Simulation.run() ile aynı, son adımdaki değerler
    # deney CSV'lerindeki metriklere eşittir.
    summary = {"completed": [], "meanTime": [], "open": [], "stuck": [],
               "throughput": [], "waitPerOrder": [], "conflicts": [], "distance": []}
    base = None

    def summarize():
        nonlocal base
        if sim.t == WARMUP:
            base = sim._counters()
        times = [ct for s, ct in zip(sim.completion_steps, sim.completion_times) if s >= WARMUP]
        done = len(times)
        summary["completed"].append(done)
        summary["meanTime"].append(round(sum(times) / done, 1) if done else 0)
        summary["open"].append(len(sim.open_orders))
        summary["stuck"].append(sum(1 for r in sim.robots if r.blocked_for > 0))
        if base is None or sim.t == WARMUP:
            for k in ("throughput", "waitPerOrder", "conflicts", "distance"):
                summary[k].append(0)
            return
        now = sim._counters()
        summary["throughput"].append(round(100 * done / (sim.t - WARMUP), 2))
        summary["waitPerOrder"].append(round((now["waits"] - base["waits"]) / done, 2) if done else 0)
        summary["conflicts"].append(now["conflicts"] - base["conflicts"])
        summary["distance"].append(round((now["distance"] - base["distance"]) / robots, 1))

    frames = [frame()]
    summarize()
    while sim.t < WARMUP + HORIZON:
        sim.step()
        frames.append(frame())
        summarize()
    summary["deadlocked"] = int(sim.in_stall)

    static = set(grid.blocked)
    drops = set(w.drop_cells)
    stations = {(x, y) for (x, y) in static if x in (0, grid.width - 1)
                and ((x - 1, y) in drops or (x + 1, y) in drops)}
    walls = {(x, y) for (x, y) in static - stations
             if x in (0, grid.width - 1) or y in (0, grid.height - 1)}
    run = {
        "scenario": sid,
        "label": sc["title"],
        "policyId": policy,
        "policy": POLICIES[policy]["name"],
        "density": sc["layout"],
        "robots": robots,
        "rate": sc["rate"],
        "seed": sc["seed"],
        "warmup": WARMUP,
        "width": grid.width,
        "height": grid.height,
        "shelves": xy(static - stations - walls),
        "walls": xy(walls),
        "stations": xy(stations),
        # masalar warehouse.drop_cells sırasıyla yazılır, masa seçimi kayıtlarındaki numaralar bu sıraya göredir
        "drops": [{"x": x, "y": y} for x, y in w.drop_cells],
        "parks": xy(w.park_cells),
        "ordersArrived": sim._next_order,
        "orders": [{"id": o.id, "arrival": o.arrival, "pick": {"x": o.pick[0], "y": o.pick[1]},
                    "drop": {"x": o.drop[0], "y": o.drop[1]}} for o in orders],
        **decision_modes(options),
        # masa seçimi kararları: hangi siparişte hangi masa seçildi ve masaların puanı (küçük olan iyi)
        "stationNotes": [{"order": oid, "chosen": i, "scores": [round(s, 1) for s in (scores or [])]}
                         for oid, (i, scores) in sorted(sim.station_notes.items())],
        "plans": plans,
        "frames": frames,
    }
    (OUT / f"{sid}_{policy}.json").write_text(json.dumps(run, ensure_ascii=False, separators=(",", ":")))
    return sid, policy, summary


def main() -> None:
    if OUT.exists():
        shutil.rmtree(OUT)
    OUT.mkdir(parents=True)
    jobs = [(s, p) for s in SCENARIOS for p in POLICIES]
    with ProcessPoolExecutor() as pool:
        results = list(pool.map(record, jobs))
    summaries = {(s, p): summ for s, p, summ in results}

    index = {"policies": [{"id": p["id"], "label": p.get("label", p["id"]), "name": p["name"], "about": p["about"]}
                          for p in POLICIES.values()],
             "scenarios": []}
    for sid, sc in SCENARIOS.items():
        index["scenarios"].append({
            "id": sid, "title": sc["title"], "about": sc["about"], "layout": sc["layout"],
            "robots": sc["robots"], "rate": sc["rate"], "seed": sc["seed"], "warmup": WARMUP,
            "events": [{"kind": e["kind"], "start": e["start"], "duration": e["duration"], "count": e.get("count", 0)}
                       for e in sc["events"]],
            "series": [{"policy": p, **summaries[(sid, p)]} for p in POLICIES],
        })
    (OUT / "index.json").write_text(json.dumps(index, ensure_ascii=False, separators=(",", ":")))

    for sid in SCENARIOS:
        line = "  ".join(f"{p}: {summaries[(sid, p)]['completed'][-1]} sipariş, "
                         f"{summaries[(sid, p)]['meanTime'][-1]:.0f} adım" for p in POLICIES)
        print(f"{sid:<7} {line}")
    size = sum(f.stat().st_size for f in OUT.iterdir()) // (1024 * 1024)
    print(f"{OUT} ({size} MB)")


if __name__ == "__main__":
    main()
