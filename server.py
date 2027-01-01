"""Local HTTP adapter for the Yi Xian prediction engine."""
import argparse
import base64
import re
import zlib
import json
import sys
import threading
import time
from tempfile import NamedTemporaryFile
from dataclasses import asdict
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import urlsplit

from engine import (ExchangeContext, PredictionReport, apply_seal, apply_sever_phase,
                    breakthrough, init_game, predict_order_analytic, predict_uniform,
                    rank_hand_exchanges, record_draw, record_exchange, switch_side_job)
from engine.live_tracker import LiveSessionEngine
from engine.predictor import _physical, _weights, generated, priorities
from engine.state import DATA, FAIL, canonical, settlement

WEB = Path(__file__).resolve().parent / "web"
SECTS = dict(zip(("cloud-spirit", "heptastar", "five-element", "duan-xuan"),
                 ("云灵剑宗", "七星阁", "五行道盟", "锻玄宗"), strict=True))
JOBS = dict(zip(("elixirist", "fuluist", "musician", "painter", "formation-master",
                 "plant-master", "fortune-teller"),
                ("炼丹师", "符咒师", "琴师", "画师", "阵法师", "灵植师", "命理师"), strict=True))
PHASES = ["炼气期", "筑基期", "金丹期", "元婴期", "化神期"]
SPECIAL = ["练笔", "以画入道", "触类旁通", "妙笔生花", "五行璞玉", "融汇宝珠", "重宝现世", "灵宠认主", "秘术传承"]


DATA_DIR = WEB.parent / "data"
STORE_LOCK = threading.RLock()
LIVE_ENGINE = LiveSessionEngine()
LAST_RECO_WRITTEN = [None]
ALIASES = {"金灵•巨鼎": "金灵•巨鼎落", "崩拳•绛龙": "崩拳•降龙", "万法归剑": "万法归灵剑",
           "凶象": "凶相", "落纸云烟": "纸落云烟"}


def groups(section, labels):
    result = []
    for key, label in labels.items():
        cards = list(DATA[section][key])
        # Five Elements has 59 ordinary entries. Jade is a conditional card
        # (7000109) and must never add fictitious copies to the ordinary pool.
        if key == "five-element" and not any(c["name"] == "五行璞玉" for c in cards):
            cards.append(dict(name="五行璞玉", category=key, phase=2, kind="sect",
                              initial_copies=0, in_initial_deck=False, conditional=True))
        for c in cards:
            for alias in c.get("aliases", []):
                ALIASES[alias] = c["name"]
        result.append(dict(id=key, label=label, cards=cards))
    return result


CATALOG = dict(sects=groups("sects", SECTS), side_jobs=groups("side_jobs", JOBS),
               phases=list(range(1, 6)), phase_labels=PHASES, special_cards=SPECIAL, aliases=ALIASES)

SECT_KEYS = list(SECTS.keys())
JOB_KEYS = list(JOBS.keys())


