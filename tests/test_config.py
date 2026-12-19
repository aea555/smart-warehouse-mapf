from pathlib import Path

import pytest

from warehouse_mapf.config import CONFIGS, events, load_config, row_cells, seeds


def test_seeds_range():
    assert seeds({"start": 1000, "count": 40}) == range(1000, 1040)


def test_row_cells_include_both_ends():
    cells = row_cells({"row": 10, "x_from": 14, "x_to": 25})
    assert len(cells) == 12
    assert cells[0] == (14, 10) and cells[-1] == (25, 10)


def test_events_become_event_objects():
    block, fail = events([
        {"kind": "block", "start": 500, "duration": 300, "cells": {"row": 10, "x_from": 14, "x_to": 15}},
        {"kind": "fail", "start": 500, "duration": 300, "count": 5},
    ])
    assert block.cells == ((14, 10), (15, 10))
    assert fail.count == 5 and fail.start == 500 and fail.duration == 300


def test_unknown_event_raises():
    with pytest.raises(ValueError):
        events([{"kind": "fire", "start": 0, "duration": 1}])


@pytest.mark.parametrize("path", sorted(CONFIGS.glob("*.yaml")), ids=lambda p: p.stem)
def test_every_config_belongs_to_a_script(path: Path):
    assert (CONFIGS.parent / "tools" / f"{path.stem}.py").exists()
    assert isinstance(load_config(path.stem), dict)
