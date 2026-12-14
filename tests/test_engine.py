"""Regression examples from the v23 guide. All probabilities are fractions."""
import inspect
import unittest
from collections import Counter
from itertools import permutations
from dataclasses import replace
from math import comb, sqrt

from engine import (
    CardDef, ExchangeContext, GameState, add_card, apply_seal, apply_sever_phase,
    breakthrough, init_game, predict_order_analytic as predict, predict_order_mc,
    rank_hand_exchanges, record_draw, record_exchange, switch_side_job,
)
from engine.dealing import deal_slots, predict_slot
from engine.predictor import curiosity_phases, predict_uniform
from engine.state import FAIL, TICKETS, canonical, take


def fixture(sect, side, phase=5):
    state = GameState("cloud-spirit", "musician", {}, phase=phase)
    for key, entries, kind in (("sect", sect, "sect"), ("side", side, "side-jobs")):
        deck = state.deck(key)
        for name, p, n in entries:
            state.cards[name] = CardDef(name, p, key, kind)
            deck.remaining[name] = n
        deck.cumulative_added = sum(deck.remaining.values())
        deck.shuffle()
    return state


def thinned():
    s = fixture([("A", 5, 30)], [("B", 1, 1)])
    s.sect_deck.cumulative_added, s.side_deck.cumulative_added = 96, 24
    return s


class DrawRules(unittest.TestCase):
    def test_cumulative_selection(self):
        s = thinned()
        s.is_first_exchange_this_round = False
        for ctx in (ExchangeContext(action="draw"), ExchangeContext()):
            self.assertAlmostEqual(predict(s, None, ctx).probabilities["B"], .2)

    def test_ji_chu_wan_quan(self):
        ctx = ExchangeContext(ji_chu_wan_quan=True)
        self.assertAlmostEqual(predict(thinned(), "练笔", ctx).probabilities["B"], 1/31)

    def test_fruit(self):
        s = thinned()
        for _ in range(2):
            self.assertEqual(predict(s, None, ExchangeContext(action="fruit")).probabilities,
                             {"A": .8, FAIL: .2})
            apply_seal(s, "B")

    def test_reroll_rates(self):
        for p in range(2, 6):
            for low in {1, p-1}:
                s = fixture([("old", low, 128), ("new", p, 128)], [], p)
                for action, first, rate in (
                    ("draw", True, 256/(512 << (p-2))),
                    ("exchange", False, 256/(512 if p == 2 else 1024)),
                    ("exchange", True, 1 if low <= 2 else .25),
                ):
                    with self.subTest(p=p, low=low, action=action, first=first):
                        s.is_first_exchange_this_round = first
                        report = predict(s, None, ExchangeContext(action=action))
                        self.assertAlmostEqual(report.probabilities["new"], .5 + .25*rate)

    def test_conditional_seven_to_one(self):
        s = fixture([("X", 1, 7), ("Y", 1, 1), ("Z", 1, 5)], [])
        ctx = ExchangeContext(action="conditional", deck="sect", eligible=frozenset("XY"))
        self.assertEqual(predict(s, None, ctx).probabilities, {"X": .875, "Y": .125})

    def test_deal_schedule(self):
        for r in range(1, 14):
            slots = (("sect",)*5 if r == 1 else ("sect", "sect") +
                     (("select_side_job",) if r == 2 else ()) + ("side",) +
                     (("any",) if r >= 12 else ()))
            tu = (("physique",) + ("sect",)*4 if r == 1 else
                  slots[:2] + ("physique",) + slots[2:] if r == 2 else slots + ("physique",))
            self.assertEqual(deal_slots(r), slots)
            self.assertEqual(deal_slots(r, tu_kui=True), tu)
            self.assertEqual(deal_slots(r, over_limit=True), ())
            self.assertEqual(deal_slots(r, over_limit=True, tu_kui=True), ("physique",))

    def test_automatic_tickets(self):
        for p in range(1, 6):
            s = init_game("cloud-spirit", None, p)
            for r in (2, 3, 12):
                s.round_num = r
                dist = predict_slot(s, "side").probabilities
                for ticket in TICKETS:
                    self.assertAlmostEqual(dist.get(ticket, 0),
                                           (0 if r == 2 else .01 if p == 5 else .02)/3)

    def test_mc_sampling_contract(self):
        params = inspect.signature(predict_order_mc).parameters
        for key, default in (("num_samples",4000), ("seed",42)):
            self.assertEqual(params[key].default, default)
            self.assertEqual(params[key].kind, inspect.Parameter.KEYWORD_ONLY)

    def test_two_removals_and_observed_top_by_enumeration(self):
        for observed in (False,True):
            s = fixture([("A",2,3),("B",3,2),("C",3,1)], [], 3)
            take(s.sect_deck,"A",1,"front")
            take(s.sect_deck,"B",1,"front")
            if observed:
                record_draw(s,"B")
            counts = Counter()
            for seq in set(permutations("AAABBC")):
                deck = list(seq)
                deck.remove("A")
                deck.remove("B")
                if observed and deck.pop(0) != "B":
                    continue
                first = deck.pop(0)
                for i in range(len(deck)+1):
                    reward = (deck[:i]+[first]+deck[i:])[0] if first == "A" else first
                    counts[reward] += 1
            exact = predict(s).probabilities
            sample = predict_order_mc(s,num_samples=10000).probabilities
            for name, count in counts.items():
                self.assertAlmostEqual(exact[name], count/counts.total())
                self.assertAlmostEqual(sample[name], exact[name], delta=.02)

    def test_uniform_order_and_guaranteed_reselection(self):
        s = thinned()
        for predictor in (predict_uniform, predict):
            self.assertAlmostEqual(predictor(s).probabilities["B"], .2**2)
        s = fixture([("A",1,7),("B",1,5)], [], 1)
        self.assertAlmostEqual(predict_uniform(s,"A").probabilities["A"], 4/9)
        self.assertAlmostEqual(predict(s,"A").probabilities["A"], comb(7,4)/comb(12,4))

    def test_front_removal(self):
        for n, m in ((8, 3), (9, 6), (18, 10), (12, 12)):
            s = fixture([("X", 1, m), ("Y", 1, n-m)], [], 1)
            exact = comb(m, 4)/comb(n, 4)
            self.assertAlmostEqual(predict(s, "X").probabilities.get("X", 0), exact)
            mc = predict_order_mc(s, "X", num_samples=25000, seed=712).probabilities.get("X", 0)
            self.assertLessEqual(abs(mc-exact), 5*sqrt(exact*(1-exact)/25000))

    def test_rank_hand(self):
        for side, k in ((False, 3), (True, 2)):
            entries = [("target", 1, 7), ("junk", 1, 7)]
            s = fixture([] if side else entries, entries if side else [], 1)
            advice = rank_hand_exchanges(s, ["target", "junk", "junk"], ["target"])
            self.assertEqual([a.out_card for a in advice], ["junk", "target"])
            p = comb(7, k+1)/comb(14, k+1)
            self.assertAlmostEqual(advice[0].target_probability, 1-p)
            self.assertAlmostEqual(advice[1].target_probability, p)
            self.assertEqual(s.deck("side" if side else "sect").remaining, dict(target=7, junk=7))


