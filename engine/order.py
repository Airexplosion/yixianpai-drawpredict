"""Order statistics and conditional list sampling for a single physical deck."""
from __future__ import annotations

from collections import Counter
from dataclasses import dataclass
from random import Random

from .models import DeckState, Event


@dataclass
class Marginal:
    """Binary projection: h invisible leading matches precede the remaining live matches."""
    live: int
    other: int
    ghosts: dict[int, float]

    def branch(self, match: bool) -> tuple[float, dict[int, float]]:
        result: Counter[int] = Counter()
        for h, weight in self.ghosts.items():
            for left in range(h, -1, -1):
                total = self.live + self.other + left
                if not total:
                    break
                if not match:
                    result[left] += weight * self.other / total
                elif left == 0:
                    result[0] += weight * self.live / total
                weight *= (self.live + left) / total
        p = sum(result.values())
        return p, {k: v / p for k, v in result.items() if v} if p else {}

    def observe(self, event: Event, name: str) -> None:
        kind, target, n = event
        hit = name == target
        if kind == "top":
            _, self.ghosts = self.branch(hit)
        elif kind == "front" and hit:
            self.ghosts = {h + n: w for h, w in self.ghosts.items()}
        elif kind == "insert" and hit:
            # Moment approximation for the mixture of new uniform and depleted copies.
            fraction = self.live / (self.live + n)
            self.ghosts = {h: w * fraction for h, w in self.ghosts.items()}
            self.ghosts[0] = self.ghosts.get(0, 0) + 1 - fraction
        delta = n if kind == "insert" else -n
        if hit:
            self.live += delta
        else:
            self.other += delta

    def top(self) -> float:
        return self.branch(True)[0]


def history(deck: DeckState) -> tuple[Counter[str], list[Event]]:
    """Known top draws, random-copy removals and uniform insertions preserve a uniform prefix law."""
    if not deck.event_log:
        return Counter(deck.remaining), []
    counts = Counter(deck.initial_at_shuffle)
    for i, (kind, name, n) in enumerate(deck.event_log):
        if kind == "front" and n < counts[name]:
            # Observed top draws condition the distribution one card at a time.
            tail = [(op, card, 1 if op == "top" else count)
                    for op, card, count in deck.event_log[i:]
                    for _ in range(count if op == "top" else 1)]
            return counts, tail
        counts[name] += n if kind == "insert" else -n
    return counts, []


def marginals(deck: DeckState) -> dict[str, Marginal]:
    start, events = history(deck)
    size = start.total()
    result = {}
    for name in {name for op, name, _ in events if op == "front" and deck.remaining.get(name)}:
        model = Marginal(start[name], size - start[name], {0: 1.0})
        for event in events:
            model.observe(event, name)
        result[name] = model
    return result


def top_distribution(counts: dict[str, int], models: dict[str, Marginal]) -> dict[str, float]:
    size = sum(counts.values())
    if not size:
        return {}
    probs = {k: model.top() for k, model in models.items() if counts.get(k)}
    ordinary = sum(v for k, v in counts.items() if k not in probs)
    if ordinary:
        scale = max(0., 1 - sum(probs.values())) / ordinary
        probs.update({k: v * scale for k, v in counts.items() if v and k not in models})
    total = sum(probs.values())
    return {k: v / total for k, v in probs.items()}


class ListSampler:
    """Rejection on the biased names only. Other labels are exchangeable given the log."""
    def __init__(self, deck: DeckState):
        counts, self.events = history(deck)
        self.tracked = {name for op, name, _ in self.events if op in ("front", "insert")}
        self.template = [k if k in self.tracked else "" for k in sorted(counts) for _ in range(counts[k])]
        self.labels = [k for k in sorted(deck.remaining) if k not in self.tracked
                       for _ in range(deck.remaining[k])]

    def sample(self, rng: Random) -> list[str]:
        if not self.events:
            cards = self.labels.copy()
            rng.shuffle(cards)
            return cards
        for _ in range(100_000):
            cards = self.template.copy()
            rng.shuffle(cards)
            for op, name, n in self.events:
                token = name if name in self.tracked else ""
                if op == "top":
                    if cards.pop(0) != token:
                        break
                elif op == "insert":
                    for _ in range(n):
                        cards.insert(rng.randint(0, len(cards)), token)
                elif op == "front":
                    for _ in range(n):
                        cards.remove(token)
                else:
                    for _ in range(n):
                        positions = [i for i, x in enumerate(cards) if x == token]
                        cards.pop(rng.choice(positions))
            else:
                labels = self.labels.copy()
                rng.shuffle(labels)
                return [token or labels.pop() for token in cards]
        raise ValueError("conditional history too rare for rejection sampling")