def current_catalog():
    """Return the live game's current-season catalog if exported by the mod, else fallback to static card_pool.json."""
    try:
        raw = read_data("season_catalog.json", None)
    except (OSError, ValueError):
        return CATALOG
    if not isinstance(raw, list) or len(raw) < 40:
        return CATALOG
    sect_map = {k: [] for k in SECT_KEYS}
    job_map = {k: [] for k in JOB_KEYS}
    for item in raw:
        if not isinstance(item, dict):
            continue
        deck = item.get("deck")
        grp = item.get("group", 0)
        if (type(grp) is not int or type(item.get("phase")) is not int or not 1 <= item["phase"] <= 5
                or not isinstance(item.get("name"), str) or type(item.get("id")) is not int
                or type(item.get("initial_copies", 0)) is not int):
            return CATALOG
        entry = dict(
            id=item.get("id", 0),
            name=item.get("name", ""),
            phase=item.get("phase", 1),
            initial_copies=item.get("initial_copies", 6 if item.get("phase", 1) >= 5 else 8),
            in_initial_deck=True,
        )
        if deck == "sect" and 1 <= grp <= len(SECT_KEYS):
            sect_map[SECT_KEYS[grp - 1]].append(dict(entry, category=SECT_KEYS[grp - 1], kind="sect"))
        elif deck == "side" and 1 <= grp <= len(JOB_KEYS):
            job_map[JOB_KEYS[grp - 1]].append(dict(entry, category=JOB_KEYS[grp - 1], kind="side-jobs"))
    if not all(sect_map.values()) or not all(job_map.values()):
        return CATALOG
    sects = [dict(id=k, label=SECTS[k], cards=sorted(sect_map[k], key=lambda c: (c["phase"], c["id"]))) for k in SECT_KEYS]
    jobs = [dict(id=k, label=JOBS[k], cards=sorted(job_map[k], key=lambda c: (c["phase"], c["id"]))) for k in JOB_KEYS]
    return dict(sects=sects, side_jobs=jobs, phases=list(range(1, 6)), phase_labels=PHASES,
                special_cards=SPECIAL, aliases=ALIASES, season_live=True)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def integer(value, name, low=0, high=None):
    require(type(value) is int and low <= value and (high is None or value <= high),
            f"{name} 数值无效")
    return value


def boolean(value, name):
    require(type(value) is bool, f"{name} 需要布尔值")
    return value


def group(value, choices, label):
    require(isinstance(value, str) and value in choices, f"请选择有效的{label}")
    return value


def card(state, value, nullable=False):
    if nullable and value is None:
        return None
    require(isinstance(value, str) and value, "请选择牌名")
    name = canonical(state, value)
    require(name in state.cards or name in SPECIAL or name == FAIL, f"未知牌名「{name}」")
    return name


def context(data, phase):
    mode = group(data.get("priority_mode", "none"),
                 ("none", "sect", "side", "phase", "ji_chu_wan_quan"), "优先模式")
    return ExchangeContext(priority_deck=mode if mode in ("sect", "side") else None,
                           priority_phase=mode == "phase", ji_chu_wan_quan=mode == "ji_chu_wan_quan",
                           ticket_phase=integer(data.get("ticket_phase", phase), "票面境界", 1, 5))


def replay(state, e):
    require(isinstance(e, dict), "流水必须为对象")
    kind = e.get("type")
    if kind == "breakthrough":
        phase = integer(e.get("to_phase"), "突破境界", 1, 5)
        require(phase > state.phase, "突破境界须高于当前境界")
        breakthrough(state, phase)
    elif kind == "draw":
        name = card(state, e.get("card"))
        record_draw(state, name)
    elif kind == "exchange":
        # Optional snapshots preserve the settings used when logging an exchange.
        if "exchange_chances" in e:
            state.exchange_chances = integer(e["exchange_chances"], "换牌次数")
        if "current_first_exchange" in e:
            state.is_first_exchange_this_round = boolean(e["current_first_exchange"], "本轮首换")
        record_exchange(state, card(state, e.get("out_card")), card(state, e.get("in_card"), True),
                        context(e, state.phase))
    elif kind == "seal":
        apply_seal(state, card(state, e.get("card")))
    elif kind == "sever_phase":
        apply_sever_phase(state, integer(e.get("phase"), "斩断境界", 1, 5))
    elif kind == "switch_side_job":
        job = group(e.get("new_side_job"), JOBS, "副职")
        require(job != state.side_job, "已是当前副职")
        switch_side_job(state, job)
    elif kind == "new_round":
        state.new_round(state.round_num + 1)
    else:
        raise ValueError("未知流水类型")


def probabilities(order, uniform):
    return dict(order_prob=order, uniform_prob=uniform, delta=order - uniform)