class Curiosity(unittest.TestCase):
    def test_all_conditional_percentages(self):
        tables = {
            "talisman": [(100,), (73.88,26.12), (58.05,30.78,11.17),
                         (51.44,27.28,14.85,6.43), (47.71,25.30,13.77,8.95,4.27),
                         (45.28,24.01,13.07,8.49,6.07,3.08)],
            "spiritual-pet": [(100,), (80.93,19.07), (64.68,22.87,12.45),
                              (56.59,20.01,16.33,7.07), (52.93,18.71,15.28,9.92,3.16),
                              (50.32,17.79,14.53,9.44,4.50,3.42)],
        }
        for category, rows in tables.items():
            for maximum, expected in enumerate(rows, 1):
                s = init_game("cloud-spirit", None, min(maximum,5), lin_xiaoyue=True)
                out = next(c.name for c in s.cards.values() if c.category == category and c.phase == maximum)
                report = predict_uniform(s,out)
                for phase in range(1,7):
                    mass = sum(c.probability for c in report.cards if c.phase == phase
                               and s.cards[c.name].category == category)
                    want = expected[phase-1] if phase <= maximum else 0
                    self.assertAlmostEqual(100*mass/.05, want, delta=.015)
                actual = curiosity_phases(category, maximum)
                for got, want in zip(actual, expected, strict=True):
                    self.assertAlmostEqual(100*got, want, delta=.015)

    def test_category_cap_and_surprises(self):
        s = init_game("cloud-spirit", None, 2, lin_xiaoyue=True)
        out = next(n for n,c in s.cards.items() if c.category == "talisman" and c.phase == 3)
        dist = predict(s, out)
        self.assertNotIn(out, dist.probabilities)
        for cat, expected in (("talisman", .05*.1117), ("spiritual-pet", 0)):
            cards = [c for c in dist.cards if (s.cards[c.name].category if c.name in s.cards
                                               else c.name.split("/")[1]) == cat]
            self.assertAlmostEqual(sum(c.probability for c in cards), .05)
            self.assertAlmostEqual(sum(c.probability for c in cards if c.phase == 3), expected, delta=.00001)
        excluded = predict(s,"小鱼干").probabilities
        for n in ("小鱼干","猫薄荷","逗猫棒","云剑•飞砂","青铜猫"):
            self.assertAlmostEqual(dist.probabilities[n], .18)
            self.assertAlmostEqual(excluded.get(n, 0), 0 if n=="小鱼干" else .225)

    def test_last_catnip(self):
        s = init_game("cloud-spirit", None, lin_xiaoyue=True)
        self.assertEqual(s.curiosity_remaining, 9)
        s.curiosity_remaining = 1
        self.assertEqual(predict(s,"轻剑").probabilities, {"猫薄荷": 1})
        record_exchange(s,"轻剑","猫薄荷")
        self.assertEqual((s.curiosity_remaining,s.had_catnip,s.sect_deck.remaining["轻剑"]), (0,True,5))
        s.curiosity_remaining = 1
        self.assertAlmostEqual(predict(s,"轻剑").probabilities["猫薄荷"], .18)

    def test_refunds(self):
        for name, ctx, chances, left in (
            ("练笔", ExchangeContext(), 2, 9), ("触类旁通", ExchangeContext(), 1, 9),
            ("融汇宝珠", ExchangeContext(), 4, 8), ("融汇宝珠", ExchangeContext(level=2), 7, 8),
            ("玄冥之水", ExchangeContext(), 4, 8), ("算无遗策", ExchangeContext(), 8, 8),
            ("算无遗策", ExchangeContext(resonance=True), 22, 8),
        ):
            s = init_game("cloud-spirit", "painter", 3, lin_xiaoyue=True)
            record_exchange(s, name, ctx=ctx)
            self.assertEqual((s.exchange_chances,s.curiosity_remaining), (chances,left))
            self.assertFalse(s.is_first_exchange_this_round)

    def test_payment(self):
        for chances, ctx, luck, body, left in (
            (0, ExchangeContext(free=True), 0, 0, 8), (1, ExchangeContext(free=True), 0, 0, 9),
            (0, ExchangeContext(), 1, 0, 9), (0, ExchangeContext(body_payment=True), 0, 5, 8),
        ):
            s = init_game("cloud-spirit", None, lin_xiaoyue=True)
            s.exchange_chances, s.luck, s.physique = chances, luck, body
            record_exchange(s, "轻剑", ctx=ctx)
            self.assertEqual((s.curiosity_remaining,s.physique,s.luck), (left,0,0))


