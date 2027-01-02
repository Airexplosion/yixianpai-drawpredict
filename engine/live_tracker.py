"""Off-thread Python live deck-order tracker and hand-exchange recommender.

Consumes lightweight `data/live_raw.json` emitted by the ultra-thin C# mod,
tracks front-removals across snapshots using the exact Ghost-Prefix Marginal model,
and writes the single recommended hand card baseId to `data/live_reco.txt`.
Runs completely outside Unity's main thread (0 ms game-frame overhead).
"""
from __future__ import annotations

from dataclasses import dataclass
from typing import Any


def _branch(ghosts: list[float], live: int, other: int, match: bool) -> tuple[float, list[float]]:
    prob = 0.0
    post = [0.0] * len(ghosts)
    for h, w in enumerate(ghosts):
        weight = w
        for left in range(h, -1, -1):
            if weight <= 0.0:
                break
            total = live + other + left
            if total == 0:
                break
            if match:
                mass = (weight * live / total) if left == 0 else 0.0
            else:
                mass = weight * other / total
            prob += mass
            post[left] += mass
            weight *= (live + left) / total
    if prob > 0.0:
        inv = 1.0 / prob
        post = [x * inv for x in post]
    return prob, post


class LiveDeckTracker:
    def __init__(self) -> None:
        self.cumulative_added: int = 0
        self.remaining: dict[int, int] = {}
        self.front_removed: dict[int, int] = {}
        self._ghosts: dict[int, list[float]] = {}
        self.size: int = 0
        self._initialized: bool = False

    def _insert(self, cid: int, n: int) -> None:
        live = self.remaining.get(cid, 0)
        prior = self._ghosts.get(cid)
        if prior is not None:
            frac = live / (live + n)
            nxt = [x * frac for x in prior]
            nxt[0] += 1.0 - frac
            self._ghosts[cid] = nxt
        self.remaining[cid] = live + n
        self.size += n

    def _remove(self, cid: int, n: int) -> None:
        left = self.remaining.get(cid, 0) - n
        if left > 0:
            self.remaining[cid] = left
        else:
            self.remaining.pop(cid, None)
            self._ghosts.pop(cid, None)
        self.size -= n

    def _remove_front(self, cid: int, n: int) -> None:
        cur = self.remaining.get(cid, 0)
        if n < cur:
            prior = self._ghosts.get(cid, [1.0])
            self._ghosts[cid] = ([0.0] * n) + prior
        self._remove(cid, n)

    def _draw_top(self, cid: int) -> None:
        for gid in list(self._ghosts.keys()):
            live = self.remaining.get(gid, 0)
            prior = self._ghosts[gid]
            _, nxt = _branch(prior, live, self.size - live, gid == cid)
            self._ghosts[gid] = nxt
        self._remove(cid, 1)

    def sync(self, live_counts: dict[int, int], is_breakthrough: bool, exchange_occurred: bool,
             initial_mass: int = 0, *, mid_round=False, side=False) -> bool:
        for cid, cnt in live_counts.items():
            if cnt < 0:
                continue
            gain = cnt - self.remaining.get(cid, 0)
            if gain > 0:
                self.cumulative_added += gain
                self._insert(cid, gain)

        prev_ids = list(self.remaining.keys())
        if is_breakthrough or not self._initialized:
            for cid in prev_ids:
                drop = self.remaining.get(cid, 0) - live_counts.get(cid, 0)
                if drop > 0:
                    self._remove(cid, drop)
            if initial_mass > self.cumulative_added:
                self.cumulative_added = initial_mass
            self.front_removed.clear()
            self._ghosts.clear()
            self._initialized = True
            return False

        # A refund/free exchange can leave the counter level or higher. Test
        # each slot independently so an unrelated draw isn't marked as biased.
        removed = False
        for cid in prev_ids:
            drop = self.remaining[cid] - live_counts.get(cid, 0)
            inferred = mid_round and (drop == 2 if side else drop >= 3)
            if inferred or (exchange_occurred and drop >= 2):
                self._remove_front(cid, drop)
                self.front_removed[cid] = self.front_removed.get(cid, 0) + drop
                removed = True

        for cid in prev_ids:
            drop = self.remaining.get(cid, 0) - live_counts.get(cid, 0)
            for _ in range(max(0, drop)):
                self._draw_top(cid)
        return removed

    def project(self, out_id: int, remove_max: int) -> "LiveDeckTracker":
        cp = LiveDeckTracker()
        cp.cumulative_added = self.cumulative_added
        cp.remaining = dict(self.remaining)
        cp._ghosts = {k: list(v) for k, v in self._ghosts.items()}
        cp.size = self.size
        cp._initialized = self._initialized
        n = min(remove_max, cp.remaining.get(out_id, 0))
        if n > 0:
            cp._remove_front(out_id, n)
        return cp

    def top(self, ordered: bool) -> dict[int, float]:
        if self.size <= 0:
            return {}
        res: dict[int, float] = {}
        biased_mass = 0.0
        ordinary = self.size
        if ordered:
            for cid, prior in self._ghosts.items():
                live = self.remaining.get(cid, 0)
                if live <= 0:
                    continue
                p, _ = _branch(prior, live, self.size - live, True)
                res[cid] = p
                biased_mass += p
                ordinary -= live
        rem_mass = max(0.0, 1.0 - biased_mass)
        scale = (rem_mass / ordinary) if ordinary > 0 else 0.0
        total = biased_mass + ordinary * scale
        if total <= 0.0:
            return {}
        out: dict[int, float] = {}
        for cid, live in self.remaining.items():
            p = res.get(cid, live * scale)
            out[cid] = p / total
        return out

    def mix_after_ordinary(self, result: dict[int, float], ord_weights: dict[int, float], total_w: float) -> None:
        if total_w <= 0.0 or self.size <= 1:
            return
        new_size = self.size - 1
        ordinary_cnt = self.size
        biased_mass = 0.0
        g_probs: list[tuple[int, float]] = []
        for gid, prior in self._ghosts.items():
            live = self.remaining.get(gid, 0)
            if live <= 0:
                continue
            _, post = _branch(prior, live, self.size - live, False)
            p, _ = _branch(post, live, new_size - live, True)
            g_probs.append((gid, p))
            biased_mass += p
            ordinary_cnt -= live

        rem_mass = max(0.0, 1.0 - biased_mass)
        rem_ord = ordinary_cnt - 1
        total_p = biased_mass + (rem_mass if rem_ord > 0 else 0.0)
        if total_p <= 0.0:
            return
        for gid, p in g_probs:
            result[gid] = result.get(gid, 0.0) + total_w * (p / total_p)
        if rem_ord <= 0 or rem_mass <= 0.0:
            return
        factor = (rem_mass / total_p) / rem_ord
        for cid, r in self.remaining.items():
            if cid in self._ghosts:
                continue
            w_self = ord_weights.get(cid, 0.0)
            mass = (total_w * r - w_self) * factor
            if mass > 0.0:
                result[cid] = result.get(cid, 0.0) + mass