def predict(data):
    require(isinstance(data, dict), "请求必须是 JSON 对象")
    job = data.get("side_job")
    state = init_game(group(data.get("sect"), SECTS, "门派"),
                      group(job, JOBS, "副职") if job is not None else None,
                      integer(data.get("init_phase", 1), "起始境界", 1, 5),
                      lin_xiaoyue=boolean(data.get("lin_xiaoyue", False), "林小月"))
    events = data.get("events", [])
    require(isinstance(events, list), "流水必须是列表")
    for i, event in enumerate(events, 1):
        try:
            replay(state, event)
        except ValueError as exc:
            reason = str(exc)
            if reason.startswith("insufficient copies of "):
                reason = f"「{reason.removeprefix('insufficient copies of ')}」余牌不足"
            reason = {"observed card unavailable": "换入牌在移除后余量不足",
                      "impossible generated reward": "这张牌无法生成该换入牌",
                      "exchange cannot be paid or action is not exchange": "本次换牌次数不足"}.get(reason, reason)
            raise ValueError(f"第 {i} 条流水：{reason}") from exc
    state.is_first_exchange_this_round = boolean(
        data.get("current_first_exchange", state.is_first_exchange_this_round), "本轮首换")
    replay_chances = state.exchange_chances
    state.exchange_chances = integer(data.get("exchange_chances", 1), "剩余换牌次数")
    ctx = context(data, state.phase)
    out = card(state, data.get("out_card"), True)

    def selection(key):
        values = data.get(key, [])
        require(isinstance(values, list), f"{key} 需要牌名列表")
        return [card(state, value) for value in values]

    hand, targets = selection("hand_cards"), selection("target_cards")
    order = uniform = PredictionReport([])
    advice = []
    if state.exchange_chances:
        order = predict_order_analytic(state, out, ctx)
        uniform = predict_uniform(state, out, ctx)
        if hand and targets:
            advice = [asdict(row) for row in rank_hand_exchanges(state, hand, targets, ctx)]
    physical = _physical(state, out, False)
    _, payment, curious = settlement(state, out or "", ctx)
    forced, phase_priority = priorities(state, ctx, payment)
    ordinary = _weights(physical, cumulative=True)
    priority = _weights(physical, forced)
    active = priority if forced or phase_priority else ordinary
    if not state.exchange_chances or generated(state, out or "", ctx, curious) is not None:
        active = {}
    summary = dict(phase=state.phase, sect=state.sect, side_job=state.side_job,
                   round=state.round_num, current_first_exchange=state.is_first_exchange_this_round,
                   exchange_chances=state.exchange_chances, replay_exchange_chances=replay_chances)
    owners = {}
    for key in ("sect", "side"):
        deck = state.deck(key)
        owners.update(dict.fromkeys(deck.remaining, key))
        summary[key + "_deck"] = dict(cumulative_added=deck.cumulative_added,
                                      remaining=sum(deck.remaining.values()),
                                      front_removed=deck.front_removed_since_shuffle,
                                      ordinary_prob=ordinary.get(key, 0), priority_prob=priority.get(key, 0),
                                      selection_prob=active.get(key, 0))
    phases = [dict(phase=p, **probabilities(order.phase_probability(p), uniform.phase_probability(p)))
              for p in CATALOG["phases"]]
    op, up = order.probabilities, uniform.probabilities
    cards = []
    for name in owners.keys() | op.keys() | up.keys():
        key = owners.get(name)
        deck = state.deck(key) if key else None
        definition = state.cards.get(name)
        cards.append(dict(name=name, phase=definition.phase if definition else 0,
                          deck=key or "generated", remaining=deck.remaining[name] if deck else 0,
                          front_removed=deck.front_removed_since_shuffle.get(name, 0) if deck else 0,
                          **probabilities(op.get(name, 0), up.get(name, 0))))
    cards.sort(key=lambda row: (-row["order_prob"], row["name"]))
    return dict(state_summary=summary, phase_probs=phases, card_probs=cards, hand_advice=advice)


def read_data(name, default):
    try:
        return json.loads((DATA_DIR / name).read_text(encoding="utf-8-sig"))
    except FileNotFoundError:
        return default


