"""Run from anywhere after building. Only temporary test data is used."""
import ctypes as ct
import json
import os
from pathlib import Path
import sys
import tempfile
import time
import psutil

mod = Path(sys.argv[1]).resolve() if len(sys.argv)>1 else Path(__file__).resolve().parents[2]
dll = ct.CDLL(str(mod/'native/YxDrawOverlay.dll'))
dll.yxmod_free.argtypes = [ct.c_void_p]
dll.yxmod_free.restype = None

def call(name, obj):
    fn = getattr(dll, name)
    fn.argtypes, fn.restype = [ct.c_char_p], ct.c_void_p
    ptr = fn(json.dumps(obj).encode())
    try:
        value = json.loads(ct.string_at(ptr))
    finally:
        dll.yxmod_free(ptr)
    print(name, value,flush=True)
    assert value['ok']
    return value

def smoke(init):
    with tempfile.TemporaryDirectory(prefix='玉简 test ') as folder:
        os.environ['YXP_DRAW_DATA_DIR'] = folder
        def save(name,value):
            path = Path(folder,name)
            tmp = path.with_suffix('.tmp')
            tmp.write_text(json.dumps(value),encoding='utf-8')
            tmp.replace(path)
        if init:
            save('presets.json',[dict(name=str(i),sect='heptastar',cards=['牌'+str(i)]) for i in range(1,6)])
            save('routes.json',dict(enabled=True,active_route='自动',routes=[
                dict(name='自动',sect='',stages={str(i):str(i) for i in range(1,6)})]))
        call('yxmod_init', init)
        first = call('overlay_open', {})
        try:
            assert first['launched'] and first['dataDir']==folder
            again = call('overlay_open', {})
            assert again['already_running'] and again['dataDir']==folder
            toggled = call('overlay_toggle', {})
            assert toggled['toggled']
            host, = [p for p in psutil.Process().children() if p.name()=='YxDrawOverlayHost.exe']
            deadline = time.monotonic()+10
            profile = Path(folder,'webview2-userdata')
            while time.monotonic()<deadline and host.is_running():
                children = host.children(recursive=True)
                if profile.exists() and len(children)>=3:
                    break
                time.sleep(.1)
            time.sleep(1)
            assert host.is_running()
            children = host.children(recursive=True)
            print('host',host.pid,'children',[(p.pid,p.name()) for p in children])
            assert profile.exists() and any(p.name()=='msedgewebview2.exe' for p in children)
            assert any('renderer' in ' '.join(p.cmdline()) for p in children)
            if init:
                targets = Path(folder,'live_targets.json')
                for phase in range(1,6):
                    save('live_raw.json',dict(connected=True,phase=phase,begin_ts=99,sect_id=2,
                        replace_chance=3,hand_cards=[dict(id=1),dict(id=2)],
                        pool_catalog=[dict(id=i,name='牌'+str(i),deck='sect',phase=1) for i in range(1,6)]))
                    end = time.monotonic()+5
                    while time.monotonic()<end:
                        if targets.exists() and json.loads(targets.read_bytes())==['牌'+str(phase)]:
                            break
                        time.sleep(.08)
                    else:
                        raise AssertionError(('route did not apply', phase, list(Path(folder).iterdir())))
                print('WebView2 applied all five route stages')
        finally:
            start = time.monotonic()
            call('overlay_close', {})
        assert host.wait(3)==0
        _,alive = psutil.wait_procs(children,timeout=max(0,3-(time.monotonic()-start)))
        print('closed in %.3fs; orphan processes:'%(time.monotonic()-start),alive)
        assert not alive and time.monotonic()-start<3
        assert not (mod/'webview2-userdata').exists()

smoke({'modDir':str(mod)})
smoke({})