NO_POOL_REMOVE = {"练笔", "以画入道", "触类旁通", "妙笔生花", "融汇宝珠"}


def _predict_law(decks: tuple[LiveDeckTracker, LiveDeckTracker], weights: tuple[float, float],
                 meta: dict[int, dict[str, Any]], phase: int, is_first: bool, ordered: bool) -> dict[int, float]:
    res: dict[int, float] = {}
    tops = (decks[0].top(ordered), decks[1].top(ordered))
    for k in (0, 1):
        dk = decks[k]
        size = dk.size
        if size <= 0:
            continue
        other_mass = 0.0
        uni_redraw = 0.0
        ord_redraw_total = 0.0
        ord_redraw_w: dict[int, float] = {}
        use_ordered_rr = ordered and bool(dk._ghosts) and size > 1
        for cid, tp in tops[k].items():
            mass = weights[k] * tp
            cphase = meta.get(cid, {}).get("phase", phase)
            reselect = is_first and cphase < phase and cphase <= 2
            if reselect:
                chance = 1.0
            elif cphase < phase:
                chance = min(1.0, size / (512.0 if phase == 2 else 1024.0))
            else:
                chance = 0.0

            res[cid] = res.get(cid, 0.0) + mass * (1.0 - chance)
            if chance == 0.0 or mass == 0.0:
                continue
            redraw = mass * chance
            if reselect:
                other_mass += redraw * weights[1 - k]
                redraw *= weights[k]
            if not ordered or not dk._ghosts:
                uni_redraw += redraw
            else:
                res[cid] = res.get(cid, 0.0) + redraw / size
                if use_ordered_rr:
                    w_next = redraw * (size - 1) / size
                    if cid in dk._ghosts:
                        after = dk.project(0, 0)
                        after._draw_top(cid)
                        for k2, v2 in after.top(True).items():
                            res[k2] = res.get(k2, 0.0) + v2 * w_next
                    else:
                        ord_redraw_w[cid] = ord_redraw_w.get(cid, 0.0) + w_next
                        ord_redraw_total += w_next
        if ord_redraw_total > 0.0:
            dk.mix_after_ordinary(res, ord_redraw_w, ord_redraw_total)
        if other_mass > 0.0:
            for k2, v2 in tops[1 - k].items():
                res[k2] = res.get(k2, 0.0) + v2 * other_mass
        if uni_redraw > 0.0:
            for k2, v2 in tops[k].items():
                res[k2] = res.get(k2, 0.0) + v2 * uni_redraw
    return res