def write_data(name, data):
    # Avoid showing the mod a half-written selection. A Windows reader may
    # temporarily deny rename while File.ReadAllText holds its handle.
    write_bytes(name, json.dumps(data, ensure_ascii=False, indent=2).encode("utf-8"))


def write_bytes(name, payload):
    temp = NamedTemporaryFile(dir=DATA_DIR, delete=False)
    path = Path(temp.name)
    try:
        with temp:
            temp.write(payload)
        for attempt in range(6):
            try:
                path.replace(DATA_DIR / name)
                return
            except PermissionError:
                if attempt == 5:
                    raise
                time.sleep(0.02)
    finally:
        path.unlink(missing_ok=True)


def card_key(name):
    name = name.replace("·", "•")
    return ALIASES.get(name, name)


def enrich_live(live):
    if not live.get("connected", "card_probs" in live):
        return {"connected": False}
    phase = live["phase"]
    cards = []
    seen = set()
    for row in live["card_probs"]:
        key = card_key(row["name"])
        seen.add(key)
        cards.append(dict(row, unlocked=True))
    owned_map = live.get("owned_counts") if isinstance(live.get("owned_counts"), dict) else {}
    pool_catalog = live.get("pool_catalog")
    if isinstance(pool_catalog, list) and pool_catalog:
        for card in pool_catalog:
            key = card_key(card["name"])
            if key in seen:
                continue
            seen.add(key)
            unlocked = card["phase"] <= phase
            cards.append(dict(card, unlocked=unlocked, front_removed=0,
                              owned=int(owned_map.get(str(card.get("id", "")), 0)),
                              count_source="exhausted" if unlocked else "catalog",
                              remaining=0 if unlocked else card.get("initial_copies", 6 if card["phase"] >= 5 else 8),
                              **probabilities(0.0, 0.0)))
    else:
        cat = current_catalog()
        for section, field, deck in (("sects", "sect_id", "sect"), ("side_jobs", "career_id", "side")):
            index = live.get(field, 0)
            if not 1 <= index <= len(cat[section]):
                continue
            for card in cat[section][index - 1]["cards"]:
                key = card_key(card["name"])
                if key in seen:
                    continue
                seen.add(key)
                unlocked = card["phase"] <= phase
                cards.append(dict(card, deck=deck, unlocked=unlocked, front_removed=0,
                                  owned=int(owned_map.get(str(card.get("id", "")), 0)),
                                  count_source="exhausted" if unlocked else "catalog",
                                  remaining=0 if unlocked else card["initial_copies"],
                                  **probabilities(0.0, 0.0)))
    cards.sort(key=lambda c: (not c["unlocked"], -c["order_prob"], c["phase"]))
    return dict(live, connected=True, card_probs=cards)


def _write_reco(reco_id):
    if LAST_RECO_WRITTEN[0] == reco_id:
        return
    try:
        write_data("live_reco.txt", int(reco_id))
        LAST_RECO_WRITTEN[0] = reco_id
    except OSError:
        pass


def live_state():
    # Serialize reads as well as updates. Two HTTP threads must not process
    # consecutive snapshots in reverse order or publish an obsolete star edit.
    with STORE_LOCK:
        raw_path = DATA_DIR / "live_raw.json"
        for attempt in range(2):
            try:
                raw = read_data(raw_path.name, None)
                if raw is None and not raw_path.exists():
                    break
                if not isinstance(raw, dict) or type(raw.get("connected")) is not bool:
                    raise ValueError("无效的实况快照")
                targets = read_data("live_targets.json", []) if raw["connected"] else []
                computed, reco_id = LIVE_ENGINE.process(raw, targets, card_key)
                _write_reco(reco_id)
                return enrich_live(computed)
            except (OSError, ValueError, TypeError, KeyError, OverflowError, RecursionError):
                if attempt == 0:
                    time.sleep(.020)
                    continue
                try:
                    if not raw_path.exists():
                        break
                except PermissionError:
                    pass
                return enrich_live(LIVE_ENGINE._cached_state)

    # Legacy v0.3.x fallback (also used by unit tests writing live_state.json directly).
    path = DATA_DIR / "live_state.json"
    try:
        if time.time() - path.stat().st_mtime > 15:
            return {"connected": False}
        return enrich_live(read_data(path.name, {}))
    except (OSError, ValueError, TypeError, KeyError):
        return {"connected": False}