class SpecialCards(unittest.TestCase):
    def test_initial_copies(self):
        s = init_game("cloud-spirit","elixirist",5)
        for d in (s.sect_deck, s.side_deck):
            for n, count in d.remaining.items():
                expected = 3 if n in ("洗髓丹","锻体玄丹","悟道丹") else 6 if s.cards[n].phase==5 else 8
                self.assertEqual(count, expected, n)

    def test_painter_generated(self):
        s = init_game("cloud-spirit", "painter", 3)
        name = "云剑•汇灵"
        for _ in range(5):
            record_draw(s,name)
        record_exchange(s,name)
        self.assertEqual(s.sect_deck.remaining[name], 0)
        s.exchange_chances = 4
        s.priority_counts = {"phase": 3}
        s.cards["三峰剑"] = replace(s.cards["三峰剑"], has_level_two=False)
        for out, level, eligible in (
            ("以画入道",1,{n for n in s.ever_in_pool if s.cards[n].category==s.sect and s.cards[n].phase==3}),
            ("触类旁通",1,{c.name for c in s.cards.values() if c.kind=="side-jobs" and c.category!="painter" and 2<=c.phase<=3}),
            ("妙笔生花",2,{n for n in s.ever_in_pool if s.cards[n].phase==3 and s.cards[n].has_level_two}),
        ):
            report = predict(s,out)
            self.assertEqual(set(report.probabilities), eligible)
            for c in report.cards:
                self.assertEqual(c.level,level)
                self.assertAlmostEqual(c.probability,1/len(eligible))
        record_exchange(s,"妙笔生花",name)
        self.assertEqual((s.exchange_chances,s.priority_counts["phase"]), (3,3))
        record_exchange(s,"练笔")
        self.assertEqual((s.exchange_chances,s.priority_counts["phase"]), (4,2))
        early = init_game("cloud-spirit","painter",2)
        self.assertEqual(predict(early,"妙笔生花"), predict(early,"练笔"))

    def test_element_jade(self):
        s = init_game("five-element", None)
        s.cards["五行璞玉"] = CardDef("五行璞玉",1,"personal","personal")
        add_card(s,"五行璞玉",7)
        apply_seal(s,"金灵•针")
        ctx = ExchangeContext(first_element="金")
        dist = predict(s,"五行璞玉",ctx).probabilities
        self.assertTrue(all(n.startswith("金灵") and s.cards[n].phase==1 for n in dist))
        self.assertIn("金灵•针", dist)
        record_exchange(s,"五行璞玉","金灵•针",ctx)
        self.assertEqual((s.sect_deck.remaining["五行璞玉"], s.sect_deck.remaining["金灵•针"]), (4,0))

    def test_tickets(self):
        s = init_game("cloud-spirit","painter",5)
        for name in TICKETS:
            for p in (2,5):
                report = predict(s,name,ExchangeContext(ticket_phase=p))
                for phase, weight in ((p,.9),(p+1,.1)):
                    self.assertAlmostEqual(report.phase_probability(phase),weight)
                    cards = [c for c in report.cards if c.phase==phase]
                    for c in cards:
                        self.assertEqual(c.level,1)
                        self.assertAlmostEqual(c.probability,weight/len(cards))
                        if c.name in s.cards:
                            self.assertEqual(s.cards[c.name].category, s.sect if name=="秘术传承" else TICKETS[name])

    def test_side_switch(self):
        s = init_game("cloud-spirit","elixirist",5)
        other = {c.phase:c.name for c in s.cards.values() if c.category=="musician" and c.in_initial_deck}
        for p in (3,4):
            add_card(s,other[p])
        before = s.side_deck.cumulative_added
        switch_side_job(s,"painter")
        new = {c.name:c.initial_copies for c in s.cards.values() if c.category=="painter"
               and c.phase in (4,5) and c.in_initial_deck}
        self.assertEqual({n:v for n,v in s.side_deck.remaining.items() if v},new | {other[4]:1})
        self.assertEqual(s.side_deck.cumulative_added,before+sum(new.values()))

    def test_seal_and_sever(self):
        for phase in (1,2):
            s = init_game("cloud-spirit","painter",3)
            before = [(d.remaining.copy(),d.cumulative_added) for d in (s.sect_deck,s.side_deck)]
            apply_seal(s,"云剑•汇灵")
            apply_sever_phase(s,phase)
            for key,(counts,weight) in zip(("sect","side"),before):
                d = s.deck(key)
                self.assertEqual(d.cumulative_added,weight)
                for n,count in counts.items():
                    self.assertEqual(d.remaining[n],0 if n=="云剑•汇灵" or s.cards[n].phase==phase else count)

    def test_conversion_and_mutation(self):
        s = init_game("cloud-spirit","fortune-teller")
        a = canonical(s,"天谕·攻")
        self.assertEqual(a,canonical(s,"天谕·守"))
        self.assertEqual(s.side_deck.remaining[a],8)
        record_draw(s,"天谕·攻")
        self.assertEqual(s.side_deck.remaining[canonical(s,"天谕·守")],7)
        s = init_game("cloud-spirit","plant-master")
        self.assertEqual(s.cards["硬枝竹"].mutated_from,"剑枝竹")
        self.assertEqual(s.side_deck.remaining["剑枝竹"],8)
        self.assertNotIn("硬枝竹",s.side_deck.remaining)
        add_card(s,"硬枝竹")
        self.assertEqual(s.side_deck.remaining["剑枝竹"],8)

    def test_breakthrough(self):
        s = init_game("cloud-spirit",None)
        record_exchange(s,"轻剑")
        initial = s.sect_deck.cumulative_added
        add_card(s,"云剑•汇灵",2)
        self.assertEqual(s.sect_deck.cumulative_added,initial)
        breakthrough(s,3)
        self.assertEqual(s.sect_deck.remaining["云剑•汇灵"],10)
        self.assertEqual(s.sect_deck.remaining["轻剑"],5)
        self.assertEqual(s.sect_deck.event_log,[])

