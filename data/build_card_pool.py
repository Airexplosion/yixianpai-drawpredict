"""Build the logical catalogue from the supplied raw library."""
from __future__ import annotations

import json
from pathlib import Path
from typing import Any

DATA = Path(__file__).resolve().parent
PAIRS = [s.split("/") for s in (
    "天谕•守/天谕•攻", "天运•避凶/天运•趋吉", "天命•飞逝/天命•重现",
    "天星•牵引/天星•御心", "天机•顺应/天机•逆施")]
MUTATIONS = dict(zip("归岩草 火梭兰 硬枝竹 失力草 叶刃花 清甘菊 邪灵葵 影枭灵芝 清肠紫蕨 冰封血莲 魔韵道果 噬仙古藤".split(),
                     "归元草 金梭兰 剑枝竹 神力草 叶盾花 愈甘菊 向灵葵 飞枭灵芝 穿肠紫蕨 冰封雪莲 玄韵道果 缚仙古藤".split(), strict=True))
FLAGS = {
    "no_pool_remove": "练笔 以画入道 触类旁通 妙笔生花 融汇宝珠".split(),
    "direct_generate": "以画入道 触类旁通 妙笔生花 五行璞玉".split(),
    "refund_chances": {
        "练笔": {"before": 2}, "触类旁通": {"before": 1},
        "融汇宝珠": {"after": 3, "level_2": 6}, "玄冥之水": {"after": 3},
        "算无遗策": {"after": 7, "resonance": 21}}}


def build() -> dict[str, Any]:
    raw = json.loads((DATA / "raw_card_lib.json").read_text(encoding="utf8"))
    pool: dict[str, Any] = {"sects": {}, "side_jobs": {}, "fortune": {"secret_art": {}},
                            "personal": {}, "other": [], "special_flags": FLAGS}
    aliases = {pair[0]: pair for pair in PAIRS}
    for name, row in raw.items():
        if any(name == pair[1] for pair in PAIRS):
            continue
        kind, category, phase = row["type"], row["category"], row["phase"]
        initial = kind in ("sect", "side-jobs") and name not in MUTATIONS
        copies = 3 if name in ("洗髓丹", "锻体玄丹", "悟道丹") else (6 if phase == 5 else 8)
        card = dict(name=name, phase=phase, category=category, kind=kind,
                    in_initial_deck=initial, initial_copies=copies if initial else 0)
        if name in aliases:
            card["aliases"] = aliases[name]
        if name in MUTATIONS:
            card["mutated_from"] = MUTATIONS[name]
        if kind == "fortune":
            group = pool["fortune"]
            if category not in ("talisman", "spiritual-pet"):
                group = group["secret_art"]
            group.setdefault(category, {str(i): [] for i in range(1, 7)})[str(phase)].append(card)
        elif kind:
            section = {"sect": "sects", "side-jobs": "side_jobs", "personal": "personal"}[kind]
            pool[section].setdefault(category, []).append(card)
        else:
            pool["other"].append(card)
    return pool


if __name__ == "__main__":
    path = DATA / "card_pool.json"
    path.write_text(json.dumps(build(), ensure_ascii=False, indent=2) + "\n", encoding="utf8")
    print(path)
