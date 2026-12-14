"""Observed events. Callers record the physical source and any observed rejected draw."""
from __future__ import annotations

import json
from functools import cache
from pathlib import Path
from typing import Any, Iterator

from .models import CardDef, Deck, DeckState, ExchangeContext, GameState

DATA = json.loads((Path(__file__).resolve().parents[1] / "data/card_pool.json").read_text(encoding="utf8"))
FLAGS = DATA["special_flags"]
GUIDE_COUNTS = {"talisman": (2, 3, 3, 3, 3, 3), "spiritual-pet": (2, 2, 3, 3, 2, 3)}
FAIL = "走火入魔"
TICKETS = {"重宝现世": "talisman", "灵宠认主": "spiritual-pet", "秘术传承": "secret_art"}


def rows(group: Any) -> Iterator[dict[str, Any]]:
    if isinstance(group, list):
        yield from group
    else:
        for value in group.values():
            yield from rows(value)


@cache
def catalogue() -> dict[str, CardDef]:
    result = {}
    for section in ("sects", "side_jobs", "personal", "fortune", "other"):
        for row in rows(DATA[section]):
            card = CardDef(**(row | {"aliases": tuple(row.get("aliases", ())) }))
            for name in (card.name, *card.aliases):
                result[name] = card
    for category, sizes in GUIDE_COUNTS.items():
        for phase, size in enumerate(sizes, 1):
            known = sum(c.category == category and c.phase == phase for c in set(result.values()))
            for i in range(known, size):
                name = f"图鉴缺名/{category}/{phase}/{i + 1}"
                result[name] = CardDef(name, phase, category, "fortune")
    return result


def canonical(state: GameState, name: str) -> str:
    name = name.replace("·", "•")
    return state.cards[name].name if name in state.cards else name


def owner(state: GameState, name: str) -> Deck:
    card = state.cards.get(name)
    return "side" if card and card.kind == "side-jobs" else "sect"


def add_card(state: GameState, name: str, count: int = 1, deck_hint: Deck | None = None) -> None:
    name = canonical(state, name)
    if count < 1:
        raise ValueError("count must be positive")
    if name not in state.cards:
        raise ValueError(f"register a CardDef for {name} before adding it")
    deck = state.deck(deck_hint or owner(state, name))
    state.ever_in_pool.add(name)
    if state.cards[name].phase > state.phase:
        deck.locked[name] = deck.locked.get(name, 0) + count
    else:
        deck.remaining[name] = deck.remaining.get(name, 0) + count
        deck.cumulative_added += count
        deck.event_log.append(("insert", name, count))


def add_category(state: GameState, category: str | None, low: int, high: int) -> None:
    for c in sorted(set(state.cards.values()), key=lambda c: c.name):
        if c.category == category and c.in_initial_deck and low <= c.phase <= high:
            add_card(state, c.name, c.initial_copies)


def init_game(sect: str, side_job: str | None, phase: int = 1, *, lin_xiaoyue: bool = False) -> GameState:
    if sect not in DATA["sects"] or (side_job is not None and side_job not in DATA["side_jobs"]):
        raise ValueError("unknown sect or side job")
    if not 1 <= phase <= 5:
        raise ValueError("invalid phase")
    state = GameState(sect, side_job, catalogue().copy(), phase=phase,
                      curiosity_remaining=9 if lin_xiaoyue else 0)
    for category, deck in ((sect, state.sect_deck), (side_job, state.side_deck)):
        deck.unlocked_phase = phase
        add_category(state, category, 1, phase)
        deck.shuffle()
    return state


def breakthrough(state: GameState, to_phase: int) -> None:
    if not state.phase < to_phase <= 5:
        raise ValueError("invalid breakthrough")
    low = state.phase + 1
    state.phase = to_phase
    for key, category in (("sect", state.sect), ("side", state.side_job)):
        deck = state.deck(key)
        deck.unlocked_phase = to_phase
        for name, count in list(deck.locked.items()):
            if state.cards[name].phase <= to_phase:
                del deck.locked[name]
                add_card(state, name, count, key)
        add_category(state, category, low, to_phase)
        deck.shuffle()


def take(deck: DeckState, name: str, count: int, method: str) -> None:
    if not count:
        return
    if not 0 < count <= deck.remaining.get(name, 0):
        raise ValueError(f"insufficient copies of {name}")
    deck.remaining[name] -= count
    deck.event_log.append((method, name, count))
    if method == "front":
        removed = deck.front_removed_since_shuffle
        removed[name] = removed.get(name, 0) + count
    elif method == "top":
        deck.drawn_from_top_since_shuffle += count


