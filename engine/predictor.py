"""Single-reward predictions under the v23 player guide."""
from __future__ import annotations

from collections import Counter
from collections.abc import Callable, Iterable, Mapping
from typing import TypeVar
from dataclasses import replace
from functools import lru_cache
from math import prod
from random import Random

from . import order
from .models import CardDef, CardProb, Deck, DeckState, ExchangeContext, GameState, PredictionReport
from .state import FAIL, FLAGS, GUIDE_COUNTS, TICKETS, canonical, owner, settlement

K = TypeVar("K")
Distribution = dict[str, float]
TopLaw = tuple[Distribution, Callable[[str], Distribution]]
Hidden = tuple[int, ...]
Posterior = Mapping[Hidden, float]
KEYS: tuple[Deck, Deck] = ("sect", "side")
SURPRISE = ("小鱼干", "猫薄荷", "逗猫棒", "云剑•飞砂", "青铜猫")


def _split(names: Iterable[str]) -> Distribution:
    names = list(names) or [FAIL]
    return {name: 1 / len(names) for name in names}


def _add(result: Counter[K], dist: Mapping[K, float], weight: float) -> None:
    for name, p in dist.items():
        result[name] += p * weight


def fortune_names(state: GameState, category: str, phase: int) -> list[str]:
    names = sorted({c.name for c in state.cards.values()
                    if c.kind == "fortune" and c.category == category and c.phase == phase})
    return names


def curiosity_phases(category: str, maximum: int) -> list[float]:
    weights = [n / p**1.5 for p, n in enumerate(GUIDE_COUNTS[category][:maximum], 1)]
    weights[-1] *= 2 / 3
    return [v / sum(weights) for v in weights]


def generated(state: GameState, out: str, ctx: ExchangeContext, curious: bool) -> dict[str, float] | None:
    if curious and state.curiosity_remaining == 1 and not state.had_catnip:
        return {"猫薄荷": 1.0}
    if not curious and out not in TICKETS and out not in FLAGS["direct_generate"]:
        return None
    cards = {c.name: c for c in state.cards.values()}.values()
    result = Counter()
    if curious:
        _add(result, _split(n for n in SURPRISE if n != out), .9)
        for category in ("talisman", "spiritual-pet"):
            cap = state.phase
            if out in state.cards and state.cards[out].category == category:
                cap = max(cap, state.cards[out].phase)
            for phase, weight in enumerate(curiosity_phases(category, cap), 1):
                names = fortune_names(state, category, phase)
                _add(result, _split(n for n in names if n != out), .05 * weight)
        return dict(result)
    if out in TICKETS:
        category = state.sect if TICKETS[out] == "secret_art" else TICKETS[out]
        phase = ctx.ticket_phase
        if phase is None or not 1 <= phase <= 5:
            raise ValueError("expected the printed ticket_phase")
        for i, weight in ((phase, .9), (phase + 1, .1)):
            _add(result, _split(fortune_names(state, category, i)), weight)
        return dict(result)
    if out == "以画入道":
        return _split(c.name for c in cards if owner(state, c.name) == "sect" and (
                          c.category == state.sect or c.name == "猫薄荷" or c.kind == "fusion")
                      and c.phase == state.phase and c.name in state.ever_in_pool)
    if out == "触类旁通":
        return _split(c.name for c in cards if c.kind == "side-jobs" and c.category != "painter"
                      and 2 <= c.phase <= state.phase)
    if out == "妙笔生花":
        if state.phase < 3:
            return None
        return _split(c.name for c in cards if (c.kind in ("sect", "side-jobs", "fusion") or c.name == "猫薄荷") and c.has_level_two
                      and c.name in state.ever_in_pool and 3 <= c.phase <= state.phase)
    def element(c: CardDef) -> str | None:
        return c.element or (c.name[0] if c.name.startswith(tuple(x+"灵" for x in "金木水火土")) else None)
    allowed = [c for c in cards if c.phase <= state.phase and element(c)
               and (c.kind == "sect" or c.element)]
    preferred = [c for c in allowed if element(c) == ctx.first_element]
    return _split(c.name for c in preferred or allowed)


