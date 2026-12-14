"""Rank distinct hand exchanges without committing any observation."""
from .models import ExchangeContext, GameState, HandAdvice
from .predictor import predict_order_analytic, predict_order_mc, predict_uniform
from .state import canonical


def rank_hand_exchanges(state: GameState, hand_cards: list[str], target_cards: set[str] | list[str],
                        ctx: ExchangeContext = ExchangeContext(), *, mode: str = "order_analytic"
                        ) -> list[HandAdvice]:
    modes = {"uniform": predict_uniform, "order_analytic": predict_order_analytic,
             "order_mc": predict_order_mc}
    if mode not in modes or ctx.action != "exchange":
        raise ValueError("expected an exchange context and a supported prediction mode")
    targets = {canonical(state, n) for n in target_cards}
    result = []
    for name in dict.fromkeys(canonical(state, n) for n in hand_cards):
        report = modes[mode](state, name, ctx)
        hit = sum(c.probability for c in report.cards if c.name in targets)
        result.append(HandAdvice(name, hit, report.phase_probability(state.phase)))
    return sorted(result, key=lambda a: (-a.target_probability, -a.current_phase_probability))
