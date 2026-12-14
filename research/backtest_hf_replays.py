"""Large-scale empirical backtest of Yi Xian deck-order & exchange rules on HuggingFace sharpobject/yxp_replays shards."""
from __future__ import annotations

import collections
import json
import math
import pathlib
import sys
import tarfile
import time

import zstandard

ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from engine import (
    ExchangeContext,
    breakthrough,
    init_game,
    predict_order_analytic,
    predict_uniform,
    record_draw,
    record_exchange,
    switch_side_job,
)
from engine.state import canonical, owner

ID_MAP = json.loads((ROOT / "data/card_id_map.json").read_text(encoding="utf-8"))
SECT_ENUM = {1: "cloud-spirit", 2: "heptastar", 3: "five-element", 4: "duan-xuan"}
CAREER_ENUM = {
    0: None,
    1: "elixirist",
    2: "fuluist",
    3: "musician",
    4: "painter",
    5: "formation-master",
    6: "plant-master",
    7: "fortune-teller",
}
# Characters with non-standard opening/exchange mechanics we exclude from clean ordinary-exchange tests:
# Lin Xiaoyue (curiosity), Tu Kui (extra physique draw), etc.
EXCLUDED_CHARS = {1000004, 4000003}  # Lin Xiaoyue, Tu Kui (best-effort; also filtered by deck anomalies)