def parse_target_entry(raw):
    if "*" not in raw:
        return raw, 0
    left, right = raw.split("*", 1)
    if left and "*" not in right and 1 <= len(right) <= 2 and right[0] != "0" and right.isdigit() and 1 <= int(right) <= 16:
        return left, int(right)
    return raw, -1


def selection(values, allow_ids=False):
    require(isinstance(values, list) and len(values) <= 512, "请提交目标牌列表")
    seen_names = set()
    seen_ids = set()
    out = []
    for value in values:
        if allow_ids and type(value) is int and 0 < value <= 2147483647:
            if value not in seen_ids:
                seen_ids.add(value)
                out.append(value)
            continue
        require(isinstance(value, str) and value.strip() and len(value) <= 64 and
                value.isprintable() and '"' not in value and "\\" not in value, "牌名无效")
        base_name, wanted = parse_target_entry(value)
        require(wanted >= 0 and base_name.strip() and "*" not in base_name, "牌名无效")
        if base_name not in seen_names:
            seen_names.add(base_name)
            out.append(f"{base_name}*{wanted}" if wanted > 0 else base_name)
    return out


def preset_state():
    return dict(presets=read_data("presets.json", []), active_targets=read_data("live_targets.json", []))


def change_preset(data):
    require(isinstance(data, dict), "预设需要 JSON 对象")
    name = data.get("name")
    require(isinstance(name, str) and name.isprintable() and 0 < len(name.strip()) <= 24, "预设名须为 1 至 24 字")
    name = name.strip()
    state = preset_state()
    presets = state["presets"]
    old = next((p for p in presets if p["name"] == name), None)
    require(not old or not old.get("builtin"), "内置预设无法修改，请另存新名")
    changed_routes = None
    if data.get("action") == "save":
        require(name != "__clear__", "此名称已用于清空目标")
        sect = group(data.get("sect"), SECTS, "门派")
        cards = selection(data.get("cards"))
        require(cards, "请先标记目标牌")
        item = dict(name=name, sect=sect, cards=cards)
        if old:
            presets[presets.index(old)] = item
        else:
            presets.append(item)
    elif data.get("action") == "delete":
        require(old is not None, "未找到预设")
        bindings = route_state()
        for route in bindings["routes"]:
            for stage, preset in route["stages"].items():
                if preset == name:
                    route["stages"][stage] = ""
                    changed_routes = bindings
        presets.remove(old)
    else:
        raise ValueError("预设操作无效")
    save_library(presets, changed_routes)
    if changed_routes is not None:
        state["routes"] = changed_routes
    return dict(state, ok=True)


def route_state():
    raw = read_data("routes.json", None)
    if raw is None:
        return {"enabled": False, "active_route": "", "routes": []}
    require(isinstance(raw, dict) and isinstance(raw.get("routes"), list), "本地路线文件格式无效")
    return {
        "enabled": bool(raw.get("enabled", False)),
        "active_route": str(raw.get("active_route") or ""),
        "routes": raw.get("routes") if isinstance(raw.get("routes"), list) else [],
    }


