"""Reproduce the v23 order experiments with Python 3.12's standard library."""
from __future__ import annotations

import sys
from collections import Counter
from dataclasses import replace
from math import comb, isclose, sqrt
from pathlib import Path
from random import Random

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from engine import (
    CardDef, ExchangeContext, GameState, init_game, predict_order_analytic,
    predict_uniform, record_draw, record_exchange,
)

TRIALS = 50_000
OFFSETS = (0, 5, 10, 20, 40)
PHASES = {3: "金丹", 4: "元婴", 5: "化神"}
SEED = 20261214


def check(actual, expected):
    if not isclose(actual, expected, abs_tol=1e-12):
        raise AssertionError(f"{actual} differs from {expected}")


def check_mc(observed, exact):
    # Five standard errors plus a one-count allowance for very rare events.
    if abs(observed-exact) > 5*sqrt(exact*(1-exact)/TRIALS) + 1/TRIALS:
        raise AssertionError(f"MC {observed} differs from reference {exact}")


def table(lines, headers):
    lines.extend(["", "|" + "|".join(headers) + "|", "|" + "|".join("---" for _ in headers) + "|"])


def row(lines, *values):
    lines.append("|" + "|".join(map(str, values)) + "|")


def simulate(counts, removals, targets, offsets, seed):
    """Literal deck oracle. No predictor, conditional sampler or engine draw routine."""
    rng = Random(seed)
    template = list(Counter(counts).elements())
    hits = {d: Counter() for d in offsets}
    for _ in range(TRIALS):
        cards = template.copy()
        rng.shuffle(cards)
        for name, k in removals:
            for _ in range(k):
                cards.remove(name)
        for d in offsets:
            hits[d][cards[d]] += 1
    return {d: [hits[d][n]/TRIALS for n in targets] for d in offsets}


def position_x(n, m, k, d):
    # Original position d+k is X and at least k of its predecessors are X.
    return m/n * sum(comb(d+k, j)*comb(n-1-d-k, m-1-j)
                     for j in range(k, min(d+k, m-1)+1)) / comb(n-1, m-1)


def prefix_counts(n, m, k, d):
    # The number of visible X in the first d is max(H-k,0), where H counts
    # X in the first d+k original positions (even if fewer than k occur there).
    weights = Counter()
    for j in range(min(m, d+k)+1):
        weights[max(0, j-k)] += comb(m, j)*comb(n-m, d+k-j)/comb(n, d+k)
    check(sum(weights.values()), 1)
    return weights


def projected_forecasts(n, m, k, d, y_count, deck):
    """Average public one-step predictions over all unobserved prefix classes.

    Once a live X has appeared all its ghosts have passed. Only the remaining
    counts matter then. With zero X observed the binary history is unique.
    Untouched labels form a uniform permutation independent of X positions.
    """
    weights = prefix_counts(n, m, k, d)
    predictions = [0., 0., 0.]
    for observed, w in weights.items():
        if not w:
            continue
        kind = "sect" if deck == "sect" else "side-jobs"
        defs = {name: CardDef(name, 1, deck, kind) for name in ("X", "other")}
        state = GameState("cloud-spirit", "musician", defs)
        physical = state.deck(deck)
        physical.remaining = {"X": m, "other": n-m}
        physical.cumulative_added = n
        physical.shuffle()
        record_exchange(state, "X")
        for name, amount in (("X", observed), ("other", d-observed)):
            for _ in range(amount):
                record_draw(state, name, deck)
        ctx = ExchangeContext(action="draw", deck=deck)
        predictions[0] += w * physical.remaining["X"]/(n-k-d)
        for i, predictor in enumerate((predict_uniform, predict_order_analytic), 1):
            predictions[i] += w * predictor(state, None, ctx).probabilities.get("X", 0)
    return [(p, (1-p)*y_count/(n-m)) for p in predictions]


