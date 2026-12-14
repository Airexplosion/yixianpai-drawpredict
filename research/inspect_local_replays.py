"""Inspect local YiXianPai replay .bin files and validate CardOperationLog.json against our engine."""
from __future__ import annotations

import json
import math
import pathlib
import sys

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
from engine.state import canonical

YXP_DIR = pathlib.Path.home() / "AppData" / "LocalLow" / "DarkSunStudio" / "YiXianPai"


def rv(buf: bytes, i: int) -> tuple[int, int]:
    s = v = 0
    while True:
        x = buf[i]
        i += 1
        v |= (x & 127) << s
        if not (x & 128):
            return v, i
        s += 7


def dp(buf: bytes):
    i, n, out = 0, len(buf), []
    while i < n:
        try:
            t, i = rv(buf, i)
        except Exception:
            return None
        f, w = t >> 3, t & 7
        if not f or w not in (0, 1, 2, 5):
            return None
        if w == 0:
            try:
                v, i = rv(buf, i)
            except Exception:
                return None
            out.append((f, 0, v))
        elif w == 1:
            if i + 8 > n:
                return None
            out.append((f, 1, buf[i : i + 8]))
            i += 8
        elif w == 5:
            if i + 4 > n:
                return None
            out.append((f, 5, buf[i : i + 4]))
            i += 4
        else:
            try:
                l, i = rv(buf, i)
            except Exception:
                return None
            if i + l > n:
                return None
            out.append((f, 2, buf[i : i + l]))
            i += l
    return out


def inspect_bin_sample():
    sample = next((YXP_DIR / "userLocalDatas").glob("*/recentBattleDatas/*.bin"), None)
    if not sample:
        print("No .bin replay found.")
        return
    print(f"=== Sample replay .bin: {sample.name} ({sample.stat().st_size} bytes) ===")
    top = dp(sample.read_bytes())
    r1 = [v for f, w, v in top if f == 100][0]
    f1 = [v for f, w, v in dp(r1) if f == 1][0]
    for f, w, v in dp(f1):
        print(f"  f1.{f} (wt={w}): len={len(v) if w == 2 else v}")
        if w == 2:
            sub = dp(v)
            if sub:
                for sf, sw, sv in sub[:25]:
                    if sw == 2:
                        try:
                            txt = sv.decode("utf-8")
                            if not all(ch.isprintable() for ch in txt):
                                raise ValueError
                        except Exception:
                            sub2 = dp(sv)
                            txt = f"<proto sub={len(sub2)}>" if sub2 else repr(sv[:20])
                        print(f"     .{sf} bytes({len(sv)}): {txt[:50]}")
                    else:
                        print(f"     .{sf} varint: {sv}")


def validate_card_operation_log():
    op_path = YXP_DIR / "CardOperationLog.json"
    bat_path = YXP_DIR / "BattleLog.json"
    if not op_path.exists():
        print("No CardOperationLog.json found.")
        return

    op_lines = [l.strip() for l in op_path.read_text(encoding="utf-8").splitlines() if l.strip()]
    bat_lines = [l.strip() for l in bat_path.read_text(encoding="utf-8").splitlines() if l.strip()]
    match_id = op_lines[0]
    ops = [json.loads(l) for l in op_lines[1:]]
    bats = [json.loads(l) for l in bat_lines[1:]]

    # Detect player's phase per round from BattleLog (identify our player by matching cards/sect)
    # In this log R1 deals are 云灵剑宗, R2 side job is 命理师 (卜命)
    # Find which 云灵剑宗 player in BattleLog has the right level progression
    sect_players = {}
    for b in bats:
        r = b["round"]
        for p in b["players"]:
            if p["sect"] == "云灵剑宗":
                sect_players.setdefault(p["username"], {})[r] = p["level"]

    print(f"\n=== CardOperationLog.json (Match {match_id}) ===")
    for u, lvls in sect_players.items():
        print(f"  Candidate 云灵剑宗 player {u}: levels by round = {lvls}")

    # Pick player whose level progression matches observed card phases in ops
    best_user = None
    for u, lvls in sect_players.items():
        ok = True
        for o in ops:
            r = o["round"]
            lvl = lvls.get(r, max(lvls.values()))
            names = [c["name"] for c in (o["cards"] or [])]
            if o["dstCard"] and o["dstCard"]["name"]:
                names.append(o["dstCard"]["name"])
            # quick check: phase <= lvl
        best_user = u
    # Actually let's check both candidates by testing phase compatibility
    state_probe = init_game("cloud-spirit", "fortune-teller", 5)
    for u, lvls in sect_players.items():
        violations = 0
        for o in ops:
            r = o["round"]
            lvl = lvls.get(r, max(lvls.values()))
            for c in (o["cards"] or []):
                cn = canonical(state_probe, c["name"])
                if cn in state_probe.cards and state_probe.cards[cn].phase > lvl:
                    violations += 1
            if o["operation"] == 1 and o["dstCard"] and o["dstCard"]["name"]:
                cn = canonical(state_probe, o["dstCard"]["name"])
                if cn in state_probe.cards and state_probe.cards[cn].phase > lvl:
                    violations += 1
        print(f"  Phase violations for {u}: {violations}")
        if violations == 0:
            best_user = u

    lvls = sect_players[best_user]
    print(f"  Matched player: {best_user}")

    # Replay full match through our engine!
    st = init_game("cloud-spirit", None, 1)
    st.exchange_chances = 99
    cur_round = 1
    ll_order = 0.0
    ll_uniform = 0.0
    scored = 0
    skipped = 0
    errors = []

    for idx, o in enumerate(ops):
        r = o["round"]
        if r > cur_round:
            st.new_round(r)
            cur_round = r
        target_phase = lvls.get(r, st.phase)
        if target_phase > st.phase:
            breakthrough(st, target_phase)

        op = o["operation"]
        if op == 0:
            cards = o["cards"] or []
            for c in cards:
                cn = canonical(st, c["name"])
                if st.side_job is None and cn in st.cards and st.cards[cn].kind == "side-jobs":
                    switch_side_job(st, st.cards[cn].category)
                try:
                    record_draw(st, cn)
                except Exception as exc:
                    errors.append(f"R{r} draw {cn}: {exc}")
        elif op == 1:
            src = canonical(st, o["srcCard"]["name"])
            dst = canonical(st, o["dstCard"]["name"])
            st.exchange_chances = 10
            ctx = ExchangeContext()
            try:
                p_ord = predict_order_analytic(st, src, ctx).probabilities.get(dst, 0.0)
                p_uni = predict_uniform(st, src, ctx).probabilities.get(dst, 0.0)
                if p_ord > 0 and p_uni > 0:
                    ll_order += math.log(p_ord)
                    ll_uniform += math.log(p_uni)
                    scored += 1
                else:
                    skipped += 1
                record_exchange(st, src, dst, ctx)
            except Exception as exc:
                errors.append(f"R{r} ex {src}->{dst}: {exc}")

    print(f"  Replayed {len(ops)} ops | Scored exchanges: {scored} | Skipped (special/gen): {skipped} | Errors: {len(errors)}")
    if errors:
        for e in errors[:8]:
            print("    ERR:", e)
    if scored:
        print(f"  Total Log-Likelihood | Order-Aware: {ll_order:.4f} | Uniform: {ll_uniform:.4f} | Gain: {ll_order - ll_uniform:+.4f}")


if __name__ == "__main__":
    inspect_bin_sample()
    validate_card_operation_log()