def change_route(data):
    require(isinstance(data, dict), "路线需要 JSON 对象")
    action = data.get("action")
    state = route_state()
    routes = list(state["routes"])

    if action == "toggle":
        state["enabled"] = boolean(data.get("enabled"), "自动开关")
    elif action == "select":
        name = data.get("name")
        require(isinstance(name, str), "路线名无效")
        name = name.strip()
        require(not name or any(r.get("name") == name for r in routes), "未找到路线")
        state["active_route"] = name
    elif action == "save":
        name = data.get("name")
        require(isinstance(name, str) and name.isprintable() and 0 < len(name.strip()) <= 24, "路线名须为 1 至 24 字")
        name = name.strip()
        require(name != "__clear__", "此名称已用于清空目标")
        sect = data.get("sect") or ""
        if sect:
            group(sect, SECTS, "门派")
        raw_stages = data.get("stages")
        require(isinstance(raw_stages, dict), "阶段映射无效")
        stages = {}
        for p in ("1", "2", "3", "4", "5"):
            val = raw_stages.get(p, "")
            require(isinstance(val, str) and len(val) <= 32, f"第 {p} 境预设名无效")
            stages[p] = val.strip()
        item = {"name": name, "sect": sect, "stages": stages}
        old_idx = next((i for i, r in enumerate(routes) if r.get("name") == name), None)
        if old_idx is not None:
            routes[old_idx] = item
        else:
            routes.append(item)
        state["routes"] = routes
        state["active_route"] = name
    elif action == "delete":
        name = data.get("name")
        require(isinstance(name, str) and name.strip(), "请提供路线名")
        name = name.strip()
        old = next((r for r in routes if r.get("name") == name), None)
        require(old is not None, "未找到路线")
        routes.remove(old)
        state["routes"] = routes
        if state["active_route"] == name:
            state["active_route"] = routes[0]["name"] if routes else ""
            if not routes:
                state["enabled"] = False
    else:
        raise ValueError("路线操作无效")

    write_data("routes.json", state)
    return dict(state, ok=True)


SHARE_LIMIT = 128 * 1024
STAGES = ("1", "2", "3", "4", "5")


def share_name(value):
    require(isinstance(value, str) and 1 <= len(value) <= 24 and value.isprintable()
            and value.strip() == value and value != "__clear__", "名称须为 1 至 24 个可打印字符")
    return value


def validate_share(payload):
    require(isinstance(payload, dict) and set(payload) == {"v", "p", "r"}
            and type(payload["v"]) is int and payload["v"] == 1, "分享码版本或结构无效")
    ps, rs = payload["p"], payload["r"]
    require(isinstance(ps, list) and isinstance(rs, list), "预设和路线须为列表")
    presets, routes = {}, {}
    for row in ps:
        require(isinstance(row, list) and len(row) == 3, "预设格式无效")
        name, sect, cards = row
        share_name(name)
        group(sect, SECTS, "门派")
        require(name not in presets, "分享码含同名预设")
        cards = selection(cards)
        require(cards, "预设至少需要一张牌")
        presets[name] = dict(name=name, sect=sect, cards=cards)
    for row in rs:
        require(isinstance(row, list) and len(row) == 3, "路线格式无效")
        name, sect, stages = row
        share_name(name)
        if sect != "":
            group(sect, SECTS, "门派")
        require(name not in routes, "分享码含同名路线")
        require(isinstance(stages, list) and len(stages) == 5, "路线必须包含五个境界")
        for stage in stages:
            require(isinstance(stage, str) and (stage in ("", "__clear__") or stage in presets),
                    "路线绑定无效，请检查引用的预设是否齐全")
        routes[name] = dict(name=name, sect=sect, stages=dict(zip(STAGES, stages)))
    return presets, routes


