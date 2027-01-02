"""HTTP integration tests. Never replace the player's live files."""
import base64
import json
import zlib
from pathlib import Path
from tempfile import TemporaryDirectory
import sys
import threading
import unittest
from unittest.mock import Mock, patch
from urllib.error import HTTPError
from urllib.request import Request, urlopen

import server


class QuietHandler(server.Handler):
    def log_message(self, *args):
        pass


def first_turn():
    return dict(connected=True, phase=1, round=1, sect_id=1, career_id=1,
                is_first_exchange=True, replace_chance=3, recommended_id=1000010,
                sect_remaining=91, side_remaining=24, sect_select_prob=.8, side_select_prob=.2,
                hand_cards=[dict(id=1000010, name="剑劈")],
                hand_advice=[dict(out_id=1000010, out_card="剑劈", target_probability=.235,
                                  delta_vs_worst=.012, current_phase_probability=1)],
                card_probs=[dict(id=1000001, name="云剑·探云", deck="sect", phase=1, remaining=5,
                                 order_prob=.003, front_removed=3),
                            dict(id=2000003, name="地灵丹", deck="side", phase=1, remaining=8,
                                 order_prob=.071, front_removed=0)])


class OverlayHttp(unittest.TestCase):
    def setUp(self):
        folder = Path(self.enterContext(TemporaryDirectory()))
        (folder / "presets.json").write_text("[]", encoding="utf-8")
        self.enterContext(patch.object(server, "DATA_DIR", folder))
        self.enterContext(patch.object(server, "LIVE_ENGINE", server.LiveSessionEngine()))
        self.enterContext(patch.object(server, "LAST_RECO_WRITTEN", [None]))
        httpd = self.enterContext(server.ThreadingHTTPServer(("127.0.0.1", 0), QuietHandler))
        self.url = f"http://127.0.0.1:{httpd.server_port}"
        thread = threading.Thread(target=httpd.serve_forever, args=(.02,), daemon=True)
        thread.start()
        self.addCleanup(thread.join)
        self.addCleanup(httpd.shutdown)

    def api(self, path, data=None):
        body = json.dumps(data).encode() if data is not None else None
        with urlopen(Request(self.url + path, data=body), timeout=4) as r:
            self.assertEqual(r.status, 200)
            return r.read().decode() if path == "/overlay" else json.load(r)

    def test_live_enrichment(self):
        self.assertIn("牌序玉简", self.api("/overlay"))
        self.assertEqual(len(self.api("/api/catalog")["sects"]), 4)
        self.assertFalse(self.api("/api/live")["connected"])
        server.write_data("live_state.json", first_turn())
        live = self.api("/api/live")
        self.assertEqual(live["hand_cards"], first_turn()["hand_cards"])
        rows = live["card_probs"]
        self.assertEqual(len(rows), 75)
        self.assertEqual([r["order_prob"] for r in rows[:2]], [.071, .003])
        self.assertEqual(rows[1]["front_removed"], 3)
        self.assertEqual(rows[1]["remaining"], 5)
        self.assertEqual(sum(c["unlocked"] for c in rows), 15)
        self.assertEqual(sum(c["deck"] == "sect" for c in rows), 60)
        for i, row in enumerate(rows[2:], 2):
            self.assertEqual(row["unlocked"], i < 15)
            self.assertEqual(row["remaining"], 0 if i < 15 else row["initial_copies"])
            self.assertEqual(row["order_prob"], 0)
        server.write_data("live_state.json", {"connected": False, "mod_disabled": True})
        self.assertFalse(self.api("/api/live")["connected"])

    def test_all_owners(self):
        for sect in range(1, 5):
            for career in range(8):
                rows = server.enrich_live(dict(sect_id=sect, career_id=career, phase=1, card_probs=[]))["card_probs"]
                self.assertEqual(sum(c["deck"] == "sect" for c in rows), 60)
                self.assertEqual(sum(c["deck"] == "side" and c["in_initial_deck"] for c in rows), 15 if career else 0)
                self.assertEqual({c["phase"] for c in rows}, set(range(1, 6)))
                self.assertEqual(len(rows), len({c["name"] for c in rows}))

    def test_presets_and_targets(self):
        data = self.api("/api/presets")
        self.assertEqual(data["presets"], [])
        cards = ["云剑•游龙", "洗髓丹"]
        self.api("/api/live-targets", cards)
        save = dict(action="save", name="测试自定义", sect="cloud-spirit", cards=cards)
        self.api("/api/presets", save)
        self.api("/api/presets", save)
        after = self.api("/api/presets")
        self.assertEqual(after["active_targets"], cards)
        self.assertEqual(self.api("/api/live-targets"), cards)
        self.assertEqual(len(after["presets"]), 1)
        self.assertEqual(after["presets"][-1]["cards"], cards)
        self.api("/api/presets", dict(action="delete", name=save["name"]))
        self.assertEqual(self.api("/api/presets")["presets"], [])
        with self.assertRaises(HTTPError) as caught:
            self.api("/api/presets", dict(action="delete", name="不存在的预设"))
        self.assertEqual(caught.exception.code, 400)
        self.api("/api/live-targets", [])
        self.assertEqual(self.api("/api/presets")["active_targets"], [])

    def test_phase_routes(self):
        init = self.api("/api/routes")
        self.assertFalse(init["enabled"])
        self.assertEqual(init["routes"], [])
        saved = self.api("/api/routes", dict(
            action="save", name="云剑登仙", sect="cloud-spirit",
            stages={"1": "炼气云剑", "2": "筑基过渡", "3": "", "4": "元婴月影", "5": "化神终局"}
        ))
        self.assertEqual(saved["active_route"], "云剑登仙")
        self.assertEqual(saved["routes"][0]["stages"]["5"], "化神终局")
        toggled = self.api("/api/routes", dict(action="toggle", enabled=True))
        self.assertTrue(toggled["enabled"])
        deleted = self.api("/api/routes", dict(action="delete", name="云剑登仙"))
        self.assertEqual(deleted["routes"], [])
        self.assertFalse(deleted["enabled"])

    def test_offthread_live_raw_and_reco(self):
        server.LAST_RECO_WRITTEN[0] = None
        server.LIVE_ENGINE.__init__()
        raw = dict(
            connected=True, begin_ts=999, sect_id=1, career_id=1, round=1, phase=1, replace_chance=2,
            hand_cards=[dict(id=1000001, name="云剑•探云"), dict(id=1000010, name="剑劈")],
            counts=[[1000001, 7], [1000010, 7]],
            extra_meta=[],
            pool_catalog=[
                dict(id=1000001, name="云剑•探云", phase=1, deck="sect", initial_copies=8),
                dict(id=1000010, name="剑劈", phase=1, deck="sect", initial_copies=8),
                dict(id=1000005, name="护身灵气", phase=1, deck="sect", initial_copies=8),
                dict(id=2000003, name="地灵丹", phase=1, deck="side", initial_copies=8),
            ],
        )
        server.write_data("live_raw.json", raw)
        # Star 云剑•探云 -> should recommend exchanging 剑劈 (1000010), NEVER 云剑•探云 (1000001)!
        self.api("/api/live-targets", ["云剑•探云"])
        live = self.api("/api/live")
        self.assertTrue(live["connected"])
        self.assertEqual(live["recommended_id"], 1000010)
        self.assertEqual((server.DATA_DIR / "live_reco.txt").read_text(encoding="utf-8").strip(), "1000010")
        # Star BOTH hand cards -> recommended_id must become 0!
        self.api("/api/live-targets", ["云剑•探云", "剑劈"])
        live2 = self.api("/api/live")
        self.assertEqual(live2["recommended_id"], 0)
        self.assertEqual((server.DATA_DIR / "live_reco.txt").read_text(encoding="utf-8").strip(), "0")

    def test_target_quota_and_overflow_exchange(self):
        server.LAST_RECO_WRITTEN[0] = None
        server.LIVE_ENGINE.__init__()
        catalog = [
            dict(id=1000001, name="云剑•探云", phase=1, deck="sect", initial_copies=8),
            dict(id=1000010, name="剑劈", phase=1, deck="sect", initial_copies=8),
            dict(id=2000099, name="剑枝竹", phase=1, deck="side", initial_copies=8),
            dict(id=2000098, name="归元草", phase=1, deck="side", initial_copies=8),
        ]
        # Preset + share code round-trip with per-card target count ("剑枝竹*3")
        saved = self.api("/api/presets", dict(action="save", name="灵植竹", sect="cloud-spirit", cards=["剑枝竹*3", "云剑•探云"]))
        self.assertEqual(saved["presets"][0]["cards"], ["剑枝竹*3", "云剑•探云"])
        exported = self.api("/api/share/export", dict(scope="preset", name="灵植竹"))
        self.assertTrue(exported["ok"])
        self.api("/api/live-targets", ["剑枝竹*3", "云剑•探云"])
        # Invalid quota suffixes must be rejected
        for bad_target in (["剑枝竹*0"], ["剑枝竹*17"], ["剑枝竹*abc"], ["*3"]):
            with self.assertRaises(HTTPError) as caught:
                self.api("/api/live-targets", bad_target)
            self.assertEqual(caught.exception.code, 400)

        def write_snap(owned_bamboo, hand_cards, rnd=1):
            server.write_data("live_raw.json", dict(
                connected=True, begin_ts=7777, sect_id=1, career_id=6, round=rnd, phase=1, replace_chance=3,
                hand_cards=hand_cards,
                owned_counts=[[2000099, owned_bamboo], [1000001, 1]],
                counts=[[2000099, max(0, 8 - owned_bamboo)], [1000001, 7], [1000010, 8], [2000098, 8]],
                extra_meta=[], pool_catalog=catalog,
            ))

        # 1) Own 2 剑枝竹 (< 3): 剑枝竹 stays active target and protected in hand -> recommend 剑劈
        write_snap(2, [dict(id=2000099, name="剑枝竹", copies=1), dict(id=1000010, name="剑劈", copies=1)])
        st1 = self.api("/api/live")
        self.assertIn(2000099, st1["targets"])
        self.assertEqual([a["out_id"] for a in st1["hand_advice"]], [1000010])
        self.assertEqual(st1["recommended_id"], 1000010)
        p_when_need_bamboo = st1["hand_advice"][0]["target_probability"]

        # 2) Own 3 剑枝竹 (== 3, fulfilled!): 剑枝竹 leaves active targets (prob drops to only 云剑•探云),
        #    yet 1-star 剑枝竹 in hand is STILL protected (3 - 1 = 2 < 3)!
        write_snap(3, [dict(id=2000099, name="剑枝竹", copies=1), dict(id=1000010, name="剑劈", copies=1)])
        st2 = self.api("/api/live")
        self.assertNotIn(2000099, st2["targets"])
        self.assertIn(1000001, st2["targets"])
        self.assertEqual([a["out_id"] for a in st2["hand_advice"]], [1000010])
        self.assertLess(st2["hand_advice"][0]["target_probability"], p_when_need_bamboo)

        # 3) Own 4 剑枝竹 (> 3, overflow!): 4th 1-star 剑枝竹 (4 - 1 = 3 >= 3) ENTERS exchange pool!
        write_snap(4, [dict(id=2000099, name="剑枝竹", copies=1), dict(id=1000001, name="云剑•探云", copies=1)])
        st3 = self.api("/api/live")
        self.assertNotIn(2000099, st3["targets"])
        self.assertEqual([a["out_id"] for a in st3["hand_advice"]], [2000099])
        self.assertEqual(st3["recommended_id"], 2000099)

        # 4) Own 4 剑枝竹, but hand ONLY holds a 2-star 剑枝竹 (copies=2): 4 - 2 = 2 < 3 -> stays protected!
        write_snap(4, [dict(id=2000099, name="剑枝竹", copies=2), dict(id=1000001, name="云剑•探云", copies=1)])
        st4 = self.api("/api/live")
        self.assertEqual(st4["hand_advice"], [])
        self.assertEqual(st4["recommended_id"], 0)


    def seed_share(self):
        for name, cards in [("甲", ["剑劈", "云剑·游龙"]), ("乙", ["洗髓丹"]), ("丙", ["剑挡"])]:
            self.api("/api/presets", dict(action="save", name=name, sect="cloud-spirit", cards=cards))
        self.api("/api/routes", dict(action="save", name="云剑", sect="cloud-spirit",
                                    stages={"1": "甲", "2": "甲", "3": "__clear__", "5": "乙"}))
        self.api("/api/routes", dict(action="save", name="过渡", stages={"1": "丙"}))
        self.api("/api/routes", dict(action="toggle", enabled=True))
        self.api("/api/live-targets", ["天谕•守", "云剑·游龙"])

    @staticmethod
    def encode(payload):
        raw = json.dumps(payload, ensure_ascii=False).encode()
        return "YXP1:" + base64.urlsafe_b64encode(zlib.compress(raw, 9)).decode()

    def bad_import(self, code, **opts):
        with self.assertRaises(HTTPError) as caught:
            self.api("/api/share/import", dict(code=code, **opts))
        self.assertEqual(caught.exception.code, 400)
        self.assertRegex(json.load(caught.exception)["error"], "[一-鿿]")

    def test_share_scope_round_trips(self):
        self.seed_share()
        source = self.api("/api/presets")
        routes = self.api("/api/routes")["routes"]
        ps = source["presets"]
        stars = dict(name="星标", sect="heptastar", cards=source["active_targets"])
        for scope, name, expected, expected_routes in [
            ("all", "", ps, routes), ("preset", "乙", ps[1:2], []),
            ("route", "云剑", ps[:2], routes[:1]), ("targets", "星标", [stars], []),
        ]:
            with self.subTest(scope=scope):
                result = self.api("/api/share/export", dict(scope=scope, name=name, sect="heptastar"))
                self.assertTrue(result["ok"])
                self.assertEqual((result["preset_count"], result["route_count"]), (len(expected), len(expected_routes)))
                self.assertRegex(result["code"], r"^YXP1:[a-zA-Z0-9_-]+$")
                token = result["code"][5:]
                raw = zlib.decompress(base64.urlsafe_b64decode(token + "=" * (-len(token) % 4)))
                payload = json.loads(raw)
                self.assertEqual(payload["v"], 1)
                self.assertEqual(payload["p"], [[p["name"], p["sect"], p["cards"]] for p in expected])
                if scope == "route":
                    self.assertEqual(payload["r"], [["云剑", "cloud-spirit", ["甲", "甲", "__clear__", "", "乙"]]])
                with TemporaryDirectory() as dest, patch.object(server, "DATA_DIR", Path(dest)):
                    got = self.api("/api/share/import", dict(code=result["code"]))
                    self.assertEqual(got["presets"], expected)
                    self.assertEqual(got["routes"]["routes"], expected_routes)
                    self.assertEqual(got["imported_presets"], len(expected))
                    self.assertEqual(got["imported_routes"], len(expected_routes))
                    self.assertEqual(self.api("/api/presets")["presets"], expected)
                    self.assertEqual(self.api("/api/routes"), got["routes"])
                    self.assertFalse(got["routes"]["enabled"])
                    self.assertFalse((Path(dest) / "live_targets.json").exists())

    def test_share_merge_respects_existing_state(self):
        self.seed_share()
        payload = dict(v=1, p=[["甲", "heptastar", ["凶相"]], ["新", "duan-xuan", ["崩拳•降龙"]]],
                       r=[["过渡", "", ["新", "", "", "", "甲"]]])
        code = self.encode(payload)
        before = self.api("/api/routes")
        original = self.api("/api/presets")
        skipped = self.api("/api/share/import", dict(code=code, overwrite=False))
        self.assertEqual((skipped["imported_presets"], skipped["imported_routes"]), (1, 0))
        self.assertEqual(skipped["routes"], before)
        self.assertEqual(skipped["presets"][:3], original["presets"])
        merged = self.api("/api/share/import", dict(code=code))
        self.assertEqual((merged["imported_presets"], merged["imported_routes"]), (2, 1))
        self.assertEqual(merged["presets"][0]["cards"], ["凶相"])
        self.assertEqual(merged["presets"][1:3], original["presets"][1:])
        self.assertEqual(merged["routes"]["routes"][1]["stages"]["1"], "新")
        self.assertEqual(merged["routes"]["active_route"], "过渡")
        self.assertTrue(merged["routes"]["enabled"])
        self.assertEqual(self.api("/api/live-targets"), original["active_targets"])

    def test_share_rejects_invalid_or_bomb_without_writes(self):
        self.seed_share()
        def files():
            return {p.name: p.read_bytes() for p in server.DATA_DIR.iterdir()}
        before = files()
        valid = self.encode(dict(v=1, p=[], r=[]))
        blob = base64.urlsafe_b64decode(valid[5:])
        for bad in [None, [], "YXP2:a", "YXP1:@@@", "YXP1:A", "YXP1:YQ==", valid[:-5],
                    "YXP1:" + base64.urlsafe_b64encode(blob * 2).decode(),
                    "YXP1:" + base64.urlsafe_b64encode(zlib.compress(b" " * (128*1024) + b"{}")).decode(),
                    "YXP1:" + "Z" * 200000]:
            self.bad_import(bad)
        self.bad_import(valid, overwrite="false")
        for payload in [[], {}, dict(v=True, p=[], r=[]), dict(v=1, p={}, r=[]),
                        dict(v=1, p=[], r=[["甲", "", ["missing"] * 5]]),
                        dict(v=1, p=[], r=[["甲", "", [[]] * 5]]),
                        dict(v=1, p=[], r=[["甲", "", [""] * 4]])]:
            self.bad_import(self.encode(payload))
        for row in [[], ["甲", None, ["剑劈"]], ["甲", "fake", ["a"]], ["甲", "heptastar", [False]],
                    ["甲", "heptastar", []], ["甲", "heptastar", ["a"*65]],
                    ["甲", "heptastar", ["a\n"]], ["甲"*25, "heptastar", ["a"]],
                    ["__clear__", "heptastar", ["a"]], ["\x00", "heptastar", ["a"]]]:
            self.bad_import(self.encode(dict(v=1,p=[row],r=[])))
        self.assertEqual(files(), before)

    def test_delete_detaches_only_matching_bindings(self):
        self.seed_share()
        got = self.api("/api/presets", dict(action="delete", name="甲"))
        self.assertEqual(got["routes"], self.api("/api/routes"))
        self.assertEqual(got["routes"]["routes"][0]["stages"],
                         {"1": "", "2": "", "3": "__clear__", "4": "", "5": "乙"})
        self.assertEqual(self.api("/api/share/export", dict(scope="route", name="云剑"))["preset_count"], 1)

    def test_share_failure_rolls_back(self):
        self.seed_share()
        code = self.api("/api/share/export", dict(scope="all"))["code"]
        server.write_bytes("presets.json", b"[]\n")
        write = server.write_data
        def fail_route(name, data):
            if name == "routes.json":
                raise PermissionError
            write(name, data)
        with patch.object(server, "write_data", side_effect=fail_route), self.assertRaises(HTTPError) as err:
            self.api("/api/share/import", dict(code=code))
        self.assertEqual(err.exception.code, 500)
        self.assertEqual((server.DATA_DIR / "presets.json").read_bytes(), b"[]\n")

    @staticmethod
    def raw():
        return dict(connected=True, begin_ts=123, round=2, phase=1, sect_id=1, career_id=1,
                    replace_chance=2, hand_cards=[dict(id=1, name="云剑·游龙"), dict(id=2, name="剑挡")],
                    counts=[[1, 8], [2, 8], [3, 8]],
                    pool_catalog=[dict(id=1, name="云剑•游龙", phase=1, deck="sect"),
                                  dict(id=2, name="剑挡", phase=1, deck="sect"),
                                  dict(id=3, name="地灵丹", phase=1, deck="side")])

    def test_torn_raw_retry_and_cache(self):
        raw = self.raw()
        server.write_data("live_raw.json", raw)
        live = self.api("/api/live")
        read = server.read_data
        def busy(name, default):
            if name == "live_raw.json":
                raise PermissionError
            return read(name, default)
        with patch.object(server, "read_data", side_effect=busy) as reader, patch.object(server.time, "sleep") as delay:
            self.assertEqual(self.api("/api/live"), live)
            self.assertEqual(reader.call_count, 2)
            delay.assert_called_once_with(.02)
        server.write_bytes("live_raw.json", b'{"connected":tru')
        self.assertEqual(self.api("/api/live"), live)
        raw["round"] = 3
        with patch.object(server, "read_data", side_effect=[PermissionError(), raw, []]):
            self.assertEqual(self.api("/api/live")["round"], 3)
        server.write_data("live_raw.json", {"connected": False, "mod_disabled": True})
        self.assertFalse(self.api("/api/live")["connected"])
        server.write_data("live_raw.json", raw)
        self.assertTrue(self.api("/api/live")["connected"])

    def test_side_switch_keeps_mass_across_breakthrough(self):
        raw = self.raw()
        process = lambda: server.LIVE_ENGINE.process(raw, [], server.card_key)[0]
        process()
        raw["counts"][2][1] = 6
        process()
        self.assertEqual(server.LIVE_ENGINE.side.front_removed, {3: 2})
        raw.update(career_id=2, counts=[[4, 5], [3, 0]],
                   extra_meta=[dict(id=3, name="地灵丹", deck="side", phase=1)])
        raw["pool_catalog"][2] = dict(id=4, name="符", phase=1, deck="side")
        raw["pool_catalog"].append(dict(id=5, name="符二", phase=2, deck="side"))
        switched = process()
        self.assertEqual(switched["side_cumulative"], 16)
        self.assertEqual(switched["side_remaining"], 5)
        self.assertEqual(switched["side_select_prob"], .5)
        self.assertFalse(server.LIVE_ENGINE.side._ghosts)
        self.assertFalse(server.LIVE_ENGINE.side.front_removed)
        raw.update(phase=2, counts=[[4, 5], [5, 7]])
        self.assertEqual(process()["side_cumulative"], 24)
        raw.update(phase=5, career_id=3, counts=[])
        raw["pool_catalog"] += [dict(id=p+10, name=str(p), phase=p, deck="side") for p in [3,4,5]]
        self.assertEqual(process()["side_cumulative"], 38)
        self.assertEqual(server.LIVE_ENGINE.side.remaining, {14: 8, 15: 6})

    def test_refunded_free_and_paid_exchange_removals(self):
        for chance, cid, drop, front in [(3,1,3,True), (2,1,3,True), (5,3,2,True),
                                         (2,1,2,False), (1,1,2,True)]:
            with self.subTest(chance=chance, cid=cid, drop=drop):
                eng = server.LiveSessionEngine()
                raw = self.raw()
                eng.process(raw, [], server.card_key)
                raw["counts"][cid-1][1] -= drop
                raw["counts"][1][1] -= 1
                raw["replace_chance"] = chance
                result = eng.process(raw, [], server.card_key)[0]
                deck = eng.side if cid == 3 else eng.sect
                self.assertEqual(deck.front_removed, {cid: drop} if front else {})
                self.assertEqual(result["is_first_exchange"], not front)
                self.assertNotIn(2, eng.sect.front_removed)
                self.assertAlmostEqual(sum(r["order_prob"] for r in result["card_probs"]), 1)
        eng = server.LiveSessionEngine()
        raw = self.raw()
        eng.process(raw, [], server.card_key)
        raw.update(round=3, counts=[[1, 5], [3, 6]])
        self.assertTrue(eng.process(raw, [], server.card_key)[0]["is_first_exchange"])
        self.assertFalse(eng.sect.front_removed or eng.side.front_removed)

    def test_exhausted_card_is_only_a_fallback(self):
        raw = self.raw()
        raw["counts"] = [[1, 0], [2, 7], [3, 8]]
        server.write_data("live_targets.json", ["地灵丹"])
        for remaining, expected in [(7, 2), (0, 1), (6, 2)]:
            raw["counts"][1][1] = remaining
            server.write_data("live_raw.json", raw)
            live = self.api("/api/live")
            self.assertEqual(live["recommended_id"], expected)
            self.assertEqual(server.read_data("live_reco.txt", 0), expected)

    def test_practice_refund_without_pool_penalty(self):
        raw = self.raw()
        raw["hand_cards"].append(dict(id=8, name="练笔"))
        eng = server.LIVE_ENGINE
        eng.process(raw, [], server.card_key)
        raw["hand_cards"].pop()
        raw["replace_chance"] += 1
        raw["counts"][0][1] -= 1
        live = eng.process(raw, [], server.card_key)[0]
        self.assertFalse(live["is_first_exchange"])
        self.assertFalse(eng.sect.front_removed or eng.side.front_removed)

    def test_sparse_phase_five_alias_and_empty_inputs(self):
        eng = server.LiveSessionEngine()
        raw = self.raw()
        raw["pool_catalog"].extend([None, {}, dict(id=4, name="终", phase=5, deck="sect")])
        raw.update(phase=5, counts=[[3, 0], [], None], hand_cards=raw["hand_cards"]+[None, {}, dict(id=2)])
        process = lambda: eng.process(raw, ["云剑·游龙"], server.card_key)[0]
        live = process()
        self.assertEqual(live["recommended_id"], 2)
        self.assertEqual(eng.sect.remaining[4], 6)
        self.assertEqual([r["out_id"] for r in live["hand_advice"]], [2])
        raw.update(counts=[], replace_chance=0)
        self.assertEqual(process()["recommended_id"], 0)
        self.assertEqual(process()["side_remaining"], 0)
        self.assertFalse(process()["hand_advice"])
        raw.update(hand_cards=[], replace_chance=1)
        self.assertFalse(process()["hand_advice"])
        raw.update(begin_ts=999, pool_catalog=None, counts=None, hand_cards=None)
        empty = process()
        self.assertEqual((empty["sect_select_prob"], empty["side_select_prob"]), (0, 0))
        self.assertEqual(empty["recommended_id"], 0)

    def test_numeric_targets_export_by_name(self):
        server.write_data("live_raw.json", self.raw())
        self.api("/api/live-targets", [1, 2])
        code = self.api("/api/share/export", dict(scope="targets", name="编号"))["code"]
        result = self.api("/api/share/import", dict(code=code))
        self.assertEqual(result["presets"][0]["cards"], ["云剑•游龙", "剑挡"])
        self.assertEqual(self.api("/api/live-targets"), [1, 2])