def record_draw(state: GameState, card_name: str, deck_hint: Deck | None = None, *, random_copy: bool = False) -> None:
    name = canonical(state, card_name)
    if name != FAIL:
        take(state.deck(deck_hint or owner(state, name)), name, 1, "random" if random_copy else "top")
        state.had_catnip |= name == "猫薄荷"


def remove_out(state: GameState, name: str) -> None:
    if name in FLAGS["no_pool_remove"]:
        return
    key = owner(state, name)
    deck = state.deck(key)
    take(deck, name, min(3 if key == "sect" else 2, deck.remaining.get(name, 0)), "front")


def apply_seal(state: GameState, card_name: str) -> None:
    name = canonical(state, card_name)
    for deck in (state.sect_deck, state.side_deck):
        take(deck, name, deck.remaining.get(name, 0), "front")
        deck.locked.pop(name, None)


def apply_sever_phase(state: GameState, phase: int) -> None:
    for name in state.ever_in_pool:
        if state.cards[name].phase == phase:
            apply_seal(state, name)


def switch_side_job(state: GameState, new_side_job: str) -> None:
    if new_side_job not in DATA["side_jobs"] or state.side_job == new_side_job:
        raise ValueError("invalid new side job")
    deck = state.side_deck
    first = state.side_job is None
    for name in set(deck.remaining) | set(deck.locked):
        c = state.cards[name]
        if not first and (c.category == state.side_job or c.phase <= state.phase - 2):
            take(deck, name, deck.remaining.get(name, 0), "front")
            deck.locked.pop(name, None)
    state.side_job = new_side_job
    add_category(state, new_side_job, 1 if first else max(1, state.phase - 1), state.phase)
    if first:
        deck.shuffle()


def settlement(s: GameState, out: str, ctx: ExchangeContext) -> tuple[int, str, bool]:
    free = ctx.free or (ctx.cloud_mist and s.is_first_exchange_this_round)
    payment = ("free" if free else "chance" if s.exchange_chances else "luck" if s.luck
               else "body" if ctx.body_payment and s.physique >= 5 else "unpaid")
    refund = FLAGS["refund_chances"].get(out, {})
    chances = s.exchange_chances - int(payment == "chance") + refund.get("before", 0)
    curious = chances == 0 and payment not in ("luck", "unpaid") and s.curiosity_remaining > 0
    after = refund.get("after", 0)
    if ctx.level == 2:
        after = refund.get("level_2", after)
    if ctx.resonance:
        after = refund.get("resonance", after)
    return chances + curious + after, payment, curious


def record_exchange(state: GameState, out_card: str, in_card: str | None = None,
                    ctx: ExchangeContext = ExchangeContext(), *, deck_hint: Deck | None = None,
                    rejected: tuple[Deck, str] | None = None) -> None:
    """Commit a successful exchange. An omitted incoming card records removal/payment only."""
    from .predictor import generated, priorities

    out = canonical(state, out_card)
    chances, payment, curious = settlement(state, out, ctx)
    if ctx.action != "exchange" or payment == "unpaid":
        raise ValueError("exchange cannot be paid or action is not exchange")
    direct = generated(state, out, ctx, curious)
    preferred, phase = priorities(state, ctx, payment)
    name = canonical(state, in_card) if in_card else None
    if direct is not None and name and name not in direct:
        raise ValueError("impossible generated reward")
    # Validate before mutating either deck.
    for key in ("sect", "side"):
        deck = state.deck(key)
        observations = []
        if rejected and rejected[0] == key:
            observations.append(canonical(state, rejected[1]))
        if name and name != FAIL and direct is None and (deck_hint or owner(state, name)) == key:
            observations.append(name)
        for observed in observations:
            n = deck.remaining.get(observed, 0)
            if observed == out and owner(state, out) == key and out not in FLAGS["no_pool_remove"]:
                n -= min(n, 3 if key == "sect" else 2)
            if n <= 0:
                raise ValueError("observed card unavailable")
    if rejected and (direct is not None or preferred or phase):
        raise ValueError("only ordinary exchanges reroll")
    remove_out(state, out)
    if rejected:
        key, first = rejected
        first = canonical(state, first)
        deck = state.deck(key)
        take(deck, first, 1, "top")
        deck.remaining[first] += 1
        deck.event_log.append(("insert", first, 1))
        deck.rerolled_back_counts[first] = deck.rerolled_back_counts.get(first, 0) + 1
    if direct is None:
        if name:
            record_draw(state, name, deck_hint, random_copy=bool(preferred or phase))
        for key in state.priority_counts:
            state.priority_counts[key] = max(0, state.priority_counts[key] - 1)
    state.had_catnip |= name == "猫薄荷"
    state.exchange_chances = chances
    state.luck -= int(payment == "luck")
    state.physique -= 5 * int(payment == "body")
    state.curiosity_remaining -= int(curious)
    state.is_first_exchange_this_round = False