class LiveSessionEngine:
    """Stateful off-thread session engine synced from `live_raw.json`."""

    def __init__(self) -> None:
        self.begin_ts: int = 0
        self.last_round: int = 0
        self.last_phase: int = 1
        self.last_career: int = 0
        self.last_replace_chance: int = 0
        self.is_first_exchange: bool = True
        self.sect = LiveDeckTracker()
        self.side = LiveDeckTracker()
        self._last_raw_sig = None
        self._last_targets_sig = None
        self._side_floor = 1
        self._old_side_mass = 0
        self._last_counts = {}
        self._last_hand = []
        self._sect_id = 0
        self._cached_state: dict[str, Any] = {"connected": False}

    def reset(self, begin_ts: int, rnd: int, phase: int, career: int, replace_chance: int) -> None:
        self.__init__()
        self.begin_ts = begin_ts
        self.last_round = rnd
        self.last_phase = phase
        self.last_career = career
        self.last_replace_chance = replace_chance

    def process(self, raw: dict[str, Any], targets_list: list[Any], card_key_fn) -> tuple[dict[str, Any], int]:
        if not raw or not raw.get("connected"):
            self.__init__()
            return self._cached_state, 0

        begin_ts = int(raw.get("begin_ts", 0))
        rnd = int(raw.get("round", 1))
        phase = max(1, min(5, int(raw.get("phase", 1))))
        sect_id = int(raw.get("sect_id", 0))
        career_id = int(raw.get("career_id", 0))
        replace_chance = max(0, int(raw.get("replace_chance", 0)))
        new_match = (self._last_raw_sig is None or begin_ts != self.begin_ts
                     or self._sect_id != sect_id or rnd < self.last_round)
        switched = not new_match and career_id != self.last_career
        floor = 1 if new_match else self._side_floor
        if switched:
            # Section 8: only current and preceding realms join after a conversion.
            floor = max(1, phase - 1) if self.last_career else 1

        def rows(field):
            values = raw.get(field) or []
            if not isinstance(values, list):
                raise ValueError(field)
            return values

        meta = {}
        pool_catalog = []
        for field in ("pool_catalog", "extra_meta"):
            for c in rows(field):
                if not isinstance(c, dict) or not isinstance(c.get("name"), str) or not c["name"]:
                    continue
                cid, level = c.get("id"), c.get("phase")
                if (type(cid) is not int or cid <= 0 or cid in meta or type(level) is not int
                        or not 1 <= level <= 5 or c.get("deck") not in ("sect", "side")):
                    continue
                copies = c.get("initial_copies", 6 if level == 5 else 8)
                if type(copies) is not int or not 0 <= copies <= 512:
                    continue
                # Extra slots outside the catalog (including retired zeroes)
                # do not imply a full stack of 8/6 entering the new deck.
                if field == "extra_meta" and pool_catalog:
                    copies = 0
                if c["deck"] == "side" and level < floor:
                    copies = 0
                meta[cid] = dict(id=cid, name=c["name"], phase=level, deck=c["deck"], initial_copies=copies)
                if field == "pool_catalog":
                    pool_catalog.append(meta[cid])

        hand_cards = []
        for h in rows("hand_cards"):
            if not isinstance(h, dict) or type(h.get("id")) is not int or h["id"] <= 0:
                continue
            hid = h["id"]
            name = h.get("name")
            if not isinstance(name, str) or not name:
                name = meta.get(hid, {}).get("name", str(hid))
            copies = h.get("copies", 1)
            if type(copies) is not int or not 1 <= copies <= 16:
                copies = 1
            hand_cards.append(dict(id=hid, name=name, copies=copies))

        owned_by_id: dict[int, int] = {}
        if isinstance(raw.get("owned_counts"), list):
            for pair in raw["owned_counts"]:
                if (isinstance(pair, (list, tuple)) and len(pair) == 2
                        and type(pair[0]) is int and pair[0] > 0
                        and type(pair[1]) is int and pair[1] > 0):
                    owned_by_id[pair[0]] = min(64, pair[1])
        else:
            for h in hand_cards:
                owned_by_id[h["id"]] = owned_by_id.get(h["id"], 0) + h["copies"]
        owned_by_key: dict[str, int] = {}
        for oid, oc in owned_by_id.items():
            nm = meta.get(oid, {}).get("name") or next((h["name"] for h in hand_cards if h["id"] == oid), None)
            if nm:
                k = card_key_fn(nm)
                owned_by_key[k] = owned_by_key.get(k, 0) + oc

        sect_counts: dict[int, int] = {}
        side_counts: dict[int, int] = {}
        reported_ids: set[int] = set()
        for pair in rows("counts"):
            if not isinstance(pair, (list, tuple)) or len(pair) != 2 or any(type(x) is not int for x in pair):
                continue
            cid, cnt = pair[0], max(0, min(512, pair[1]))
            info = meta.get(cid)
            if not info or info["phase"] > phase:
                continue
            reported_ids.add(cid)
            if info["deck"] == "side":
                side_counts[cid] = side_counts.get(cid, 0) + cnt
            else:
                sect_counts[cid] = sect_counts.get(cid, 0) + cnt

        sect_initial = 0
        side_initial = 0
        for cid, info in meta.items():
            if info["phase"] > phase:
                continue
            init_c = info["initial_copies"]
            previous = not new_match and not (switched and info["deck"] == "side")
            fallback = self._last_counts.get(cid, init_c) if previous else init_c
            if info["deck"] == "side":
                side_initial += init_c
                if cid not in reported_ids:
                    side_counts[cid] = fallback
            else:
                sect_initial += init_c
                if cid not in reported_ids:
                    sect_counts[cid] = fallback

        # Sync state transitions only when raw snapshot actually changed
        raw_sig = (begin_ts, sect_id, rnd, phase, career_id, replace_chance,
                   sect_counts, side_counts, reported_ids, hand_cards, owned_by_id, meta, pool_catalog)
        targets_sig = tuple(targets_list)
        if raw_sig == self._last_raw_sig and targets_sig == self._last_targets_sig:
            return self._cached_state, self._cached_state.get("recommended_id", 0)

        if raw_sig != self._last_raw_sig:
            if new_match:
                self.reset(begin_ts, rnd, phase, career_id, replace_chance)
            new_round = rnd > self.last_round
            if new_round:
                self.is_first_exchange = True
            bt = phase > self.last_phase
            mid = not (new_match or new_round or bt)
            ex = mid and replace_chance < self.last_replace_chance
            if switched:
                self._old_side_mass = self.side.cumulative_added
                self._side_floor = floor
                self.side = LiveDeckTracker()
                self.side.cumulative_added = self._old_side_mass
            sect_front = self.sect.sync(sect_counts, bt, ex, sect_initial, mid_round=mid)
            side_front = self.side.sync(side_counts, bt, ex, self._old_side_mass + side_initial,
                                        mid_round=mid, side=True)
            # 练笔 / 融汇宝珠 return chances but do not remove pool copies.
            # Require a matching hand loss as well as a net counter increase.
            refund = False
            if mid and replace_chance > self.last_replace_chance:
                names = [h["name"] for h in hand_cards]
                refund = any(self._last_hand.count(n) > names.count(n)
                             for n in ("练笔", "融汇宝珠", "玄冥之水", "算无遗策"))
            self._last_hand = [h["name"] for h in hand_cards]
            if ex or sect_front or side_front or refund:
                self.is_first_exchange = False
            self._last_counts = {**sect_counts, **side_counts}
            self._sect_id = sect_id
            self.last_round = rnd
            self.last_phase = phase
            self.last_career = career_id
            self.last_replace_chance = replace_chance
            self._last_raw_sig = raw_sig

        self._last_targets_sig = targets_sig

        # Resolve per-card desired target counts ("牌名" => 0 unlimited, "牌名*3" => 3 copies)
        quota_by_key: dict[str, int] = {}
        quota_by_id: dict[int, int] = {}
        for t in targets_list:
            if type(t) is int and t > 0:
                quota_by_id.setdefault(t, 0)
                continue
            raw_t = str(t)
            base_name, wanted = raw_t, 0
            if "*" in raw_t:
                left, right = raw_t.split("*", 1)
                if left and right.isdigit() and not right.startswith("0") and 1 <= int(right) <= 16:
                    base_name, wanted = left, int(right)
            quota_by_key.setdefault(card_key_fn(base_name), wanted)
        for cid, info in meta.items():
            k = card_key_fn(info["name"])
            if k in quota_by_key:
                quota_by_id[cid] = quota_by_key[k]

        active_target_ids: set[int] = set()
        has_any_target = bool(quota_by_key or quota_by_id)
        has_unfulfilled = False
        for k, wanted in quota_by_key.items():
            if wanted == 0 or owned_by_key.get(k, 0) < wanted:
                has_unfulfilled = True
        for cid, wanted in quota_by_id.items():
            if wanted == 0 or owned_by_id.get(cid, 0) < wanted:
                active_target_ids.add(cid)
                has_unfulfilled = True
        all_fulfilled = has_any_target and not has_unfulfilled

        # Compute base next-exchange distribution
        total_cum = self.sect.cumulative_added + self.side.cumulative_added
        if not self.side.size and not self.sect.size:
            sect_prob = 0.0
        elif self.side.size == 0:
            sect_prob = 1.0
        elif self.sect.size == 0:
            sect_prob = 0.0
        else:
            sect_prob = (self.sect.cumulative_added / total_cum) if total_cum > 0 else 0.5
        weights = (sect_prob, 1.0 - sect_prob if self.side.size else 0.0)

        order_probs = _predict_law((self.sect, self.side), weights, meta, phase, self.is_first_exchange, True)
        unif_probs = _predict_law((self.sect, self.side), weights, meta, phase, self.is_first_exchange, False)

        card_probs = []
        for cid in (*sect_counts, *side_counts):
            op = order_probs.get(cid, 0.0)
            info = meta.get(cid, {"name": str(cid), "phase": phase, "deck": "sect"})
            dk = self.side if info["deck"] == "side" else self.sect
            up = unif_probs.get(cid, 0.0)
            card_probs.append({
                "id": cid,
                "name": info["name"],
                "phase": info["phase"],
                "deck": info["deck"],
                "count_source": "live" if cid in reported_ids else "initial",
                "remaining": dk.remaining.get(cid, 0),
                "owned": owned_by_id.get(cid, 0),
                "front_removed": dk.front_removed.get(cid, 0),
                "order_prob": op,
                "uniform_prob": up,
                "delta": op - up,
            })
        card_probs.sort(key=lambda r: (-r["order_prob"], r["name"]))

        min_hand_copies: dict[int, int] = {}
        for h in hand_cards:
            hid = int(h["id"])
            c_val = int(h.get("copies", 1))
            min_hand_copies[hid] = min(min_hand_copies.get(hid, c_val), c_val)

        def is_protected(hid: int, hname: str) -> bool:
            k = card_key_fn(hname)
            if hid in quota_by_id:
                wanted = quota_by_id[hid]
            elif k in quota_by_key:
                wanted = quota_by_key[k]
            else:
                return False
            if wanted <= 0:
                return True
            owned = max(owned_by_id.get(hid, 0), owned_by_key.get(k, 0))
            cost = min_hand_copies.get(hid, 1)
            return owned - cost < wanted

        # Rank eligible hand cards for exchange recommendation
        advice = []
        seen_hand: set[int] = set()
        for h in hand_cards if replace_chance and order_probs else ():
            hid = int(h["id"])
            if hid in seen_hand:
                continue
            seen_hand.add(hid)
            if is_protected(hid, h["name"]):
                continue
            hinfo = meta.get(hid)
            remove = hinfo is not None and hinfo["name"] not in NO_POOL_REMOVE
            is_side_h = hinfo is not None and hinfo["deck"] == "side"
            proj_sect = self.sect.project(hid, 3 if (remove and not is_side_h) else 0)
            proj_side = self.side.project(hid, 2 if (remove and is_side_h) else 0)
            if proj_sect.size == 0 and proj_side.size == 0:
                law = {}
            else:
                if proj_side.size == 0:
                    sp = 1.0
                elif proj_sect.size == 0:
                    sp = 0.0
                else:
                    sp = (self.sect.cumulative_added / total_cum) if total_cum > 0 else 0.5
                law = _predict_law((proj_sect, proj_side), (sp, 1.0 - sp), meta, phase, self.is_first_exchange, True)
            t_prob = sum(v for k2, v in law.items() if k2 in active_target_ids)
            p_prob = sum(v for k2, v in law.items() if meta.get(k2, {}).get("phase") == phase)
            advice.append({
                "out_id": hid,
                "out_card": h.get("name") or (hinfo["name"] if hinfo else str(hid)),
                "target_probability": t_prob,
                "current_phase_probability": p_prob,
                "delta_vs_worst": 0.0,
            })

        # Known zeroes are a fallback. A missing count can be a special card.
        advice.sort(key=lambda r: (self._last_counts.get(r["out_id"]) == 0,
                                   -r["target_probability"], -r["current_phase_probability"]))
        if advice:
            worst = min(r["target_probability"] for r in advice)
            for r in advice:
                r["delta_vs_worst"] = r["target_probability"] - worst

        reco_id = 0
        if advice and replace_chance > 0:
            best = advice[0]
            if has_unfulfilled and best["target_probability"] > 0.0:
                reco_id = best["out_id"]
            elif (not has_unfulfilled) and phase >= 2 and len(advice) >= 2:
                if best["current_phase_probability"] > min(r["current_phase_probability"] for r in advice) + 0.0005:
                    reco_id = best["out_id"]

        self._cached_state = {
            "connected": True,
            "sect_id": sect_id,
            "career_id": career_id,
            "begin_ts": begin_ts,
            "round": rnd,
            "phase": phase,
            "replace_chance": replace_chance,
            "is_first_exchange": self.is_first_exchange,
            "recommended_id": reco_id,
            "all_targets_fulfilled": all_fulfilled,
            "sect_cumulative": self.sect.cumulative_added,
            "side_cumulative": self.side.cumulative_added,
            "sect_remaining": self.sect.size,
            "side_remaining": self.side.size,
            "sect_select_prob": sect_prob,
            "side_select_prob": weights[1],
            "owned_counts": {str(k): v for k, v in sorted(owned_by_id.items())},
            "hand_cards": hand_cards,
            "targets": sorted(active_target_ids),
            "hand_advice": advice,
            "card_probs": card_probs,
            "pool_catalog": pool_catalog,
        }
        return self._cached_state, reco_id