def priorities(state: GameState, ctx: ExchangeContext, payment: str) -> tuple[Deck | None, bool]:
    counts = state.priority_counts
    deck = ctx.priority_deck or next((k for k in KEYS if counts.get(k, 0) > 0), None)
    phase = (ctx.priority_phase or counts.get("phase", 0) > 0 or counts.get("breakthrough", 0) > 0
             or (ctx.ji_chu_wan_quan and state.is_first_exchange_this_round)
             or (ctx.tian_yan and payment == "chance" and state.exchange_chances == 1))
    return deck, phase


def _with_history(deck: DeckState) -> DeckState:
    if deck.event_log:
        return deck
    # Without chronology, place net additions first and permanent draws last.
    # Return rejected copies before the last available copy can be consumed.
    initial = Counter(deck.initial_at_shuffle or deck.remaining)
    losses = initial.copy()
    losses.subtract(deck.front_removed_since_shuffle)
    losses.subtract(deck.remaining)
    events = [("insert", name, -n) for name, n in losses.items() if n < 0]
    for name in sorted(losses.keys() | deck.rerolled_back_counts.keys()):
        removed = deck.front_removed_since_shuffle.get(name, 0)
        available = initial[name] + max(0, -losses[name])
        front = [("front", name, removed)] if removed else []
        pairs = [("top", name, 1), ("insert", name, 1)] * deck.rerolled_back_counts.get(name, 0)
        events.extend(front + pairs if removed < available else pairs + front)
    for name, n in losses.items():
        events.extend([("top", name, 1)] * max(0, n))
    if events and sum(n for op, _, n in events if op == "top") != deck.drawn_from_top_since_shuffle:
        raise ValueError("aggregate history does not account for the recorded top draws")
    return replace(deck, initial_at_shuffle=dict(initial), event_log=events)


def _physical(state: GameState, out: str | None, use_history: bool) -> dict[Deck, DeckState]:
    decks = {}
    for key in KEYS:
        deck = state.deck(key)
        if use_history:
            deck = _with_history(deck)
        counts = {n: v for n, v in deck.remaining.items() if v > 0}
        events = deck.event_log
        if out in counts and key == owner(state, out) and out not in FLAGS["no_pool_remove"]:
            n = min(counts[out], 3 if key == "sect" else 2)
            counts[out] -= n
            if not counts[out]:
                del counts[out]
            events = [*events, ("front", out, n)]
        decks[key] = replace(deck, remaining=counts, event_log=events)
    return decks


def _weights(decks: dict[Deck, DeckState], forced: Deck | None = None, *,
             cumulative: bool = False, fallback: bool = True) -> Counter[Deck]:
    weights = {k: (int(k == forced) if forced else d.cumulative_added if cumulative
                   else sum(d.remaining.values())) for k, d in decks.items()}
    result = Counter()
    total = sum(weights.values())
    for k, w in weights.items():
        if w:
            other = "side" if k == "sect" else "sect"
            actual = other if fallback and not decks[k].remaining else k
            result[actual] += w / total
    return result


def _normalized(counts: Mapping[K, float]) -> dict[K, float]:
    total = sum(counts.values())
    return {k: v / total for k, v in counts.items() if v} if total else {FAIL: 1.0}


