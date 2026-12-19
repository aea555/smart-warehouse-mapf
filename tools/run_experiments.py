"""Deney ızgarasını çalıştırır ve sonuçları CSV'ye yazar.

    uv run python tools/run_experiments.py

Her (yük, raf yoğunluğu, seed) birleşimi için bir simülasyon çalıştırılır.
Aynı seed her politikada aynı siparişleri üretir, böylece karşılaştırma adil olur.
"""

from __future__ import annotations

import csv
import random
from dataclasses import asdict
from pathlib import Path

from warehouse_mapf.assignment import greedy_assign
from warehouse_mapf.config import load_config, seeds
from warehouse_mapf.orders import generate_orders
from warehouse_mapf.sim import Simulation
from warehouse_mapf.warehouse import generate_warehouse

CONFIG = load_config(__file__)    # configs/run_experiments.yaml
WARMUP = CONFIG["warmup"]
HORIZON = CONFIG["horizon"]
SEEDS = seeds(CONFIG["seeds"])
DENSITIES = CONFIG["densities"]
# yük seviyesi -> (robot sayısı, adım başına sipariş)
LOADS = {name: (c["robots"], c["rate"]) for name, c in CONFIG["loads"].items()}
# politika -> (atama fonksiyonu, Simulation'a ek ayarlar)
POLICIES = {
    "P0_no_agitation": (greedy_assign, {"agitation": False}),
    "P0": (greedy_assign, {"agitation": True}),   # Local Repair A* (Silver 2005)
    "P1-CA": (greedy_assign, {"planner": "cooperative"}),   # Cooperative A*, rotanın tamamı rezerve edilir
    "P1": (greedy_assign, {"planner": "windowed"}),         # WHCA*, sadece pencere kadar rezerve edilir
}

OUT = Path(__file__).resolve().parent.parent / "results" / "experiments.csv"


def main() -> None:
    OUT.parent.mkdir(exist_ok=True)
    rows = []
    for policy, (assign, options) in POLICIES.items():
        for density in DENSITIES:
            warehouse = generate_warehouse(density=density)
            for load, (robots, rate) in LOADS.items():
                for seed in SEEDS:
                    orders = generate_orders(warehouse, rate, WARMUP + HORIZON, random.Random(seed))
                    metrics = Simulation(warehouse, orders, robots, assign, horizon=HORIZON,
                                         warmup=WARMUP, seed=seed, **options).run()
                    rows.append({"policy": policy, "density": density, "load": load,
                                 "rate": rate, "seed": seed, **asdict(metrics)})
                print(f"{policy} {density} {load} tamam")
    with OUT.open("w", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)
    print(f"{len(rows)} satır -> {OUT}")


if __name__ == "__main__":
    main()
