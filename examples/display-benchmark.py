"""Measure continuous VirGL transport on a dedicated, embedded Android instance.

Close its viewer first. --animate explicitly toggles Android overview and Home.
Frames are counted in memory only. This does not measure application FPS.
"""
import argparse
import json
import os
from pathlib import Path
import subprocess
import threading
import time
import re

def bench(exe,name,seconds,animate):
    if not re.fullmatch('[a-z0-9_-]{1,40}',name) or not 2<=seconds<=600:
        raise ValueError('Specify one instance and 2..600 seconds')
    env=dict(os.environ,VIOLET_EXEC=name)
    def call(op,*opts):
        a=[] if op=='inventory' else ['--name',name]
        result=subprocess.run([exe,op,*a,*opts],env=env,capture_output=True,
                              encoding='utf8',timeout=30)
        if result.returncode:
            raise RuntimeError(result.stderr)
        return json.loads(result.stdout)
    profile=call('inventory')['instances'][name]
    if not (profile.get('gpu') and profile.get('run') and profile['run']['embedded'] and not profile['run']['paused']):
        raise ValueError('Start a VirGL instance in embedded mode, then disconnect the viewer')
    gpu=call('android_info')['graphics']
    stamps=[]
    first=threading.Event()
    stream=subprocess.Popen([exe,'viewer',name],env=env,stdin=subprocess.PIPE,stdout=subprocess.PIPE)
    def consume():
        frame=bytearray(1280*800*3)
        while stream.stdout.readinto(frame)==len(frame):
            stamps.append(time.monotonic())
            first.set()
    reader=threading.Thread(target=consume,daemon=True)
    reader.start()
    try:
        stream.stdin.write(b'\x03')
        stream.stdin.flush()
        if not first.wait(15):
            raise TimeoutError('No first frame. Close other viewers and wait for guest readiness.')
        start=time.monotonic()
        cycles=0
        while time.monotonic()-start<seconds:
            if stream.poll() is not None:
                raise RuntimeError('Display stream disconnected')
            if animate:
                call('android_key','--key','recent' if cycles%2==0 else 'home')
            cycles+=1
            time.sleep(.65)
        end=time.monotonic()
        if animate and cycles%2:
            call('android_key','--key','home')
        count=sum(start<=s<end for s in stamps)
        return dict(graphics=gpu,transport='1280x800 RGB24',activity='overview/home' if animate else 'manual',
                    seconds=round(end-start,2),frames=count,transport_fps=round(count/(end-start),2),
                    max_gap_ms=round(max((b-a for a,b in zip(stamps,stamps[1:])),default=0)*1000))
    finally:
        stream.kill()
        stream.wait(timeout=5)
        reader.join(3)
        stream.stdin.close()
        stream.stdout.close()

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--exe',type=Path,default=Path(__file__).resolve().parents[1]/'violet.exe')
    p.add_argument('--instance',required=True)
    p.add_argument('--seconds',type=int,default=10)
    p.add_argument('--animate',action='store_true',help='switch between overview and Home on a test VM')
    args=p.parse_args()
    print(json.dumps(bench(str(args.exe.resolve(strict=True)),args.instance,args.seconds,args.animate)))
