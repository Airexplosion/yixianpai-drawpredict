"""HTTP black-box tests. The Python reference runs only in the test process."""
import ctypes
import json
import os
from pathlib import Path
import random
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.request import Request, urlopen

MOD = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(MOD.parent), str(MOD.parent / "tests")]
import server
from test_overlay import OverlayHttp


class Native(OverlayHttp):
    def setUp(self):
        self.folder = Path(self.enterContext(tempfile.TemporaryDirectory(prefix="玉简 ")))
        self.enterContext(patch.object(server, "DATA_DIR", self.folder))
        self.enterContext(patch.object(server, "LIVE_ENGINE", server.LiveSessionEngine()))
        self.enterContext(patch.object(server, "LAST_RECO_WRITTEN", [None]))
        server.write_data("presets.json", [])
        pid = os.getpid()
        if self._testMethodName == "test_parent_exit":
            self.owner = subprocess.Popen([sys.executable, "-c", "input()"], stdin=subprocess.PIPE)
            self.addCleanup(self.owner.wait, 3)
            self.addCleanup(self.owner.stdin.close)
            pid = self.owner.pid
        self.host = subprocess.Popen([MOD/"native/YxDrawOverlayHost.exe", "--headless", "--port", "0",
                                      "--data-dir", self.folder, "--parent-pid", str(pid), "--mod-dir", MOD],
                                     stdout=subprocess.PIPE)
        self.addCleanup(self.shutdown, pid)
        self.url = self.host.stdout.readline().decode().strip().rstrip("/")
        self.assertRegex(self.url, r"^http://127\.0\.0\.1:\d+$")

    def shutdown(self, pid):
        if self.host.poll() is None:
            kernel = ctypes.WinDLL("kernel32")
            kernel.OpenEventW.restype = ctypes.c_void_p
            handle = ctypes.c_void_p(kernel.OpenEventW(2, False, rf"Local\YxDrawPredictStop-{pid}-{self.host.pid}"))
            if handle:
                kernel.SetEvent(handle)
                kernel.CloseHandle(handle)
        self.host.stdout.close()
        self.assertEqual(self.host.wait(timeout=3), 0)

    def test_parent_exit(self):
        self.owner.stdin.write(b"\n")
        self.owner.stdin.close()
        self.assertEqual(self.host.wait(timeout=3), 0)

    def test_disable(self):
        server.write_data("live_raw.json", dict(connected=False, mod_disabled=True))
        self.assertEqual(self.host.wait(timeout=3), 0)

    def test_oversize(self):
        for path, size in [("share/import",196609), ("routes",2097152), ("live-targets",65537)]:
            with self.assertRaises(HTTPError) as caught:
                urlopen(Request(self.url+"/api/"+path, data=b"x"*size),timeout=5)
            err = caught.exception
            self.assertEqual(err.code,400)
            self.assertEqual(err.headers["Connection"],"close")
            self.assertIn("error",json.load(err))
            self.assertFalse(self.api("/api/live")["connected"])

    def test_rollback(self):
        self.seed_share()
        code = self.api("/api/share/export", {"scope":"all"})["code"]
        server.write_bytes("presets.json", b"[]\n")
        with (self.folder/"routes.json").open("rb"), self.assertRaises(HTTPError) as caught:
            self.api("/api/share/import", {"code":code})
        self.assertEqual(caught.exception.code,500)
        self.assertEqual((self.folder/"presets.json").read_bytes(), b"[]\n")

    def test_share_round_trip(self):
        self.seed_share()
        for scope,name in [("all",""),("route","云剑"),("preset","甲"),("targets","星标😀")]:
            args = dict(scope=scope,name=name,sect="heptastar")
            exported = self.api("/api/share/export",args)
            ref = server.export_share(args)
            self.assertEqual(server.decode_share(exported["code"]), server.decode_share(ref["code"]))
            self.assertEqual(exported,ref)
            result = self.api("/api/share/import",dict(code=ref["code"]))
            self.assertEqual(result["imported_presets"],ref["preset_count"])
            self.assertEqual(result["imported_routes"],ref["route_count"])
        self.assertTrue(result["routes"]["enabled"])

    def test_catalog(self):
        self.assertEqual(self.api("/api/catalog"),server.current_catalog())
        rows = [dict(id=i,name="卡"+str(i),phase=i%5+1,deck="sect" if i<16 else "side",
                     group=i%(4 if i<16 else 7)+1) for i in reversed(range(44))]
        server.write_bytes("season_catalog.json",json.dumps(rows).encode("utf-8-sig"))
        self.assertTrue(self.api("/api/catalog")["season_live"])
        self.assertEqual(self.api("/api/catalog"),server.current_catalog())
        rows[0]["phase"]=6
        server.write_data("season_catalog.json",rows)
        self.assertEqual(self.api("/api/catalog"),server.current_catalog())

    def test_torn(self):
        raw = self.raw()
        server.write_data("live_raw.json",raw)
        good = self.api("/api/live")
        self.assertTrue(good["connected"])
        for bad in [b'{"connected":tru',b'null',b'{"connected":true,"counts":"bad"}',b'{"connected":1}']:
            server.write_bytes("live_raw.json",bad)
            self.assertEqual(self.api("/api/live"),good)
        server.write_data("live_raw.json",dict(raw,round=11))
        self.assertEqual(self.api("/api/live")["round"],11)

    def test_planning(self):
        raw = self.raw()
        raw["hand_cards"].append(raw["hand_cards"][0])
        raw["pool_catalog"].append(dict(id=4,name="万法归灵剑",phase=5,deck="sect"))
        server.write_data("live_raw.json",raw)
        self.assertFalse(self.api("/api/overlay")["planning"])
        self.api("/api/live-targets",["云剑•游龙*2", 2, "地灵丹*3"])
        self.api("/api/planning",dict(enabled=True))
        path = self.folder/"live_plan.txt"

        def wait_for(ack):
            lines = []
            for _ in range(100):
                try:
                    lines = path.read_text(encoding="utf8").splitlines()
                    if lines[1:2] == [str(ack)]:
                        return lines[0], set(lines[2:])
                except PermissionError:
                    pass  # Windows can deny a read during the host's atomic replace.
                time.sleep(.03)
            self.fail(f"Missing click acknowledgement {ack}: {lines}")

        token, marked = wait_for(0)
        self.assertEqual(marked, {"1","2","3"})
        # Two hand cards (one quota, one numeric target) and a locked learned sword.
        server.write_bytes("live_clicks.txt",f"{token}\n0\n1\n2\n4".encode())
        self.assertEqual(wait_for(3)[1], {"3","4"})
        self.assertEqual(self.api("/api/overlay")["active_targets"],["地灵丹*3","万法归灵剑"])
        # Re-sending unacknowledged clicks after a sidebar edit must not replay them.
        self.api("/api/plan-target",dict(id=2,name="剑挡",count=1))
        server.write_bytes("live_clicks.txt",f"{token}\n0\n1\n2\n4\n4".encode())
        self.assertEqual(wait_for(4)[1], {"2","3"})
        self.assertEqual(self.api("/api/live-targets"),["地灵丹*3","剑挡*1"])
        server.write_bytes("live_clicks.txt",f"{token}\n4\n1\n1".encode())
        self.assertEqual(wait_for(6)[1], {"2","3"})
        self.api("/api/planning",dict(enabled=False))
        self.assertEqual(path.read_text(),"")
        self.api("/api/planning",dict(enabled=True))
        self.assertNotEqual(wait_for(0)[0],token)
        server.write_data("live_raw.json",dict(raw,begin_ts=456))
        self.assertEqual(self.api("/api/overlay")["active_targets"],["地灵丹*3","剑挡*1"])
        self.assertTrue(wait_for(0)[0].startswith("456:"))
        server.write_data("live_raw.json",dict(connected=False))
        self.assertFalse(self.api("/api/overlay")["live"]["connected"])
        self.assertEqual(path.read_text(),"")

    def test_parity(self):
        rng = random.Random(934)
        engine = server.LiveSessionEngine()
        step = 0

        def compare(actual, expected, path=""):
            where = f"snapshot {step} {path}"
            if isinstance(expected,dict):
                self.assertEqual(actual.keys(),expected.keys(),where)
                for k,v in expected.items():
                    compare(actual[k],v,path+"."+k)
            elif isinstance(expected,list):
                self.assertEqual(len(actual),len(expected),where)
                for i,(a,b) in enumerate(zip(actual,expected)):
                    compare(a,b,path+f"[{i}]")
            elif isinstance(expected,float):
                self.assertAlmostEqual(actual,expected,delta=2e-13,msg=where)
            else:
                self.assertEqual(actual,expected,where)

        def check(raw, stars):
            nonlocal step
            step += 1
            server.write_data("live_targets.json",stars)
            server.write_data("live_raw.json",raw)
            state, reco = engine.process(raw,stars,server.card_key)
            expected = server.enrich_live(state)
            actual = self.api("/api/live")
            compare(actual,expected)
            self.assertEqual(int((self.folder/"live_reco.txt").read_text()),reco)
            self.assertNotIn(reco,state.get("targets",[]))

        raw = self.raw()
        raw["hand_cards"].append(dict(id=8,name="练笔"))
        check(raw,[])
        raw["hand_cards"].pop()
        raw["replace_chance"]+=1
        check(raw,["云剑•游龙"])
        for chances,cid,drop in [(3,1,3),(2,1,2),(5,3,2),(2,1,2),(1,3,2)]:
            raw["counts"][cid-1][1]-=drop
            raw["replace_chance"]=chances
            check(raw,[2])
        raw.update(career_id=2,counts=[[4,5],[3,0]],extra_meta=[dict(id=3,name="地灵丹",deck="side",phase=1)])
        raw["pool_catalog"][2]=dict(id=4,name="符",phase=1,deck="side")
        raw["pool_catalog"].append(dict(id=5,name="符二",phase=2,deck="side"))
        check(raw,[])
        raw.update(phase=2,counts=[[4,5],[5,7]])
        check(raw,[])
        raw.update(phase=5,career_id=3,counts=[])
        raw["pool_catalog"] += [dict(id=p+10,name=str(p),phase=p,deck="side") for p in [3,4,5]]
        check(raw,[])
        check({"connected":False},[])
        pool = [dict(id=i,name="金灵•巨鼎落" if i==1 else str(i),phase=1+(i-1)//6,
                     deck="side" if i%3==0 else "sect") for i in range(1,31)]
        raw = dict(connected=True,begin_ts=1234567890123,round=1,phase=1,sect_id=3,career_id=1,
                   replace_chance=3,pool_catalog=pool,hand_cards=[dict(id=i) for i in [1,2,3,4,5,5,6,7,9]])
        counts = {i:8 for i in range(1,31)}
        for i in range(125):
            if i%25==0:
                raw["phase"]=i//25+1
            if i%9==0:
                raw["round"]+=1
            if i in [45,83]:
                raw["career_id"]+=1
            if i==105:
                raw["sect_id"]=1
            if i==114:
                raw["begin_ts"]+=1
            if i==118:
                raw["round"]=1
            raw["replace_chance"]=rng.randrange(6)
            for _ in range(2):
                k=rng.randint(1,6*raw["phase"])
                counts[k]=max(0,min(12,counts[k]+rng.choice([-3,-2,-1,1,2,3])))
            raw["counts"]=[[k,v] for k,v in counts.items() if rng.random()>.07]
            check(raw,rng.choice([[],[1,3],["金灵·巨鼎"],[2,5,6,7,9]]))


if __name__ == "__main__":
    unittest.main()

