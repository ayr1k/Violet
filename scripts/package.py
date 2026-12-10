from io import BytesIO
from pathlib import Path
import json,zipfile,hashlib,subprocess
dist=Path("dist")
dist.mkdir(exist_ok=True)
target=dist/"Violet-1.1.3-windows-x64.zip"
deps=json.loads(subprocess.check_output(['cargo','metadata','--offline','--locked','--filter-platform','x86_64-pc-windows-msvc','--format-version','1']))
licenses=[]
for p in deps['packages']:
    if p['name']=='violet':continue
    root=Path(p['manifest_path']).parent
    licenses.append(p["name"]+" "+p["version"]+"  "+str(p['license']))
    for item in root.glob('LICENSE*'):
        if item.is_file(): licenses.append(item.read_text(encoding='utf8'))
files={p.name:p.read_bytes() for p in map(Path,['target/release/violet.exe','target/release/VioletDesktop.exe','target/release/VioletClassic.exe','README.md','USER-GUIDE.md','VALIDATION.md','LICENSE'])}
skill = Path("skills/run-violet")
skill_files = [skill / "SKILL.md", skill / "agents/openai.yaml", *sorted((skill / "references").glob("*.md"))]
skill_buffer = BytesIO()
with zipfile.ZipFile(skill_buffer, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as skill_zip:
    for source in skill_files:
        skill_zip.writestr(source.relative_to(skill.parent).as_posix(), source.read_bytes())
    skill_zip.writestr("run-violet/LICENSE", files["LICENSE"])
skill_payload = skill_buffer.getvalue()
(dist / "Violet-1.1.3-run-violet-skill.zip").write_bytes(skill_payload)
files["examples/run-violet.zip"] = skill_payload
files['portable.flag']=b'Violet'
files['prepare-local.ps1']=Path('scripts/prepare-local.ps1').read_bytes()
files['examples/live-check.ps1']=Path('examples/live-check.ps1').read_bytes()
files['examples/android-check.ps1']=Path('examples/android-check.ps1').read_bytes()
files['examples/alpine-check.ps1']=Path('examples/alpine-check.ps1').read_bytes()
files['examples/violet-clipboard.py']=Path('examples/violet-clipboard.py').read_bytes()
for example in ['verify-local.ps1','linux-network-check.ps1','display-benchmark.py','violet_harness.py','android-demo.json','android-launch.json','alpine-demo.json','managed-check.ps1','ai-mcp.toml','ai-task-check.py']:
    files['examples/'+example]=Path('examples',example).read_bytes()
files['examples/mcp.json']=Path('examples/mcp.json').read_bytes()
files['examples/smoke.ps1']=Path('examples/smoke.ps1').read_bytes()
files['THIRD-PARTY.txt']='\n\n'.join(licenses).encode()
files['SHA256SUMS.txt']=''.join(hashlib.sha256(b).hexdigest()+'  '+n+'\n' for n,b in files.items()).encode()
with zipfile.ZipFile(target,'w',zipfile.ZIP_DEFLATED,compresslevel=9) as z:
    for n,b in files.items():z.writestr(n,b)
with zipfile.ZipFile(target)as z:
    assert z.testzip()==None
    print('Verified ZIP integrity')
print(target.stat().st_size,hashlib.sha256(target.read_bytes()).hexdigest())
