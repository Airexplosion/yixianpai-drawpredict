"""Automatic-deal order and single-slot forecasts; commit each observed card before the next slot."""
from __future__ import annotations

from .models import CardProb, ExchangeContext, GameState, PredictionReport
from .predictor import predict_order_analytic
from .state import TICKETS


def deal_slots(round_num: int, *, over_limit: bool = False, tu_kui: bool = False) -> tuple[str, ...]:
    if round_num < 1:
        raise ValueError("round must be positive")
    if over_limit:
        return ("physique",) if tu_kui else ()
    if round_num == 1:
        return (("physique",) + ("sect",) * 4) if tu_kui else ("sect",) * 5
    slots = ["sect", "sect"]
    if round_num == 2:
        if tu_kui:
            slots.append("physique")
        slots.append("select_side_job")
    slots.append("side")
    if round_num >= 12:
        slots.append("any")
    if tu_kui and round_num >= 3:
        slots.append("physique")
    return tuple(slots)


def predict_slot(state: GameState, slot: str, *, physique_cards: frozenset[str] = frozenset()) -> PredictionReport:
    if slot == "physique":
        return predict_order_analytic(state, None, ExchangeContext(action="conditional", deck="sect", eligible=physique_cards))
    if slot not in ("sect", "side", "any"):
        raise ValueError("expected a draw slot")
    deck = "sect" if slot == "sect" else "side" if slot == "side" else None
    report = predict_order_analytic(state, None, ExchangeContext(action="draw", deck=deck))
    if slot != "side" or state.round_num < 3:
        return report
    rate = .01 if state.phase == 5 else .02
    return PredictionReport([CardProb(c.name, c.probability * (1 - rate), c.phase) for c in report.cards] +
                            [CardProb(name, rate / 3, state.phase) for name in TICKETS])