def _rules(state: GameState, out: str, ctx: ExchangeContext, history: bool
           ) -> tuple[Distribution | None, int, dict[Deck, DeckState], Mapping[Deck, float]]:
    preferred, phase, curious = None, False, False
    if ctx.action == "exchange":
        _, payment, curious = settlement(state, out, ctx)
        if payment == "unpaid":
            raise ValueError("exchange cannot be paid")
        reward = generated(state, out, ctx, curious)
        if reward is not None:
            return reward, 2 if out == "妙笔生花" and not curious else 1, {}, {}
        preferred, phase = priorities(state, ctx, payment)
    decks = _physical(state, out if ctx.action == "exchange" else None, history)
    if ctx.action in ("exchange", "draw") and not (preferred or phase):
        fallback = ctx.action == "exchange" or ctx.deck != "sect"
        return None, 1, decks, _weights(decks, ctx.deck, cumulative=True, fallback=fallback)
    fruit = ctx.action == "fruit"
    forced = preferred or ctx.deck
    weights = _weights(decks, None if fruit else forced, cumulative=fruit, fallback=not fruit)
    eligible = {canonical(state, n) for n in ctx.eligible}
    filtered = {}
    for k, d in decks.items():
        if ctx.action == "conditional":
            filtered[k] = {n: v for n, v in d.remaining.items() if n in eligible}
        else:
            target = 5 if fruit else state.phase
            matches = {n: v for n, v in d.remaining.items() if state.cards[n].phase == target}
            filtered[k] = matches if fruit else (matches if phase and matches else d.remaining)
    if ctx.action == "conditional" and forced:
        weights = {forced: 1.0}
    result = Counter()
    for k, w in weights.items():
        pool = filtered[k]
        if not pool and ctx.action == "conditional" and not forced:
            pool = filtered["side" if k == "sect" else "sect"]
        _add(result, _normalized(pool), w)
    return result or {FAIL: 1.0}, 1, decks, weights


def _reroll(state: GameState, ctx: ExchangeContext, name: str, size: int) -> tuple[float, bool]:
    phase = state.cards[name].phase
    if phase >= state.phase:
        return 0., False
    exchange = ctx.action == "exchange"
    if exchange and state.is_first_exchange_this_round and phase <= 2:
        return 1., True
    denom = 512 << (min(state.phase, 3) - 2 if exchange else state.phase - 2)
    return min(1., size / denom), False


def _report(state: GameState, dist: Mapping[str, float], level: int) -> PredictionReport:
    return PredictionReport([CardProb(n, p, state.cards[n].phase if n in state.cards else
                                      int(n.split("/")[2]) if n.startswith("图鉴缺名/") else 0,
                                      1 if n == FAIL else level)
                             for n, p in sorted(dist.items()) if p > 0])


def _top_model(deck: DeckState) -> TopLaw:
    """Return first marginal and the second-card law conditional on the first name."""
    counts = deck.remaining
    _, events = order.history(deck)
    if not events:
        top = _normalized(counts)
        return top, lambda first: _normalized(counts | {first: counts[first] - 1})

    prepared = _ghost_history(deck)
    if prepared is not None:
        names, posterior = prepared
        return _front_model(counts, names, posterior)

    models = order.marginals(deck)
    top = order.top_distribution(counts, models)
    def second(first: str) -> Distribution:
        remaining = counts | {first: counts[first] - 1}
        updated = {}
        for name, model in models.items():
            after = replace(model)
            after.observe(("top", first, 1), name)
            updated[name] = after
        return order.top_distribution(remaining, updated)
    return top, second


@lru_cache(4096)
def _next_visible(live: Hidden, hidden: Hidden) -> Counter[tuple[int, Hidden]]:
    """Joint law of first visible group and invisible copies still behind it."""
    total = sum(live) + sum(hidden)
    result = Counter()
    for i, n in enumerate(live):
        if not n:
            continue
        if hidden[i]:
            rest = list(hidden)
            rest[i] -= 1
            _add(result, _next_visible(live, tuple(rest)), (n + hidden[i]) / total)
        else:
            result[i, hidden] += n / total
    return result