def front_experiment(lines):
    lines.extend(["", "## 1　换出一张牌后，同名牌和目标牌各有多大机会出现在堆顶？", "",
                  "使用云灵剑宗与琴师的完整解锁牌池。先从均匀牌堆抽走一张 X，使其剩 7 张，再换出。"
                  "门派移除最靠前的 3 张 X，副职移除 2 张。Y 取该堆的一种当前境界牌。",
                  "", "这里测指定堆的物理位置。d=0 是移除后可供换牌抽取的第一张；d=5 是再越过五张后的第六张。"
                  "中途不突破、不插回，也不根据已越过的牌名选择样本。实战中选堆和低境重抽还会改变最终到手率。"])
    errors = []
    for p in (3,5):
        for key,x,y,k in (("sect","轻剑","云剑•汇灵" if p==3 else "万法归灵剑",3),
                          ("side","土行曲","断肠曲" if p==3 else "天音困仙曲",2)):
            s = init_game("cloud-spirit","musician",p)
            record_draw(s,x,key)
            counts = s.deck(key).remaining
            n, m, r = sum(counts.values()), counts[x], counts[y]
            seed = SEED + p*10 + k
            sims = simulate(counts, [(x,k)], [x,y], OFFSETS, seed)
            lines += ["", f"### {PHASES[p]}·{'门派' if key=='sect' else '副职'}，X 为{x}，Y 为{y}",
                      "", f"移除前共 {n} 张，X 有 {m} 张，Y 有 {r} 张。"]
            table(lines, ["d","牌","余量比 r/N","predict_uniform","predict_order_analytic","独立模拟","解析−模拟（百分点）"])
            for d in OFFSETS:
                values = projected_forecasts(n,m,k,d,r,key)
                px = position_x(n,m,k,d)
                exact = (px,(1-px)*r/(n-m))
                for i, name in enumerate((x,y)):
                    naive, uniform, analytic = (pair[i] for pair in values)
                    mc = sims[d][i]
                    check(naive, uniform)
                    check(analytic, exact[i])
                    check_mc(mc, analytic)
                    errors.append(abs(mc-analytic)*100)
                    row(lines,d,name,*(f"{v:.7%}" for v in (naive,uniform,analytic,mc)),
                        f"{100*(analytic-mc):+.4f}")
    lines += ["", f"40 项解析值均与独立组合公式相符（绝对容差 10⁻¹²）。与每场景 {TRIALS:,} 次洗牌相比，"
              f"平均绝对误差 {sum(errors)/len(errors):.4f} 个百分点，最大 {max(errors):.4f} 个百分点。"
              "模拟零命中仍可能对应非零的小概率。", "",
              "计算方法：移除 k 张后，第 d+1 张是 X，要求原堆第 d+k+1 张是 X，且此前至少出现 k 张 X。"
              "当 d=0 时，概率为 C(7,k+1)/C(N,k+1)。其他牌名保持相对顺序，Y 在所有非 X 中的占比恒为 r/(N−7)。"
              "调用预测器时将非 X 合并，并屏蔽境界重抽。按超几何概率平均各种已抽 X 张数，再按非 X 占比还原 Y。"
              "余量比也对同一批可能的前缀取期望。四组模拟直接洗实际牌名、删除首个同名副本、读取指定位置。"]