def export_share(data):
    require(isinstance(data, dict), "导出参数无效")
    scope = group(data.get("scope"), ("all", "route", "preset", "targets"), "导出范围")
    ps = read_data("presets.json", [])
    rs = route_state()["routes"] if scope in ("all", "route") else []
    if scope == "preset":
        ps = [p for p in ps if p["name"] == data.get("name")]
        require(ps, "未找到预设")
    elif scope == "route":
        rs = [r for r in rs if r["name"] == data.get("name")]
        require(rs, "未找到路线")
        refs = {rs[0]["stages"].get(i) for i in STAGES}
        ps = [p for p in ps if p["name"] in refs]
    elif scope == "targets":
        cards = selection(read_data("live_targets.json", []), allow_ids=True)
        require(cards, "请先标记目标牌")
        # Older clients may save numeric IDs. Share real card names only.
        live = LIVE_ENGINE._cached_state
        if any(type(c) is int for c in cards):
            catalog = current_catalog()
            names = {int(k): v for k, v in read_data("card_id_map.json", {}).items() if k.isdecimal()}
            names.update({c["id"]: c["name"] for g in catalog["sects"] + catalog["side_jobs"]
                          for c in g["cards"] if "id" in c})
            names.update({c["id"]: c["name"] for c in live.get("pool_catalog", []) + live.get("card_probs", [])})
            cards = [names.get(c) if type(c) is int else c for c in cards]
            require(all(cards), "部分目标编号无法识别，请在对局中重新标星")
        index = live.get("sect_id", 0)
        default = SECT_KEYS[index - 1] if 1 <= index <= len(SECT_KEYS) else SECT_KEYS[0]
        ps = [dict(name=data.get("name", "当前目标"), sect=data.get("sect", default), cards=cards)]
    payload = dict(v=1, p=[[p["name"], p["sect"], p["cards"]] for p in ps],
                   r=[[r["name"], r.get("sect", ""), [r["stages"].get(i, "") for i in STAGES]] for r in rs])
    validate_share(payload)
    raw = json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode()
    require(len(raw) <= SHARE_LIMIT, "内容超过 128 KiB，请分批导出")
    code = base64.urlsafe_b64encode(zlib.compress(raw, 9)).rstrip(b"=").decode("ascii")
    return dict(ok=True, code="YXP1:" + code, preset_count=len(ps), route_count=len(rs))


def decode_share(code):
    require(isinstance(code, str) and code.strip().startswith("YXP1:"), "分享码须以 YXP1: 开头")
    token = code.strip()[5:]
    require(re.fullmatch(r"[A-Za-z0-9_-]+={0,2}", token) and ("=" not in token or len(token) % 4 == 0),
            "分享码字符或填充无效")
    try:
        compressed = base64.b64decode(token + "=" * (-len(token) % 4), altchars=b"-_", validate=True)
        require(base64.urlsafe_b64encode(compressed).rstrip(b"=").decode() == token.rstrip("="), "编码无效")
        stream = zlib.decompressobj()
        # Never flush an unbounded tail. Require exactly one complete stream.
        raw = stream.decompress(compressed, SHARE_LIMIT + 1)
        require(len(raw) <= SHARE_LIMIT and stream.eof and not stream.unused_data
                and not stream.unconsumed_tail, "压缩数据无效")
        return json.loads(raw.decode("utf-8"))
    except (ValueError, zlib.error, RecursionError) as exc:
        raise ValueError("分享码损坏、不完整或超过 128 KiB") from exc


def merge_named(existing, incoming, overwrite):
    merged = {item["name"]: item for item in existing}
    require(len(merged) == len(existing), "本地存在重名记录，请先检查存档")
    count = 0
    for name, item in incoming.items():
        if name in merged and (not overwrite or merged[name].get("builtin")):
            continue
        merged[name] = item
        count += 1
    return list(merged.values()), count


def import_share(data):
    require(isinstance(data, dict), "导入参数无效")
    overwrite = boolean(data.get("overwrite", True), "同名覆盖")
    ps, rs = validate_share(decode_share(data.get("code")))
    presets, np = merge_named(read_data("presets.json", []), ps, overwrite)
    state = route_state()
    state["routes"], nr = merge_named(state["routes"], rs, overwrite)
    # Both files have been validated before publishing either. Preserve local
    # automation choices and never touch the starred selection on import.
    save_library(presets if np else None, state if nr else None)
    return dict(ok=True, imported_presets=np, imported_routes=nr, presets=presets, routes=state)