@unittest.skipUnless(sys.platform == "win32", "Windows overlay")
class WindowBehavior(unittest.TestCase):
    def setUp(self):
        import overlay
        self.overlay = overlay
        folder = self.enterContext(TemporaryDirectory())
        self.enterContext(patch.object(server, "DATA_DIR", Path(folder)))

    def test_owner_exit_signals_independent_of_event(self):
        app = self.overlay
        for name in ("live_raw.json", "live_state.json"):
            server.write_bytes("live_raw.json", b"{")
            server.write_data(name, dict(connected=False, mod_disabled=True))
            api, stopped = Mock(), Mock()
            stopped.wait.side_effect = [False, AssertionError("did not close")]
            stopped.is_set.return_value = False
            with patch.object(app, "stop_event", return_value=None), patch.object(app, "wait", return_value=258):
                app.watch_owner(api, 1, 2, stopped)
            api.close_window.assert_called_once_with()

    def test_dock_scaled_negative_origin(self):
        app = self.overlay
        def dpi(_, mode, x, y):
            x._obj.value = y._obj.value = 144
            return 0
        with patch.object(app, "monitor_dpi", side_effect=dpi):
            self.assertEqual(app.monitor_scale(100, 1), 1.5)
        work = app.wt.RECT(-2560, -1440, 0, -40)
        game = app.wt.RECT(-2300, -1200, -200, -100)
        self.assertEqual(app.dock_rect(game, work, "right", 1.5), (-534, -1200, 534, 1100))
        self.assertEqual(app.dock_rect(game, work, "left", 1.5), (-2560, -1200, 534, 1100))

    def test_webview_menu_input_and_capture(self):
        app = self.overlay
        with patch.object(app, "user32") as win, patch.object(app, "window_pid", side_effect=lambda h: h):
            win.GetForegroundWindow.return_value = 2
            self.assertTrue(app.foreground_owned(1, 2))
            win.GetForegroundWindow.return_value = 3
            win.GetAncestor.return_value = 2
            self.assertTrue(app.foreground_owned(1, 2))
            win.GetAncestor.return_value = 3
            win.GetGUIThreadInfo.return_value = False
            self.assertFalse(app.foreground_owned(1, 2))
            for field in ("capture", "menu", "move", "focus"):
                def fill(_, ptr):
                    setattr(ptr._obj, field, 2)
                    return True
                win.GetGUIThreadInfo.side_effect = fill
                self.assertTrue(app.foreground_owned(1, 2))

    def test_debounce_focus_handoff_and_restore(self):
        app = self.overlay
        stopped, api = Mock(), Mock()
        stopped.wait.side_effect = [False] * 7 + [True]
        with (patch.object(app, "user32") as win,
              patch.object(app, "monitor_dpi", return_value=-1),
              patch.object(app, "find_game", return_value=(1, app.wt.RECT(0,0,800,600))),
              patch.object(app, "foreground_owned", side_effect=[False, False, True, False, False, False, True]),
              patch.object(app.time, "monotonic", side_effect=[0, .2, .3, .5, .6])):
            win.GetDpiForWindow.return_value = 96
            app.follow_window(api, 1, stopped)
            self.assertEqual([c.args[1] for c in win.ShowWindow.call_args_list],
                             [app.SW_HIDE, app.SW_SHOWNOACTIVATE])