class RuleBoundaries(unittest.TestCase):
    def test_first_exchange_reselects_at_cumulative_weights(self):
        s = fixture([("current", 5, 30)], [("low", 2, 1)], 5)
        s.sect_deck.cumulative_added, s.side_deck.cumulative_added = 96, 24
        self.assertAlmostEqual(predict(s, "练笔").probabilities["low"], .2*.2)
        record_exchange(s, "练笔")
        self.assertAlmostEqual(predict(s, "练笔").probabilities["low"], .2)
        s.new_round(2)
        self.assertAlmostEqual(predict(s, "练笔").probabilities["low"], .04)

    def test_reroll_cap(self):
        s = fixture([("old", 1, 750), ("new", 2, 750)], [], 2)
        s.is_first_exchange_this_round = False
        for action in ("draw", "exchange"):
            self.assertAlmostEqual(predict(s, None, ExchangeContext(action=action)).probabilities["new"], .75)

    def test_empty_decks(self):
        s = fixture([], [("B", 1, 1)], 1)
        s.sect_deck.cumulative_added = 96
        for ctx in (ExchangeContext(action="draw"), ExchangeContext()):
            self.assertEqual(predict(s, None, ctx).probabilities, {"B": 1})
        self.assertEqual(predict_slot(s,"sect").probabilities, {FAIL: 1})
        for s in (fixture([], [], 1), s):
            apply_seal(s, "B")
            self.assertEqual(predict(s, "练笔").probabilities, {FAIL: 1})

    def test_last_paid_exchange_priority(self):
        s = fixture([("high", 5, 1), ("low", 1, 9)], [])
        ctx = ExchangeContext(tian_yan=True)
        s.is_first_exchange_this_round = False
        for chances in (5, 2, 1):
            s.exchange_chances = chances
            hit = predict(s, "练笔", ctx).probabilities["high"]
            self.assertAlmostEqual(hit, 1 if chances == 1 else .1 + .9*10/1024*.1)
        self.assertLess(predict(s, "练笔", replace(ctx,free=True)).probabilities["high"], 1)

    def test_limited_priorities(self):
        for key, limit in (("side",6), ("phase",3), ("sect",12), ("side",5),
                           ("phase",2), ("breakthrough",2)):
            s = init_game("cloud-spirit","painter",3)
            s.priority_counts = {key:limit}
            s.exchange_chances = 4
            record_exchange(s,"妙笔生花")
            self.assertEqual(s.priority_counts[key],limit)
            record_exchange(s,"练笔")
            self.assertEqual(s.priority_counts[key],limit-1)
            s.new_round(2)
            self.assertEqual(s.priority_counts.get(key,0),limit-1 if key=="breakthrough" else 0)

    def test_painter_and_orb_exemptions(self):
        for name in ("练笔", "以画入道", "触类旁通", "妙笔生花", "融汇宝珠"):
            s = init_game("cloud-spirit","painter",5)
            if name not in s.cards:
                s.cards[name] = CardDef(name,1,"personal","personal")
            add_card(s,name,7)
            before = [d.remaining.copy() for d in (s.sect_deck,s.side_deck)]
            record_exchange(s,name,ctx=ExchangeContext(level=2))
            self.assertEqual(before,[s.sect_deck.remaining,s.side_deck.remaining])

    def test_ticket_commit_and_curiosity_override(self):
        for curious in (0,1):
            s = init_game("cloud-spirit","musician",5)
            s.curiosity_remaining = curious
            before = [d.remaining.copy() for d in (s.sect_deck,s.side_deck)]
            ctx = ExchangeContext(ticket_phase=2)
            report = predict(s,"重宝现世",ctx)
            if curious:
                self.assertEqual(report.probabilities, {"猫薄荷":1})
            record_exchange(s,"重宝现世",report.cards[0].name,ctx)
            self.assertEqual(before,[s.sect_deck.remaining,s.side_deck.remaining])

    def test_switch_then_breakthrough(self):
        s = init_game("cloud-spirit","elixirist",3)
        switch_side_job(s,"musician")
        previous = s.side_deck.cumulative_added
        breakthrough(s,4)
        new = {c.name:c.initial_copies for c in s.cards.values()
               if c.category=="musician" and c.phase==4 and c.in_initial_deck}
        self.assertEqual(s.side_deck.cumulative_added,previous+sum(new.values()))
        self.assertTrue(all(s.cards[n].category=="musician" for n,v in s.side_deck.remaining.items() if v))