def immediate_rewards(lines):
    lines += ["", "### 实际普通换牌拿到 X、Y 的概率", "",
              "沿用上面四副牌，改测整次换牌。按累计加入数选堆，低境牌按首换或后续换牌规则重抽一次。"
              "模拟从两堆各自的独立随机排列取牌。被退回的牌插入 N 个等概率位置之一，只有插到最前才影响下一张。"]
    table(lines, ["境界","换出","次数","目标","均匀预测","解析预测","独立模拟"])
    for phase in (3, 5):
        for key, x, y, k in (("sect", "轻剑", "云剑•汇灵" if phase==3 else "万法归灵剑", 3),
                             ("side", "土行曲", "断肠曲" if phase==3 else "天音困仙曲", 2)):
            s = init_game("cloud-spirit", "musician", phase)
            record_draw(s, x, key)
            rng = Random(SEED + phase*100 + k)
            decks = {key: list(Counter(s.deck(key).remaining).elements()) for key in ("sect","side")}
            sizes = {src: len(cards) - (k if src == key else 0) for src,cards in decks.items()}
            sect_weight = s.sect_deck.cumulative_added / (s.sect_deck.cumulative_added+s.side_deck.cumulative_added)
            hits = {True: Counter(), False: Counter()}
            for _ in range(TRIALS):
                tops = {}
                for src, cards in decks.items():
                    # At most k hidden cards precede the first two survivors.
                    prefix = rng.sample(cards, k+2 if src == key else 2)
                    if src == key:
                        for _ in range(min(k, prefix.count(x))):
                            prefix.remove(x)
                    tops[src] = prefix[:2]
                src = "sect" if rng.random() < sect_weight else "side"
                initial = tops[src][0]
                p = s.cards[initial].phase
                for first in (True, False):
                    name = initial
                    guaranteed = first and p <= 2
                    if guaranteed or (p < phase and rng.random() < sizes[src]/1024):
                        dest = ("sect" if rng.random() < sect_weight else "side") if guaranteed else src
                        if dest != src:
                            name = tops[dest][0]
                        elif rng.randrange(sizes[src]) != 0:
                            name = tops[src][1]
                    hits[first][name] += 1
            for first, counts in hits.items():
                s.is_first_exchange_this_round = first
                analytic = predict_order_analytic(s,x).probabilities
                uniform = predict_uniform(s,x).probabilities
                for target in (x,y):
                    mc = counts[target]/TRIALS
                    check_mc(mc,analytic[target])
                    row(lines,PHASES[phase],x,"首次" if first else "后续",target,
                        *(f"{v:.6%}" for v in (uniform[target],analytic[target],mc)))


def untouched_top(counts, junk, target):
    # A target at original index t becomes first if every preceding card was
    # deleted. Count unordered prefixes with at most three of each junk name.
    prefixes = [1]
    for name in junk:
        updated = [0]*(len(prefixes)+3)
        for t, ways in enumerate(prefixes):
            for j in range(4):
                updated[t+j] += ways*comb(counts[name], j)
        prefixes = updated
    n = sum(counts.values())
    return sum(ways/comb(n,t)*counts[target]/(n-t) for t,ways in enumerate(prefixes))


def compaction(lines):
    s = init_game("cloud-spirit","musician",3)
    junk = ["轻剑","剑挡","剑劈","震雷剑","飞牙剑"]
    y = "云剑•汇灵"
    # Conditional late-phase snapshot after known ordinary top losses.
    counts = {name:2 for name in s.sect_deck.remaining}
    counts.update(dict.fromkeys(junk,7))
    counts[y] = 8
    s.sect_deck.remaining = counts.copy()
    s.sect_deck.shuffle()
    s.exchange_chances = 5
    for name in junk:
        record_exchange(s,name,"土行曲",ExchangeContext(priority_deck="side"))
    n = sum(counts.values())
    naive = counts[y]/(n-15)
    exact = untouched_top(counts,junk,y)
    mc, = simulate(counts,[(name,3) for name in junk],[y],[0],SEED)[0]
    check_mc(mc,exact)
    # Project to physical top only, retaining the real deck and event log.
    probe = replace(s,phase=1)
    ctx = ExchangeContext(action="draw",deck="sect")
    analytic = predict_order_analytic(probe,None,ctx).probabilities[y]
    uniform = predict_uniform(probe,None,ctx).probabilities[y]
    check(naive, uniform)
    lines += ["", "## 2　连续换出五种杂牌", "",
              f"金丹门派堆起始 {n} 张。轻剑、剑挡、剑劈、震雷剑、飞牙剑各余 7 张，"
              f"{y}余 8 张，其余已解锁门派牌各余 2 张。已知普通堆顶损耗后，余牌起始顺序均匀。"
              "同一境界内各换出一种杂牌，五次均优先副职、收到土行曲，因此门派堆只发生五次前部移除。测随后门派堆顶。"]
    table(lines,["目标","换前","换后余量比 / 均匀预测","换后解析预测","独立精确值","独立模拟"])
    row(lines,y,*(f"{v:.5%}" for v in (counts[y]/n,uniform,analytic,exact,mc)))
    lines += ["", f"比换后余量比多 {100*(exact-naive):.3f} 个百分点，相对提升 {(exact/naive-1):.2%}。"
              f"此处引擎切换到多牌名近似，解析值与精确值相差 {abs(exact-analytic)*100:.4f} 个百分点。"
              "精确值枚举原堆顶到第一张目标牌之前所有可能被删光的前缀：前缀只能含五种杂牌，且每种最多三张。"]


