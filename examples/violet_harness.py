"""Small stdio MCP client + repeatable test runner. Python 3.10+, standard library.
Use only with a trusted scenario on a dedicated test instance. Guest commands
can modify data. No host shell is used. This runner never force-stops a guest.
"""
import argparse
from concurrent.futures import ThreadPoolExecutor
import re
import uuid
from contextlib import contextmanager
import threading
from xml.etree import ElementTree as ET
import json
import os
from pathlib import Path
import subprocess
import sys
import time

class Violet:
    def __init__(self, exe, name):
        if not re.fullmatch(r'[a-z0-9_-]{1,40}',name):
            raise ValueError('Expected a single canonical instance name')
        self.name = name
        self.number = 0
        self.proc = subprocess.Popen(
            [str(Path(exe).resolve(strict=True)), 'mcp'], stdin=subprocess.PIPE,
            stdout=subprocess.PIPE, text=True, encoding='utf-8', bufsize=1,
            env=dict(os.environ, VIOLET_EXEC=name),
            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        try:
            self.rpc('initialize', {'protocolVersion':'2025-06-18','capabilities':{},
                      'clientInfo':{'name':'violet-harness','version':'1.0.0'}})
            self.proc.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n')
            self.tools = {t['name'] for t in self.rpc('tools/list', {})['tools']}
        except Exception:
            self.close()
            raise

    def rpc(self, method, params):
        self.number += 1
        request = {'jsonrpc':'2.0','id':self.number,'method':method,'params':params}
        self.proc.stdin.write(json.dumps(request,ensure_ascii=False)+'\n')
        self.proc.stdin.flush()
        raw = self.proc.stdout.readline()
        if not raw:
            raise RuntimeError('Violet MCP closed the pipe')
        reply = json.loads(raw)
        if 'error' in reply or reply.get('id') != self.number:
            raise RuntimeError(reply.get('error', 'Unexpected response id'))
        return reply['result']

    def call(self, tool, **fields):
        if tool not in self.tools:
            raise ValueError('Tool unavailable: '+tool)
        if tool != 'inventory':
            fields['name'] = self.name
        reply = self.rpc('tools/call', {'name':tool, 'arguments':fields})
        if reply.get('isError'):
            raise RuntimeError(reply['content'][0]['text'])
        return reply['structuredContent']

    def profile(self):
        return self.call('inventory')['instances'][self.name]

    def close(self):
        try:
            self.proc.stdin.close()
        except BrokenPipeError:
            pass
        try:
            self.proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            self.proc.kill()
            self.proc.wait()
        self.proc.stdout.close()

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()

# Scenarios cannot change the target, lifecycle, mounts or network settings.
STEPS = set("""android_status android_info android_ui android_click android_find
android_wait_for android_set_text android_text android_key android_swipe android_display
app_foreground app_wait app_catalog app_list app_info app_start app_stop apk_install apk_install_set guest_exec guest_files
guest_pull guest_push guest_key guest_tap instance_screen instance_stats""".split())

_print_lock = threading.Lock()

def record(**fields):
    with _print_lock:
        print(json.dumps(fields,ensure_ascii=False),flush=True)

def validate(steps):
    if not isinstance(steps,list) or not 1 <= len(steps) <= 200:
        raise ValueError('Expected 1..200 steps')
    for step in steps:
        if not isinstance(step,dict) or step.get('tool') not in STEPS:
            raise ValueError('Unsupported scenario step')
        if set(step)-{'tool','args','expect','contains'} or not isinstance(step.get('args',{}),dict):
            raise ValueError('Invalid scenario fields')
        if 'name' in step.get('args',{}) or not isinstance(step.get('expect',{}),dict):
            raise ValueError('Guest is selected by --instance. Assertions must be objects.')
        if 'contains' in step and not isinstance(step['contains'],str):
            raise ValueError('contains must be a string')

def run(vm, steps, keep=False, capture=False, emit=record, disk_id=None):
    validate(steps)
    profile = vm.profile()
    if not (profile.get('alpine') or (profile['kind']=='android' and profile['disks'])):
        raise ValueError('Select managed Alpine or persistent Android')
    current = profile.get('run')
    if current and current.get('paused'):
        raise RuntimeError('Guest is paused')
    owned = None
    try:
        if current and disk_id:
            raise RuntimeError('Refusing to reuse a running sandbox')
        if not current:
            guard={'if_disk_id':disk_id} if disk_id else {}
            owned = vm.call('instance_start',display='embedded',**guard)['launched']
        ready = vm.call('guest_wait',timeout=150)
        emit(event='ready', started_here=bool(owned), **ready)
        for index, step in enumerate(steps,1):
            tool = step['tool']
            start = time.monotonic()
            try:
                result = vm.call(tool, **step.get('args',{}))
                expected = dict(step.get('expect',{}))
                if 'code' in result:
                    expected.setdefault('code',0)
                for key,value in expected.items():
                    if key not in result or result[key]!=value:
                        raise AssertionError(f'Unexpected {key}, expected {value!r}')
                if 'contains' in step and step['contains'] not in result.get('stdout',''):
                    raise AssertionError('stdout assertion failed')
                emit(step=index,tool=tool,ok=True,ms=round((time.monotonic()-start)*1000),result=result)
            except Exception as e:
                failure = dict(step=index,tool=tool,ok=False,error=str(e))
                if capture:
                    try:
                        failure['screen']=vm.call('instance_screen')['path']
                    except Exception as shot:
                        failure['screen_error']=str(shot)
                emit(**failure)
                raise
    finally:
        if owned and not keep:
            live = vm.profile().get('run')
            if live and live['born']==owned['born'] and live['pid']==owned['pid']:
                vm.call('instance_stop',if_birth=str(owned['born']))
                for _ in range(60):
                    live=vm.profile().get('run')
                    if not live or live['born']!=owned['born'] or live['pid']!=owned['pid']:
                        break
                    time.sleep(.5)
                else:
                    raise RuntimeError('Shutdown still pending')
                emit(event='shutdown',instance=vm.name)


def local(exe, tool, **fields):
    result=subprocess.run([str(exe.resolve(strict=True)),tool,'--json-stdin'],
        input=json.dumps(fields),text=True,encoding='utf-8',capture_output=True,
        creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
    if result.returncode:
        raise RuntimeError(result.stderr.strip())
    return json.loads(result.stdout)

@contextmanager
def target(args, name, emit):
    if not args.checkpoint:
        yield name,None
        return
    guest='test-'+uuid.uuid4().hex
    disk_id=local(args.exe,'checkpoint_restore',checkpoint=args.checkpoint,target=guest)['disk_id']
    failed=True
    try:
        emit(event='restored',guest=guest)
        yield guest,disk_id
        failed=False
    finally:
        # Only this run's random target and exact disk ID are eligible.
        # A running or replaced instance is preserved by the Rust store.
        if failed and args.preserve_failures:
            emit(event='preserved',guest=guest)
        else:
            try:
                local(args.exe,'instance_remove',name=guest,confirm=guest,if_disk_id=disk_id)
                emit(event='removed',guest=guest)
            except Exception:
                emit(event='cleanup_pending',guest=guest)
                raise

def batch(args, scenario):
    """One scoped MCP process per attempt, never overlap attempts on the same VM."""
    validate(scenario)
    if args.checkpoint:
        if args.keep or not 1<=args.copies<=8:
            raise ValueError('Checkpoint mode requires 1..8 copies and does not support --keep')
        names=['sandbox-'+str(k+1) for k in range(args.copies)]
    else:
        if args.copies!=1 or args.preserve_failures:
            raise ValueError('--copies and --preserve-failures require --checkpoint')
        names = [n.lower() for n in args.instance]
    if (not 1 <= len(names) <= 32 or len(set(names))!=len(names)
        or any(not re.fullmatch(r'[a-z0-9_-]{1,40}',n) for n in names)):
        raise ValueError('Expected 1..32 distinct instance names')
    if not 1 <= args.repeat <= 100 or not 1 <= args.jobs <= 8:
        raise ValueError('Expected 1..100 repeats and 1..8 workers')
    if args.report:
        args.report.mkdir(parents=True,exist_ok=False)
    def worker(name):
        results=[]
        for attempt in range(1,args.repeat+1):
            begin=time.monotonic()
            summary=dict(instance=name,attempt=attempt,ok=True,steps=[])
            def emit(**event):
                event.update(instance=name,attempt=attempt)
                if 'step' in event:
                    summary['steps'].append({k:v for k,v in event.items()
                        if k in ('step','tool','ok','ms','screen')})
                if args.quiet:
                    for key in ('result','error','screen_error'):
                        event.pop(key,None)
                record(**event)
            try:
                with target(args,name,emit) as (guest,disk_id):
                    with Violet(args.exe,guest) as client:
                        run(client,scenario,args.keep,args.capture_failures,emit,disk_id)
            except Exception as e:
                summary['ok']=False
                summary['error_type']=type(e).__name__
                emit(event='failed',error=type(e).__name__ if args.quiet else str(e))
            summary['ms']=round((time.monotonic()-begin)*1000)
            results.append(summary)
            emit(event='finished',ok=summary['ok'],ms=summary['ms'])
            # Avoid automatically replaying a potentially mutating failed scenario.
            if not summary['ok']:
                break
        return results
    with ThreadPoolExecutor(max_workers=min(args.jobs,len(names))) as pool:
        cases=[case for row in pool.map(worker,names) for case in row]
    failures=sum(not c['ok'] for c in cases)
    data=dict(planned=len(names)*args.repeat,completed=len(cases),failures=failures,cases=cases)
    if args.report:
        (args.report/'results.json').write_text(json.dumps(data,ensure_ascii=False,indent=2),encoding='utf8')
        suite=ET.Element('testsuite',name='Violet',tests=str(len(cases)),failures=str(failures))
        for case in cases:
            node=ET.SubElement(suite,'testcase',classname=case['instance'],
                               name='attempt-'+str(case['attempt']),time=str(case['ms']/1000))
            if not case['ok']:
                ET.SubElement(node,'failure',message=case['error_type'])
        ET.ElementTree(suite).write(args.report/'junit.xml',encoding='utf-8',xml_declaration=True)
    record(event='summary',planned=data['planned'],completed=len(cases),failures=failures)
    return failures==0

if __name__=='__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--exe',type=Path,default=Path(__file__).resolve().parents[1]/'violet.exe')
    group=parser.add_mutually_exclusive_group(required=True)
    group.add_argument('--instance',action='append',help='repeat for different guests')
    group.add_argument('--checkpoint',help='restore a fresh private clone per test, then remove it')
    parser.add_argument('--copies',default=1,type=int,help='checkpoint copies (1..8)')
    parser.add_argument('--preserve-failures',action='store_true',help='retain failed checkpoint clones')
    parser.add_argument('--jobs',default=1,type=int,help='concurrent guests (1..8)')
    parser.add_argument('--repeat',default=1,type=int,help='repeat successful runs per guest (1..100)')
    parser.add_argument('--report',type=Path,help='new directory for JSON and JUnit summaries')
    parser.add_argument('--quiet',action='store_true',help='omit tool outputs and error text')
    parser.add_argument('--keep',action='store_true',help='leave a newly started guest running')
    parser.add_argument('--capture-failures',action='store_true',help='save a guest screenshot on failure')
    parser.add_argument('scenario',type=Path)
    args=parser.parse_args()
    try:
        scenario=json.loads(args.scenario.read_text(encoding='utf-8-sig'))
        if not batch(args,scenario):
            sys.exit(1)
    except Exception as error:
        record(event='failed',error=type(error).__name__ if args.quiet else str(error))
        sys.exit(1)
