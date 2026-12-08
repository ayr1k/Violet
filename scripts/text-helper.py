"""Build the tiny Android shell helper (DEX 035). No SDK, persistent app or input method.
Reproduce with python -B scripts/text-helper.py, then build Rust normally.
"""
from pathlib import Path
import base64
from assemble_dex import assemble

cls = 'Lorg/violet/SetText;'
obj, string, seq = 'Ljava/lang/Object;', 'Ljava/lang/String;', 'Ljava/lang/CharSequence;'
thread, looper, bundle = 'Landroid/os/HandlerThread;', 'Landroid/os/Looper;', 'Landroid/os/Bundle;'
conn, iface = 'Landroid/app/UiAutomationConnection;', 'Landroid/app/IUiAutomationConnection;'
ui = 'Landroid/app/UiAutomation;'
node = 'Landroid/view/accessibility/AccessibilityNodeInfo;'
sys = 'Ljava/lang/System;'
b64 = 'Landroid/util/Base64;'
key = 'ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE'
main = (cls, 'main', 'V', ('[' + string,))
methods = {main}
literals = set()
ops = []
branches = []

def call(op, owner, name, result, args, *regs):
    method = (owner, name, result, args)
    methods.add(method)
    ops.extend([op | len(regs) << 12, method, sum(r << (4*j) for j,r in enumerate(regs))])

def new(r, t):
    ops.extend([0x22 | r << 8, t])

def literal(r, s):
    literals.add(s)
    ops.extend([0x1a | r << 8, s])

def fail_if(r, nonzero=False):
    ops.append(0x0812 | ((len(branches)+1)<<12))  # actionable failure code
    branches.append(len(ops))
    ops.extend([(0x39 if nonzero else 0x38) | r << 8, 0])

# main(String[] argv) in v9. No task remains after the shell command exits.
new(0, thread)
literal(1, 'VioletText')
call(0x70, thread, '<init>', 'V', (string,), 0, 1)
call(0x6e, thread, 'start', 'V', (), 0)
call(0x6e, thread, 'getLooper', looper, (), 0)
ops += [0x10c]  # move-result-object v1
new(2, conn)
call(0x70, conn, '<init>', 'V', (), 2)
new(3, ui)
call(0x70, ui, '<init>', 'V', (looper, iface), 3, 1, 2)
call(0x6e, ui, 'connect', 'V', (), 3)
# UiAutomation can report a connected service before its first window is available.
ops += [0x0616, 350]  # const-wide/16 v6,350
call(0x71, 'Landroid/os/SystemClock;', 'sleep', 'V', ('J',), 6, 7)
ops += [0x1812, 0x1412]  # v8 = 1 (failed); v4 = FOCUS_INPUT
call(0x6e, ui, 'getRootInActiveWindow', node, (), 3)
ops += [0x20c]
fail_if(2)
call(0x6e, node, 'findFocus', node, ('I',), 2, 4)
ops += [0x20c]
fail_if(2)
for test in ['isEditable', 'isEnabled', 'isPassword']:
    call(0x6e, node, test, 'Z', (), 2)
    ops += [0x50a]
    fail_if(5, test == 'isPassword')
ops += [0x0412, 0x546, 0x409]  # v4=0; v5=argv[0]
call(0x71, b64, 'decode', '[B', (string,'I'), 5, 4)
ops += [0x50c]
new(6, string)
literal(7, 'UTF-8')
call(0x70, string, '<init>', 'V', ('[B',string), 6, 5, 7)
new(4, bundle)
call(0x70, bundle, '<init>', 'V', (), 4)
literal(5, key)
call(0x6e, bundle, 'putCharSequence', 'V', (string,seq), 4, 5, 6)
ops += [0x515, 0x20]  # const/high16 v5, ACTION_SET_TEXT
call(0x6e, node, 'performAction', 'Z', ('I',bundle), 2, 5, 4)
ops += [0x50a]
fail_if(5)
ops += [0x0812]  # v8 = 0
for loc in branches:
    ops[loc+1] = len(ops)-loc
call(0x6e, ui, 'disconnect', 'V', (), 3)
call(0x71, sys, 'exit', 'V', ('I',), 8)
ops += [0x0e]

dex = assemble(cls,main,methods,literals,ops)
(Path(__file__).resolve().parents[1]/'src/text-helper.b64').write_bytes(base64.b64encode(dex)+b'\n')