def first_exchange(lines):
    lines += ["", "## 3　首换能多拿多少当前境界牌？", "",
              "云灵剑宗＋琴师，全量解锁，普通换出练笔。首换与后续换牌各从同一个均匀状态起算。"
              "两种情形均无优先效果、无好奇心，最多重抽一次。这里计入重新选堆及放回后抽回原牌的可能。"]
    table(lines,["当前境界","首次换牌","后续换牌","首次净增（百分点）"])
    for p in PHASES:
        s = init_game("cloud-spirit","musician",p)
        decks = (s.sect_deck,s.side_deck)
        total = sum(d.cumulative_added for d in decks)
        current = sum(v for d in decks for n,v in d.remaining.items() if s.cards[n].phase==p)/total
        results = []
        for first in (True,False):
            s.is_first_exchange_this_round = first
            actual = predict_order_analytic(s,"练笔").phase_probability(p)
            expected = current
            for d in decks:
                size = sum(d.remaining.values())
                hit = sum(v for n,v in d.remaining.items() if s.cards[n].phase==p)/size
                for n,v in d.remaining.items():
                    q = s.cards[n].phase
                    if q < p:
                        expected += v/total*(current if first and q<=2 else size/1024*hit)
            check(actual,expected)
            results.append(actual)
        a,b = results
        row(lines,PHASES[p],f"{a:.5%}",f"{b:.5%}",f"{100*(a-b):+.4f}")


def thinning(lines):
    s = init_game("cloud-spirit","musician",1)
    target = "土行曲"
    counts = s.sect_deck.remaining
    s.sect_deck.remaining = dict(list(counts.items())[:3] + [(list(counts)[3],6)])
    s.sect_deck.shuffle()
    check(sum(s.sect_deck.remaining.values()),30)
    lines += ["","## 4　副职牌越少，点名一张牌越容易吗？","",
              "炼气期，门派余 30 张，累计加入数固定为门派 96、副职 24。土行曲始终余 1 张。"
              "各行代表一个均匀余堆快照，副职其他余牌均为破音。普通不限堆抽牌无境界重抽。"]
    table(lines,["副职余量","按两堆总余量猜测","实际选副职","实际拿土行曲","差（百分点）","实际 / 猜测"])
    for size in (8,4,2,1):
        s.side_deck.remaining = {target:1,"破音":size-1}
        s.side_deck.shuffle()
        dist = predict_order_analytic(s,None,ExchangeContext(action="draw")).probabilities
        selected = sum(dist.get(n,0) for n in s.side_deck.remaining)
        actual, naive = dist[target], 1/(30+size)
        check(selected,.2)
        check(actual,.2/size)
        row(lines,size,f"{naive:.4%}",f"{selected:.2%}",f"{actual:.4%}",
            f"{100*(actual-naive):+.4f}",f"{actual/naive:.2f}×")
    lines += ["","副职只剩目标牌时，每次普通不限堆抽牌有 20% 拿到它。若改为计出万全，且门派余 30 张化神、"
              "副职只余 1 张炼气，副职牌的命中率是 1/31；同一余量下炼化魔韵道果，走火入魔率是 20%。"]


def main():
    lines = ["# v23 牌序与换牌概率验证", "",
             "依据玩家指南的规则模型。实验 1、2 各场景独立洗牌 50,000 次；实验 3、4 直接计算概率。"
             "模拟验证的是模型，未使用实战录像。重跑命令为 `python research/verify_order_effect.py`。"]
    front_experiment(lines)
    immediate_rewards(lines)
    compaction(lines)
    first_exchange(lines)
    thinning(lines)
    (ROOT/"research"/"FINDINGS.md").write_text("\n".join(lines)+"\n",encoding="utf-8")
    print("Verified all four experiments; wrote research/FINDINGS.md")


if __name__ == "__main__":
    main()
