"""Deney ayarlarını configs/ klasöründeki YAML dosyalarından okur.

Her script kendi adındaki dosyayı okur. Örneğin tools/run_final.py, configs/run_final.yaml dosyasını kullanır.
Ayarları değiştirmek için kodu değil bu dosyaları düzenlemek yeterlidir.
"""

from __future__ import annotations

from pathlib import Path

import yaml

from .grid import Cell
from .sim import Event

CONFIGS = Path(__file__).resolve().parents[2] / "configs"


def load_config(script: str) -> dict:
    """Script'in yolundan (genelde __file__) ona ait config dosyasını bulur ve okur."""
    path = CONFIGS / f"{Path(script).stem}.yaml"
    return yaml.safe_load(path.read_text(encoding="utf-8"))


def seeds(spec: dict) -> range:
    """{start: 0, count: 30} biçimindeki seed tanımını range(0, 30) yapar."""
    return range(spec["start"], spec["start"] + spec["count"])


def row_cells(spec: dict) -> tuple[Cell, ...]:
    """{row: 10, x_from: 14, x_to: 25} biçimindeki koridor parçasını hücre listesine çevirir (iki uç dahil)."""
    return tuple((x, spec["row"]) for x in range(spec["x_from"], spec["x_to"] + 1))


def events(specs: list[dict] | None) -> tuple[Event, ...]:
    """Config'teki olay listesini Simulation'ın beklediği Event nesnelerine çevirir."""
    result = []
    for e in specs or []:
        if e["kind"] == "block":
            result.append(Event("block", e["start"], e["duration"], cells=row_cells(e["cells"])))
        elif e["kind"] == "fail":
            result.append(Event("fail", e["start"], e["duration"], count=e["count"]))
        else:
            raise ValueError(f"bilinmeyen olay türü: {e['kind']}")
    return tuple(result)