def save_library(presets, routes):
    """Under STORE_LOCK, restore the exact previous bytes on second-file failure."""
    if presets is None:
        if routes is not None:
            write_data("routes.json", routes)
        return
    path = DATA_DIR / "presets.json"
    original = path.read_bytes() if routes is not None and path.exists() else None
    write_data("presets.json", presets)
    if routes is not None:
        try:
            write_data("routes.json", routes)
        except OSError:
            if original is None:
                path.unlink(missing_ok=True)
            else:
                write_bytes(path.name, original)
            raise


class Handler(BaseHTTPRequestHandler):
    def respond(self, status, content, mime):
        self.send_response(status)
        self.send_header("Content-Type", mime + "; charset=utf-8")
        self.send_header("Content-Length", str(len(content)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(content)

    def json(self, status, data):
        self.respond(status, json.dumps(data, ensure_ascii=False, allow_nan=False).encode(), "application/json")

    def do_GET(self):
        path = urlsplit(self.path).path
        if path == "/api/catalog":
            self.json(200, current_catalog())
            return
        if path == "/api/live":
            self.json(200, live_state())
            return
        if path == "/api/overlay":
            # Offline preview has no Unity plugin to receive in-game clicks.
            self.json(200, {"live": live_state()})
            return
        if path in ("/api/presets", "/api/live-targets", "/api/routes"):
            try:
                with STORE_LOCK:
                    if path == "/api/presets":
                        result = preset_state()
                    elif path == "/api/routes":
                        result = route_state()
                    else:
                        result = read_data("live_targets.json", [])
                self.json(200, result)
            except (ValueError, OSError):
                self.json(500, {"error": "无法读取预设或目标文件"})
            return
        routes = {"/": ("index.html", "text/html"), "/overlay": ("overlay.html", "text/html"),
                  "/style.css": ("style.css", "text/css"), "/app.js": ("app.js", "application/javascript")}
        if path not in routes:
            self.json(404, {"error": "路径不存在"})
            return
        filename, mime = routes[path]
        self.respond(200, (WEB / filename).read_bytes(), mime)

    def _read_json_body(self, limit, message):
        size = int(self.headers.get("Content-Length", "0"))
        if size <= 0 or size > limit:
            remaining = min(max(size, 0), 2 * 1024 * 1024)
            while remaining > 0:
                chunk = self.rfile.read(min(remaining, 65536))
                if not chunk:
                    break
                remaining -= len(chunk)
            self.close_connection = True
            raise ValueError(message)
        return json.loads(self.rfile.read(size).decode("utf-8"))

    def do_POST(self):
        path = urlsplit(self.path).path
        if path in ("/api/presets", "/api/live-targets", "/api/routes", "/api/share/export", "/api/share/import"):
            try:
                limit = 192 * 1024 if path == "/api/share/import" else 64 * 1024
                data = self._read_json_body(limit, "请求体为空或过大")
                with STORE_LOCK:
                    if path == "/api/share/export":
                        result = export_share(data)
                    elif path == "/api/share/import":
                        result = import_share(data)
                    elif path == "/api/presets":
                        result = change_preset(data)
                    elif path == "/api/routes":
                        result = change_route(data)
                    else:
                        targets = selection(data, allow_ids=True)
                        write_data("live_targets.json", targets)
                        live_state()
                        result = {"ok": True, "count": len(targets)}
                self.json(200, result)
            except (json.JSONDecodeError, UnicodeError, RecursionError):
                self.json(400, {"error": "请求格式无效，请检查分享码"})
            except ValueError as exc:
                self.json(400, {"error": str(exc)})
            except OSError:
                self.json(500, {"error": "写入失败，请检查数据目录"})
            return
        if path != "/api/predict":
            self.json(404, {"error": "路径不存在"})
            return
        try:
            result = predict(self._read_json_body(1024 * 1024, "请求体为空或超过 1 MiB"))
        except (ValueError, RecursionError) as exc:
            self.json(400, {"error": str(exc)})
            return
        self.json(200, result)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=8765)
    args = parser.parse_args()
    with ThreadingHTTPServer(("127.0.0.1", args.port), Handler) as server:
        print(f"http://127.0.0.1:{server.server_port}/", flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            sys.exit(0)