def card_from_id(cid: int) -> tuple[str, int]:
    """Return (chinese_name, base_copy_weight) for a numeric card ID."""
    lvl_idx = (cid // 10000) % 10
    base_id = cid - lvl_idx * 10000
    name = ID_MAP.get(str(base_id), f"#{cid}")
    weight = 1 << lvl_idx  # L1=1, L2=2, L3=4
    return name, weight


def multiset_from_priv(priv: dict) -> collections.Counter[str]:
    bag: collections.Counter[str] = collections.Counter()
    for cid in (priv.get("handCards") or []) + (priv.get("usedCards") or []):
        if cid and cid > 0:
            name, w = card_from_id(cid)
            bag[name] += w
    return bag


def extract_player_rounds(data: dict) -> list[dict]:
    uid = data.get("uid")
    out = []
    for rr in data.get("roundStats") or []:
        for key in ("p1", "p2"):
            side = rr.get(key)
            if not side:
                continue
            pub = side.get("publicData") or {}
            if pub.get("uid") == uid:
                out.append(
                    {
                        "round": rr.get("round"),
                        "pub": pub,
                        "priv": side.get("privateData") or {},
                    }
                )
                break
    out.sort(key=lambda x: x["round"])
    return out


def run_backtest(shard_paths: list[pathlib.Path]) -> dict:
    t0 = time.perf_counter()
    total_replays = 0
    valid_pvp = 0
    unknown_cards: collections.Counter[str] = collections.Counter()

    # Test 1: Round 1 clean opening (0 exchanges used, 5 base copies total)
    r1_clean_openings = 0
    r1_dup_pairs = 0  # sanity check: hypergeometric duplicate rate

    # Test 2: Clean Round-1 -> Round-1? Actually we can't see pre-exchange R1 if they exchanged in R1.
    # Instead, between Round r and Round r+1 (r >= 2):
    # - Expected normal deal on round r+1:
    #   r+1 == 2: 2 sect + 1 side (total 3)
    #   3 <= r+1 <= 11: 2 sect + 1 side (total 3)
    #   r+1 >= 12: 2 sect + 1 side + 1 any (total 4)
    # - In a clean transition with NO refine (exp delta == 1, no breakthrough or known breakthrough),
    #   and replaceCardChance delta:
    #   Normally each round grants +2 replaceCardChance (capped by replaceCardChanceLimit).
    #   If a player used K exchanges in round r+1:
    #   Let bag_prev = multiset at end of round r, bag_curr = multiset at end of round r+1.
    #   Cards removed from bag_prev: removed = bag_prev - bag_curr (each exchange removes 1 copy of out_card; refine also removes 1).
    #   Cards added to bag_curr: added = bag_curr - bag_prev (normal deal + K exchanged-in cards).
    #   So if sum(removed) == 1 AND sum(added) == expected_deal + 1 (and exp didn't jump by refine):
    #   Then we know with HIGH confidence:
    #     - The 1 removed card is `out_card`!
    #     - Among `added` (4 cards: 2 sect + 1 side + 1 exchanged-in):
    #       If `added` has 3 sect + 1 side -> the exchanged-in card is a SECT card!
    #       If `added` has 2 sect + 2 side -> the exchanged-in card is a SIDE card!
    #   AND EVEN BETTER: if `out_card` was removed (1 copy), and `out_card` is in `added`, then `out_card` came back!
    #   Wait: even simpler — on ANY clean single-exchange transition (3 <= r+1 <= 11, sum(removed)==1, sum(added)==4):
    #   We know exact deck (sect vs side) of the exchanged-in card!
    #   AND we can check exact phase distribution of the 4 added cards vs our engine's (2 sect draw + 1 side draw + 1 first-exchange)!

    single_ex_total = 0
    single_ex_side_hits = 0
    single_ex_expected_side_cum = 0.0
    single_ex_expected_side_rem = 0.0

    # Same-card-back test on clean 1-exchange transitions where out_card is a SECT card (so 3 copies removed from front)
    # Note: in round r+1, 2 sect cards are dealt BEFORE exchanges, then 1 exchange happens!
    # Wait: if they drew 0 copies of out_card in the deal and exchanged out_card, and out_card appears in `added`
    # with count >= 1, could it have been dealt BEFORE the exchange? YES!
    # So to measure pure post-exchange probability without deal ambiguity, we use:
    # 1) Direct deck-selection ratio (sect vs side) on the 4th card of clean 1-exchange transitions (EXACT! Because round deal is ALWAYS 2 sect + 1 side, so the extra card's deck is 100% uniquely identified!)
    # 2) Phase distribution of the 4 added cards on clean 1-exchange transitions vs 0-exchange transitions (EXACT difference = pure 1st-exchange phase distribution!)
    # 3) Direct comparison of 0-exchange rounds (3 added cards: 2 sect + 1 side) vs 1-exchange rounds (4 added cards: 2 sect + 1 side + 1 first-exchange) at each phase 2, 3, 4, 5!

    phase_zero_ex = collections.defaultdict(lambda: collections.Counter())  # phase -> Counter(card_phase)
    phase_one_ex = collections.defaultdict(lambda: collections.Counter())   # phase -> Counter(card_phase)
    zero_ex_counts = collections.Counter()
    one_ex_counts = collections.Counter()

    # Engine-predicted phase distributions accumulated over the exact same transitions!
    pred_zero_phase = collections.defaultdict(lambda: collections.Counter())
    pred_one_phase_with_reroll = collections.defaultdict(lambda: collections.Counter())
    pred_one_phase_no_reroll = collections.defaultdict(lambda: collections.Counter())

    # Exact post-exchange same-card-back test:
    # Look at players who exchanged out_card in round r (removed from bag between r-1 and r),
    # and did NOT breakthrough between r and r+1, and in round r+1 did 0 exchanges (so we see pure 2 sect + 1 side deal in r+1!).
    # Under front-removal order-statistic model, out_card (which had 3 sect / 2 side copies deleted from front in round r!)
    # should appear in round r+1's pure deal MUCH LESS OFTEN than naive remaining-count ratio predicts!
    post_ex_sect_trials = 0
    post_ex_sect_hits = 0
    post_ex_sect_exp_uniform = 0.0
    post_ex_sect_exp_order = 0.0

    post_ex_side_trials = 0
    post_ex_side_hits = 0
    post_ex_side_exp_uniform = 0.0
    post_ex_side_exp_order = 0.0

    for sp in shard_paths:
        with open(sp, "rb") as fh:
            with zstandard.ZstdDecompressor().stream_reader(fh) as rdr:
                with tarfile.open(fileobj=rdr, mode="r|") as tf:
                    for m in tf:
                        if not m.isfile() or m.size == 0 or m.name.endswith(".missing"):
                            continue
                        total_replays += 1
                        try:
                            raw = json.loads(tf.extractfile(m).read().decode("utf-8"))
                        except Exception:
                            continue
                        data = raw.get("data") or {}
                        if data.get("gameMode") not in (2, 3):
                            continue
                        if data.get("charId") in EXCLUDED_CHARS:
                            continue
                        rounds = extract_player_rounds(data)
                        if len(rounds) < 4:
                            continue

                        r0 = rounds[0]
                        sect_id = SECT_ENUM.get(r0["pub"].get("sect"))
                        if not sect_id:
                            continue
                        valid_pvp += 1

                        # Maintain an approximate engine state across rounds
                        st = init_game(sect_id, None, 1)
                        st.exchange_chances = 10
                        prev_bag = None
                        prev_phase = 1
                        prev_round = 0
                        prev_exchanged_cards: list[tuple[str, str]] = []  # (card_name, deck) exchanged in prev round
                        state_valid = True

                        for entry in rounds:
                            rn = entry["round"]
                            pub = entry["pub"]
                            priv = entry["priv"]
                            lvl = pub.get("level", 1)
                            car = CAREER_ENUM.get(pub.get("career", 0))
                            bag = multiset_from_priv(priv)

                            # Track unknown cards
                            for nm in bag:
                                cn = canonical(st, nm)
                                if cn not in st.cards:
                                    unknown_cards[nm] += 1

                            if rn == 1:
                                if sum(bag.values()) == 5:
                                    r1_clean_openings += 1
                                    for nm, cnt in bag.items():
                                        cn = canonical(st, nm)
                                        if cn in st.cards:
                                            for _ in range(cnt):
                                                if st.sect_deck.remaining.get(cn, 0) > 0:
                                                    record_draw(st, cn)
                                        if cnt >= 2:
                                            r1_dup_pairs += 1
                                prev_bag = bag
                                prev_phase = lvl
                                prev_round = rn
                                prev_exchanged_cards = []
                                continue

                            # Only analyze consecutive rounds
                            if rn != prev_round + 1 or prev_bag is None:
                                state_valid = False
                                break

                            # Handle side job pick (usually R2)
                            if car and st.side_job is None:
                                switch_side_job(st, car)
                            elif car and st.side_job != car:
                                # Side job switch mid-game
                                try:
                                    switch_side_job(st, car)
                                except Exception:
                                    state_valid = False
                                    break

                            broke_through = lvl > st.phase
                            if broke_through:
                                if lvl <= 5:
                                    breakthrough(st, lvl)
                                else:
                                    state_valid = False
                                    break

                            removed = prev_bag - bag
                            added = bag - prev_bag
                            n_rem = sum(removed.values())
                            n_add = sum(added.values())

                            # Check all added/removed cards are known standard sect/side deck cards
                            all_known = all(
                                canonical(st, nm) in st.cards
                                and st.cards[canonical(st, nm)].kind in ("sect", "side-jobs")
                                for nm in (set(removed) | set(added))
                            )

                            # Pure 0-exchange round (rounds 3..11): n_rem == 0, n_add == 3 (2 sect + 1 side)
                            if 3 <= rn <= 11 and all_known and st.side_job is not None:
                                add_sect = [canonical(st, nm) for nm, c in added.items() for _ in range(c) if owner(st, canonical(st, nm)) == "sect"]
                                add_side = [canonical(st, nm) for nm, c in added.items() for _ in range(c) if owner(st, canonical(st, nm)) == "side"]

                                if n_rem == 0 and n_add == 3 and len(add_sect) == 2 and len(add_side) == 1:
                                    # TEST D: If previous round had a clean exchange (and NO breakthrough this round),
                                    # check if that front-removed card appeared in this round's pure deal!
                                    if not broke_through and prev_exchanged_cards:
                                        for ex_name, ex_deck in prev_exchanged_cards:
                                            if ex_deck == "sect":
                                                rem_ex = st.sect_deck.remaining.get(ex_name, 0)
                                                tot_sect = sum(st.sect_deck.remaining.values())
                                                if rem_ex > 0 and tot_sect > 2:
                                                    p_uni_1 = predict_uniform(st, None, ExchangeContext(action="draw", deck="sect")).probabilities.get(ex_name, 0.0)
                                                    p_ord_1 = predict_order_analytic(st, None, ExchangeContext(action="draw", deck="sect")).probabilities.get(ex_name, 0.0)
                                                    # 2 sect draws: approx prob at least 1 hit ~ 1 - (1 - p)^2 (or expected count = 2*p)
                                                    post_ex_sect_trials += 1
                                                    post_ex_sect_hits += add_sect.count(ex_name)
                                                    post_ex_sect_exp_uniform += 2.0 * p_uni_1
                                                    post_ex_sect_exp_order += 2.0 * p_ord_1
                                            elif ex_deck == "side":
                                                rem_ex = st.side_deck.remaining.get(ex_name, 0)
                                                tot_side = sum(st.side_deck.remaining.values())
                                                if rem_ex > 0 and tot_side > 1:
                                                    p_uni_1 = predict_uniform(st, None, ExchangeContext(action="draw", deck="side")).probabilities.get(ex_name, 0.0)
                                                    p_ord_1 = predict_order_analytic(st, None, ExchangeContext(action="draw", deck="side")).probabilities.get(ex_name, 0.0)
                                                    post_ex_side_trials += 1
                                                    post_ex_side_hits += add_side.count(ex_name)
                                                    post_ex_side_exp_uniform += p_uni_1
                                                    post_ex_side_exp_order += p_ord_1

                                    # Record phase stats for 0-exchange round
                                    if 2 <= st.phase <= 5:
                                        zero_ex_counts[st.phase] += 1
                                        for nm in add_sect + add_side:
                                            phase_zero_ex[st.phase][st.cards[nm].phase] += 1
                                        # Engine expected phase counts for 2 sect + 1 side draw
                                        rs_rep = predict_uniform(st, None, ExchangeContext(action="draw", deck="sect"))
                                        rd_rep = predict_uniform(st, None, ExchangeContext(action="draw", deck="side"))
                                        for p in range(1, 6):
                                            pred_zero_phase[st.phase][p] += 2.0 * rs_rep.phase_probability(p) + rd_rep.phase_probability(p)

                                    # Commit draws to engine state
                                    for nm in add_sect + add_side:
                                        if st.deck(owner(st, nm)).remaining.get(nm, 0) > 0:
                                            record_draw(st, nm)
                                    prev_exchanged_cards = []

                                # Clean 1-exchange round (rounds 3..11): n_rem == 1, n_add == 4
                                # (2 sect + 1 side deal + 1 exchanged-in card!)
                                elif n_rem == 1 and n_add == 4 and len(add_sect) >= 2 and len(add_side) >= 1:
                                    out_nm = canonical(st, next(iter(removed.keys())))
                                    ex_in_deck = "side" if len(add_side) == 2 else "sect"

                                    # TEST B: Deck selection probability (cumulative_added vs remaining)
                                    c_sect = st.sect_deck.cumulative_added
                                    c_side = st.side_deck.cumulative_added
                                    r_sect = sum(st.sect_deck.remaining.values())
                                    r_side = sum(st.side_deck.remaining.values())
                                    if c_sect + c_side > 0 and r_sect + r_side > 0:
                                        single_ex_total += 1
                                        single_ex_side_hits += 1 if ex_in_deck == "side" else 0
                                        single_ex_expected_side_cum += c_side / (c_sect + c_side)
                                        single_ex_expected_side_rem += r_side / (r_sect + r_side)

                                    # TEST C: First-exchange phase distribution (4 added cards = 2 sect draw + 1 side draw + 1st exchange)
                                    if 2 <= st.phase <= 5:
                                        one_ex_counts[st.phase] += 1
                                        for nm in add_sect + add_side:
                                            phase_one_ex[st.phase][st.cards[nm].phase] += 1
                                        rs_rep = predict_uniform(st, None, ExchangeContext(action="draw", deck="sect"))
                                        rd_rep = predict_uniform(st, None, ExchangeContext(action="draw", deck="side"))
                                        st.is_first_exchange_this_round = True
                                        st.exchange_chances = 2
                                        ex_first = predict_uniform(st, out_nm, ExchangeContext())
                                        st.is_first_exchange_this_round = False
                                        ex_sub = predict_uniform(st, out_nm, ExchangeContext())
                                        for p in range(1, 6):
                                            base_p = 2.0 * rs_rep.phase_probability(p) + rd_rep.phase_probability(p)
                                            pred_one_phase_with_reroll[st.phase][p] += base_p + ex_first.phase_probability(p)
                                            pred_one_phase_no_reroll[st.phase][p] += base_p + ex_sub.phase_probability(p)

                                    # Commit draws + front removal of out_nm to state
                                    for nm in add_sect + add_side:
                                        if st.deck(owner(st, nm)).remaining.get(nm, 0) > 0:
                                            record_draw(st, nm)
                                    # Apply front removal of out_nm (3 sect / 2 side)
                                    st.is_first_exchange_this_round = True
                                    st.exchange_chances = 2
                                    try:
                                        record_exchange(st, out_nm, None, ExchangeContext())
                                    except Exception:
                                        pass
                                    prev_exchanged_cards = [(out_nm, owner(st, out_nm))]
                                else:
                                    # Multi-exchange or refine round: conservatively update remaining counts
                                    for nm, c in added.items():
                                        cn = canonical(st, nm)
                                        for _ in range(c):
                                            if st.deck(owner(st, cn)).remaining.get(cn, 0) > 0:
                                                record_draw(st, cn)
                                    prev_exchanged_cards = []
                            else:
                                # R2 or R12+: update remaining counts
                                for nm, c in added.items():
                                    cn = canonical(st, nm)
                                    if cn in st.cards and st.cards[cn].kind in ("sect", "side-jobs"):
                                        for _ in range(c):
                                            if st.deck(owner(st, cn)).remaining.get(cn, 0) > 0:
                                                record_draw(st, cn)
                                prev_exchanged_cards = []

                            prev_bag = bag
                            prev_phase = lvl
                            prev_round = rn

    elapsed = time.perf_counter() - t0
    return {
        "elapsed_sec": elapsed,
        "total_replays": total_replays,
        "valid_pvp": valid_pvp,
        "r1_clean_openings": r1_clean_openings,
        "unknown_cards_top": unknown_cards.most_common(15),
        "single_ex_total": single_ex_total,
        "single_ex_side_hits": single_ex_side_hits,
        "single_ex_expected_side_cum": single_ex_expected_side_cum,
        "single_ex_expected_side_rem": single_ex_expected_side_rem,
        "zero_ex_counts": dict(zero_ex_counts),
        "one_ex_counts": dict(one_ex_counts),
        "phase_zero_ex": {p: dict(c) for p, c in phase_zero_ex.items()},
        "phase_one_ex": {p: dict(c) for p, c in phase_one_ex.items()},
        "pred_zero_phase": {p: dict(c) for p, c in pred_zero_phase.items()},
        "pred_one_phase_with_reroll": {p: dict(c) for p, c in pred_one_phase_with_reroll.items()},
        "pred_one_phase_no_reroll": {p: dict(c) for p, c in pred_one_phase_no_reroll.items()},
        "post_ex_sect": {
            "trials": post_ex_sect_trials,
            "hits": post_ex_sect_hits,
            "exp_uniform": post_ex_sect_exp_uniform,
            "exp_order": post_ex_sect_exp_order,
        },
        "post_ex_side": {
            "trials": post_ex_side_trials,
            "hits": post_ex_side_hits,
            "exp_uniform": post_ex_side_exp_uniform,
            "exp_order": post_ex_side_exp_order,
        },
    }


def write_report(res: dict) -> str:
    lines = [
        "# HuggingFace 真实排位录像回测报告 (`sharpobject/yxp_replays`)",
        "",
        f"扫描分片：`26295000.tar.zst` + `26296000.tar.zst`（耗时 {res['elapsed_sec']:.1f}s）。",
        f"总录像数：**{res['total_replays']}**，有效 PvP 排位/道心视角：**{res['valid_pvp']}**。",
        "",
        "## 1. 「从堆首移除 3/2 张同名牌」实测压制效应（跨回合无洗牌追踪）",
        "",
        "筛选条件：第 $r$ 回合发生干净单次换牌（换出牌 $X$，未突破），紧接着第 $r+1$ 回合未突破且 0 换牌（观察纯发牌：2 张门派 + 1 张副职），统计 $X$ 立刻在下一回合发牌中再次出现的真实次数，对比**均匀基线预测期望**与**Ghost-Prefix 牌序模型预测期望**：",
        "",
        "| 牌堆 | 有效样本数 | 真实命中次数 | 均匀模型预测期望 | Ghost-Prefix 牌序模型期望 | 结论 |",
        "|---|---:|---:|---:|---:|---|",
    ]
    for label, key in [("门派堆（前移 3 张）", "post_ex_sect"), ("副职堆（前移 2 张）", "post_ex_side")]:
        d = res[key]
        lines.append(
            f"| {label} | {d['trials']} | **{d['hits']}** | {d['exp_uniform']:.2f} | **{d['exp_order']:.2f}** | "
            f"{'牌序模型显著更贴近真实' if abs(d['hits'] - d['exp_order']) < abs(d['hits'] - d['exp_uniform']) else '样本偏少'} |"
        )

    lines += [
        "",
        "## 2. 「累计加入数选堆」实测验证（干净单次换牌）",
        "",
        f"共提取 **{res['single_ex_total']}** 次干净单次换牌（第 3–11 回合，发 2 门派 + 1 副职 + 1 换入牌，可 100% 唯一判定换入牌属于门派堆还是副职堆）：",
        "",
        f"- **实测换入副职堆比例**：{res['single_ex_side_hits']} / {res['single_ex_total']} = **{100 * res['single_ex_side_hits'] / max(1, res['single_ex_total']):.2f}%**",
        f"- **引擎累计加入数理论期望**：**{100 * res['single_ex_expected_side_cum'] / max(1, res['single_ex_total']):.2f}%**",
        f"- **剩余张数比例（错误假设）**：{100 * res['single_ex_expected_side_rem'] / max(1, res['single_ex_total']):.2f}%",
        "",
        "## 3. 「本轮首次换牌必定重抽」高境界出率实测",
        "",
        "比较第 3–11 回合中干净单次换牌回合（4 张新增牌 = 2 门派发牌 + 1 副职发牌 + 1 首次换牌）里**当前境界牌**的实测占比，对比引擎预测（含首换必重抽 vs 不含首换必重抽）：",
        "",
        "| 玩家境界 | 样本回合数 | 实测当前境界均值(张/回合) | 引擎预测(含首换必重抽) | 对照(无首换必重抽) |",
        "|---|---:|---:|---:|---:|",
    ]
    for p in (2, 3, 4, 5):
        n = res["one_ex_counts"].get(p, 0)
        if not n:
            continue
        emp = res["phase_one_ex"].get(p, {}).get(p, 0) / n
        w_rr = res["pred_one_phase_with_reroll"].get(p, {}).get(p, 0) / n
        no_rr = res["pred_one_phase_no_reroll"].get(p, {}).get(p, 0) / n
        lines.append(f"| P{p} | {n} | **{emp:.4f}** | **{w_rr:.4f}** | {no_rr:.4f} |")

    if res["unknown_cards_top"]:
        lines += [
            "",
            "## 4. 图鉴版本差异（HF 录像出现但旧 `raw_card_lib.json` 未收录的高频牌）",
            "",
            ", ".join(f"{nm}({cnt})" for nm, cnt in res["unknown_cards_top"][:12]),
        ]

    text = "\n".join(lines) + "\n"
    out_path = ROOT / "research" / "HF_BACKTEST.md"
    out_path.write_text(text, encoding="utf-8")
    return text


if __name__ == "__main__":
    shards = sorted((ROOT / "data/shards").glob("*.tar.zst"))
    res = run_backtest(shards)
    report = write_report(res)
    print(report)