def _ghost_history(deck: DeckState) -> tuple[tuple[str, ...], Posterior] | None:
    start, events = order.history(deck)
    removed = Counter()
    for op, name, n in events:
        if op not in ("front", "top"):
            return None
        if op == "front":
            removed[name] += n
    if prod(n + 1 for n in removed.values()) > 128 or sum(removed.values()) >= 100:
        return None
    names = tuple(removed)
    groups = {n: i for i, n in enumerate(names)}
    other = len(names)
    live = [start[n] for n in names] + [sum(v for n, v in start.items() if n not in groups)]
    posterior = {(0,) * len(live): 1.}
    for op, name, count in events:
        i = groups.get(name, other)
        if op == "front":
            updated = Counter()
            for h, w in posterior.items():
                hidden = list(h)
                hidden[i] = h[i] + count if live[i] > count else 0
                updated[tuple(hidden)] += w
            posterior = updated
            live[i] -= count
        else:
            for _ in range(count):
                updated = Counter()
                for h, w in posterior.items():
                    for (j, rest), q in _next_visible(tuple(live), h).items():
                        if j == i:
                            updated[rest] += w * q
                if not updated:
                    raise ValueError("impossible observed top")
                posterior = _normalized(updated)
                live[i] -= 1
    return names, posterior


def _front_model(counts: dict[str, int], names: tuple[str, ...], posterior: Posterior) -> TopLaw:
    group = {name: i for i, name in enumerate(names)}
    other = len(names)
    live = (*[counts.get(n, 0) for n in names], sum(v for n, v in counts.items() if n not in group))
    first = Counter()
    for hidden, weight in posterior.items():
        _add(first, _next_visible(live, hidden), weight)
    marginal = Counter()
    for (i, hidden), p in first.items():
        marginal[i] += p
    def expand(weights: Mapping[int, float], first_name: str | None = None) -> Distribution:
        result = {}
        for n, v in counts.items():
            i = group.get(n, other)
            available = v - (n == first_name)
            denom = live[i] - (first_name is not None and group.get(first_name, other) == i)
            if available:
                result[n] = weights[i] * available / denom
        return result

    @lru_cache(None)
    def second_groups(i: int) -> Counter[int]:
        reduced = list(live)
        reduced[i] -= 1
        result = Counter()
        for (j, hidden), p in first.items():
            if j == i:
                for (k, _), q in _next_visible(tuple(reduced), hidden).items():
                    result[k] += p * q / marginal[i]
        return result

    def second(name: str) -> Distribution:
        return expand(second_groups(group.get(name, other)), name)
    return expand(marginal), second


def _phase_groups(state, deck, analytic):
    """Ordinary names of equal phase share a reroll rate and are exchangeable."""
    biased = {n for op, n, _ in deck.event_log if op in ("front", "insert")} if analytic else set()
    representatives = {}
    labels = {n: n if n in biased else representatives.setdefault(state.cards[n].phase, n)
              for n in deck.remaining}
    def label(n):
        return labels.get(n, n)
    def grouped(counts):
        result = Counter()
        for n, count in counts.items():
            result[label(n)] += count
        return dict(result)
    groups = {}
    for n, g in labels.items():
        groups.setdefault(g, {})[n] = deck.remaining[n]
    model = replace(deck, remaining=grouped(deck.remaining),
                    initial_at_shuffle=grouped(deck.initial_at_shuffle),
                    event_log=[(op, label(n), count) for op, n, count in deck.event_log])
    return model, groups


