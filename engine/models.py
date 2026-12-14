"""Value types for observed (rather than omniscient) game state."""
from __future__ import annotations

from dataclasses import dataclass, field
from typing import Literal

Deck = Literal["sect", "side"]
Event = tuple[str, str, int]


@dataclass(frozen=True)
class CardDef:
    name: str
    phase: int
    category: str
    kind: str
    initial_copies: int = 0
    in_initial_deck: bool = False
    aliases: tuple[str, ...] = ()
    mutated_from: str | None = None
    has_level_two: bool = True
    element: str | None = None


@dataclass
class DeckState:
    cumulative_added: int = 0
    remaining: dict[str, int] = field(default_factory=dict)
    unlocked_phase: int = 1
    initial_at_shuffle: dict[str, int] = field(default_factory=dict)
    front_removed_since_shuffle: dict[str, int] = field(default_factory=dict)
    drawn_from_top_since_shuffle: int = 0
    rerolled_back_counts: dict[str, int] = field(default_factory=dict)
    event_log: list[Event] = field(default_factory=list)
    locked: dict[str, int] = field(default_factory=dict)

    def shuffle(self) -> None:
        self.initial_at_shuffle = self.remaining.copy()
        self.front_removed_since_shuffle.clear()
        self.rerolled_back_counts.clear()
        self.drawn_from_top_since_shuffle = 0
        self.event_log.clear()


@dataclass
class GameState:
    sect: str
    side_job: str | None
    cards: dict[str, CardDef]
    sect_deck: DeckState = field(default_factory=DeckState)
    side_deck: DeckState = field(default_factory=DeckState)
    phase: int = 1
    round_num: int = 1
    is_first_exchange_this_round: bool = True
    ever_in_pool: set[str] = field(default_factory=set)
    curiosity_remaining: int = 0
    had_catnip: bool = False
    exchange_chances: int = 1
    luck: int = 0
    physique: int = 0
    priority_counts: dict[str, int] = field(default_factory=dict)

    def deck(self, key: Deck) -> DeckState:
        return self.sect_deck if key == "sect" else self.side_deck

    def new_round(self, number: int) -> None:
        if number <= self.round_num:
            raise ValueError("round must advance")
        self.round_num = number
        self.is_first_exchange_this_round = True
        self.priority_counts = {k: v for k, v in self.priority_counts.items() if k == "breakthrough"}


@dataclass(frozen=True)
class ExchangeContext:
    action: Literal["exchange", "draw", "fruit", "conditional"] = "exchange"
    deck: Deck | None = None
    priority_deck: Deck | None = None
    priority_phase: bool = False
    ji_chu_wan_quan: bool = False
    tian_yan: bool = False
    eligible: frozenset[str] = frozenset()
    level: int = 1
    ticket_phase: int | None = None
    first_element: str | None = None
    resonance: bool = False
    free: bool = False
    cloud_mist: bool = False
    body_payment: bool = False


@dataclass(frozen=True)
class CardProb:
    name: str
    probability: float
    phase: int
    level: int = 1


@dataclass
class PredictionReport:
    cards: list[CardProb]

    @property
    def probabilities(self) -> dict[str, float]:
        return {c.name: c.probability for c in self.cards}

    def phase_probability(self, phase: int) -> float:
        return sum(c.probability for c in self.cards if c.phase == phase)


@dataclass(frozen=True)
class HandAdvice:
    out_card: str
    target_probability: float
    current_phase_probability: float