def _predict(state: GameState, out: str | None, ctx: ExchangeContext, analytic: bool) -> PredictionReport:
    direct, level, decks, weights = _rules(state, canonical(state, out or ""), ctx, analytic)
    if direct is not None or not weights:
        return _report(state, direct or {FAIL: 1.}, level)
    grouped = {k: _phase_groups(state, d, analytic) for k, d in decks.items() if d.remaining}
    laws = {k: (_top_model(d) if analytic else (_normalized(d.remaining), None))
            for k, (d, _) in grouped.items()}
    by_deck = {k: Counter() for k in grouped}
    result = Counter()
    for k, weight in weights.items():
        if k not in laws:
            result[FAIL] += weight
            continue
        top, second = laws[k]
        size = sum(decks[k].remaining.values())
        for group, p in top.items():
            representative = next(iter(grouped[k][1][group]))
            chance, reselect = _reroll(state, ctx, representative, size)
            mass = weight * p
            by_deck[k][group] += mass * (1 - chance)
            if not chance or not mass:
                continue
            for dest, w in (weights if reselect else {k: 1.}).items():
                redraw = mass * chance * w
                if dest != k:
                    _add(by_deck[dest], laws[dest][0], redraw)
                elif analytic:
                    by_deck[k][group] += redraw / size
                    if size > 1:
                        _add(by_deck[k], second(group), redraw * (1 - 1/size))
                else:
                    _add(by_deck[k], top, redraw)
    for k, groups in by_deck.items():
        for group, p in groups.items():
            _add(result, _normalized(grouped[k][1][group]), p)
    return _report(state, result, level)


def predict_uniform(state: GameState, out_card: str | None = None,
                    ctx: ExchangeContext = ExchangeContext()) -> PredictionReport:
    return _predict(state, out_card, ctx, False)


def predict_order_analytic(state: GameState, out_card: str | None = None,
                           ctx: ExchangeContext = ExchangeContext()) -> PredictionReport:
    return _predict(state, out_card, ctx, True)


def _list_sampler(deck: DeckState) -> Callable[[Random], list[str]]:
    # Direct rejection is an independent check of ordinary observed histories.
    # For rare observations of a depleted name, sample the compatible ghost
    # counts first to avoid conditioning by vanishingly unlikely rejections.
    depleted = {name for op, name, _ in deck.event_log if op == "front"}
    if any(op == "top" and name in depleted for op, name, _ in deck.event_log):
        prepared = _ghost_history(deck)
        if prepared is not None:
            names, posterior = prepared
            states = list(posterior)
            weights = list(posterior.values())
            base = [n for n, count in deck.remaining.items() for _ in range(count)]
            def sample(rng: Random) -> list[str]:
                h = rng.choices(states, weights=weights)[0]
                cards = base.copy()
                for name, count in zip(names, h):
                    cards.extend([name] * count)
                rng.shuffle(cards)
                for name, count in zip(names, h):
                    for _ in range(count):
                        cards.remove(name)
                return cards
            return sample
    return order.ListSampler(deck).sample


def predict_order_mc(state: GameState, out_card: str | None = None,
                     ctx: ExchangeContext = ExchangeContext(), *,
                     num_samples: int = 4000, seed: int = 42) -> PredictionReport:
    if num_samples < 1:
        raise ValueError("num_samples must be positive")
    direct, level, decks, weights = _rules(state, canonical(state, out_card or ""), ctx, True)
    rng = Random(seed)
    if direct is not None:
        draws = rng.choices(list(direct), weights=list(direct.values()), k=num_samples)
        return _report(state, _normalized(Counter(draws)), level)
    if not weights:
        return _report(state, {FAIL: 1.}, level)
    samplers = {k: _list_sampler(d) for k, d in decks.items()}
    def pick() -> Deck:
        if len(weights) == 1:
            return next(iter(weights))
        return "sect" if rng.random() < weights["sect"] else "side"
    result = Counter()
    for _ in range(num_samples):
        k = pick()
        deck = samplers[k](rng)
        if not deck:
            result[FAIL] += 1
            continue
        name = deck.pop(0)
        chance, reselect = _reroll(state, ctx, name, len(deck) + 1)
        if chance and rng.random() < chance:
            deck.insert(rng.randint(0, len(deck)), name)
            dest = pick() if reselect else k
            if dest != k:
                deck = samplers[dest](rng)
            name = deck.pop(0)
        result[name] += 1
    return _report(state, _normalized(result), level)


