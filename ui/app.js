'use strict';
const $=id=>document.getElementById(id), entries=Object.entries, keys=Object.keys;
const esc=s=>String(s).replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const nav=[['实例','INSTANCES','M4 4h16v12H4z M8 20h8m-4-4v4'],['存储','VOLUMES','M3 10l3-6h12l3 6v9H3z M3 11h18M7 15h1m3 0h1'],['运行环境','RUNTIME','M6 3v5m12-5v5M4 8h16v3a8 8 0 01-16 0zM12 19v3'],['自动化','AUTOMATION','M4 6l6 6-6 6m9 0h7']];
const icon=i=>`<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="${nav[i][2]}"/></svg>`;
const button=(act,title,name='',cls='')=>`<button type="button" data-action="${act}" data-name="${esc(name)}" class="${cls}">${title}</button>`;
const pill=(status,text)=>`<span class="chip state ${status?'good':''}"><i class="dot ${status?'green':''}"></i>${text}</span>`;
const pending=new Map();let seq=0, page=0, state, timer, submit, busy=false;
function rpc(op,args={}){return new Promise((resolve,reject)=>{
  const id=++seq;pending.set(id,{resolve,reject});window.ipc.postMessage(JSON.stringify({seq:id,op,args}));
})}
window.reply=({seq,data,error})=>{let p=pending.get(seq);if(p){pending.delete(seq);error?p.reject(Error(error)):p.resolve(data)}};
function toast(s){clearTimeout(timer);$('toast').textContent=s;$('toast').hidden=false;timer=setTimeout(()=>$('toast').hidden=true,5000)}
function size(n){if(n==null)return '未知';let u=0;while(n>=1024 && u<4){n/=1024;u++}return +(n.toFixed(2))+' '+['B','KiB','MiB','GiB','TiB'][u]}
function stats(pairs){return '<div class="stats">'+pairs.map(([k,v])=>`<div class="stat"><p>${k}</p><b>${v}</b></div>`).join('')+'</div>'}
function empty(vol){return `<section class="empty"><svg class="art" viewBox="0 0 160 100"><path fill="#f4f1ff" d="M1 73l80 26 78-26-78-26z"/><g stroke="#9d83f0" stroke-width="1.3" stroke-linejoin="round"><path fill="#e0d6ff" d="M27 49v13l53 21 53-21V49L80 29z"/><path fill="#faf9ff" d="M27 49l53 21 53-21-53-21z"/><path fill="#baa5ff" d="M27 28v12l53 21 53-21V28z"/><path fill="#eee8ff" d="M27 28l53 21 53-21L80 7z"/></g><path stroke="#714ade" stroke-width="3.6" stroke-linecap="round" d="M70 28h20m-10-5v10"/></svg><h2>${vol?'还没有虚拟磁盘':'创建第一个实例'}</h2><p>${vol?'新建独立数据盘，或为多个 Linux 实例配置只读共享盘。':'为 Linux 分配一块按需占用空间的系统盘，或接入本机已有的 Android 虚拟设备。'}</p>${button(vol?'volume':'create',vol?'创建磁盘':'新建实例','','primary')}</section>`}
function render(){
  const {instances:I,volumes:V,host:H,root}=state, machines=entries(I),vols=entries(V);
  const alloc=vols.some(([,v])=>v.allocated_bytes==null)?'未知':size(vols.reduce((n,[,v])=>n+v.allocated_bytes,0));
  $('nav').innerHTML=nav.map(([label],i)=>button('nav',icon(i)+label,i,i===page?'active':'')).join('');
  $('whp').innerHTML=`<i class="dot ${H.whp?'green':'amber'}"></i>WHP ${H.whp?'已就绪':'不可用'}`;
  $('heading').textContent=nav[page][0];$('kicker').textContent=nav[page][1];
  $('actions').innerHTML=button('refresh','刷新')+([button('create','＋ 新建实例','','primary'),button('volume','＋ 新建磁盘','','primary'),button('probe','运行硬件自检','','primary'),''][page]);
  let html='';
  if(page===0){
    html=stats([['全部实例',machines.length],['运行中',machines.filter(([,i])=>i.run).length],['虚拟磁盘',vols.length],['磁盘实际占用',alloc]]);
    if(!machines.length)html+=empty(false);
    else html+='<div class="caption">本机实例</div><div class="sheet">'+machines.map(([n,i])=>`<div class="item"><div class="symbol ${i.avd?'mint':''}">${icon(0)}</div><div class="grow"><h3>${esc(n)}</h3><p>${i.avd?'Android · '+esc(i.avd):'Linux'} · ${i.cpu} 核 · ${size(i.memory_mib*1048576)}</p>${i.avd?'':'<div class="stack">'+keys(i.disks).map(k=>'<span class="chip">'+esc(k)+'</span>').join('')+'</div>'}</div>${pill(i.run,i.run?'运行中':'已停止')}${button('details','管理',n)}${button(i.run?'stop':'start',i.run?'关机':'启动',n,'primary')}</div>`).join('')+'</div>';
    if(!H.qemu||!H.emulator)html+=`<section class="row"><div><h3>配置运行引擎</h3><p>${[!H.qemu?'QEMU':'',!H.emulator?'Android Emulator':''].filter(Boolean).join(' 和 ')} 尚未检测到。可以先创建实例和磁盘。</p></div>${button('nav','查看环境',2)}</section>`;
  }else if(page===1){
    html=stats([['磁盘数量',vols.length],['虚拟总容量',size(vols.reduce((n,[,v])=>n+v.size_gib,0)*1073741824)],['磁盘实际占用',alloc]]);
    html+=!vols.length?empty(true):'<div class="sheet">'+vols.map(([n,v])=>`<div class="item"><div class="symbol">${icon(1)}</div><div class="grow"><h3>${esc(n)}</h3><p>${({system:'系统盘',shared:'共享盘',data:'数据盘'})[v.kind]} · ${v.size_gib} GiB · 已用 ${size(v.allocated_bytes)}</p><div class="stack">${entries(v.attachments).map(([k,m])=>`<span class="chip">${esc(k)} · ${m}</span>`).join('')||'<p>未挂载</p>'}</div></div>${button('grow','扩容',n)}${v.kind==='system'?'':button('links','管理',n,'primary')}</div>`).join('')+'</div>';
    html+='<p>共享盘支持多个实例同时只读，写入时只能挂载到一个实例。扩容后需在客户系统内调整分区和文件系统。</p>';
  }else if(page===2){
    html='<section>'+[['Windows Hypervisor Platform',H.whp,'运行硬件自检可以验证虚拟 CPU。'],['QEMU · Linux',H.qemu,'VIOLET_QEMU → qemu-system-x86_64.exe'],['Android Emulator',H.emulator,'VIOLET_EMULATOR → emulator.exe'],['Android Debug Bridge',H.adb,'VIOLET_ADB → adb.exe']].map(([label,val,hint])=>`<div class="row"><div><h3>${label}</h3><p>${esc(typeof val==='string'?val:hint)}</p></div>${pill(val,val?'已检测':'未检测')}</div>`).join('')+'</section>';
    html+=`<section><h3>安装介质</h3><p>将 Linux ISO 文件放入以下目录，刷新后在实例管理中选择。</p><code>${esc(root)}\\images</code><p>已发现 ${state.images.length} 个 ISO，${H.avds.length} 个 Android 虚拟设备。修改环境变量后请重新启动 Violet。</p></section>`;
  }else{
    html=`<section><h3>连接 AI Harness</h3><p>使用标准输入输出连接 MCP，无需启动桌面端。将下方路径改成实际解压位置。</p><pre>${esc(JSON.stringify({mcpServers:{violet:{command:'C:\\Violet\\violet.exe',args:['mcp']}}},null,2))}</pre></section><section><h3>命令行</h3><p>在程序所在目录启动 PowerShell，读取当前状态或检查硬件。</p><code>.\\violet.exe inventory\n.\\violet.exe host_probe\n.\\violet.exe schema</code><p>MCP 默认禁用删除和客户机命令。仅向可信的本地客户端开放。</p></section>`;
  }
  $('content').innerHTML=html;
}
async function refresh(){state=await rpc('inventory');render()}
function dialog(title,fields,fn,label='确定'){
  $('problem').textContent='';$('dialog-title').textContent=title;$('fields').innerHTML=fields;
  submit=fn;$('submit').hidden=!fn;$('submit').textContent=label;$('submit').disabled=false;
  if(!$('modal').open)$('modal').showModal();
}
const input=(label,name,def='',numeric=false)=>`<label>${label}<input required name="${name}" ${numeric?'type="number" min="1"':'maxlength="96"'} value="${esc(def)}"></label>`;
const select=(label,name,list)=>`<label>${label}<select name="${name}" required>${list.map(([v,t])=>`<option value="${esc(v)}">${esc(t)}</option>`).join('')}</select></label>`;
const media=(current)=>select('安装介质','iso',[[current||'',current||'无 · 仅创建空白磁盘'],...(current?[['','弹出 ISO']]:[]),...state.images.filter(x=>x!==current).map(f=>[f,f])]).replace('required','');
const op=(name,extra={})=>a=>rpc(name,{...a,...extra});
function create(){
 dialog('新建实例',select('系统','kind',[['linux','Linux'],['android','Android · 已有 AVD']])+input('实例名称 · 英文、数字、短横线、下划线','name')+'<div class="pair">'+input('虚拟 CPU','cpu',2,true)+input('内存 (MiB)','memory_mib',2048,true)+'</div><div id="extra"></div>',a=>{if(!a.iso)delete a.iso;return rpc('instance_create',a)},'创建');
 const kind=$('form').elements.kind;
 kind.onchange=()=>{
   if(kind.value==='android'){
     $('extra').innerHTML=(state.host.avds.length?select('本机设备','avd',state.host.avds.map(n=>[n,n])):input('已有 Android 虚拟设备名称','avd'))+'<p>关联本机已有 AVD，保留该设备原有的应用和数据。</p>';
   }else{
     $('extra').innerHTML=media()+input('预计安装后系统大小 (GiB)','installed_gib',8,true)+'<p id="estimate"></p>';
     let el=$('form').elements.installed_gib;el.oninput=()=>{$('estimate').textContent='系统盘 '+Math.ceil(Number(el.value)*1.5)+' GiB，按写入量占用空间。首次启动需自行安装系统。'};el.oninput();
   }
 };kind.onchange();
}
async function action(k,n){
 const i=state.instances[n],v=state.volumes[n];
 switch(k){
 case 'nav':page=Number(n);render();return;
 case 'refresh':return refresh();
 case 'close':$('modal').close();return;
 case 'create':return create();
 case 'volume':return dialog('新建磁盘',input('磁盘名称','volume')+select('访问方式','kind',[['data','数据盘 · 独占'],['shared','共享盘 · 多读或独占写']])+input('虚拟容量 (GiB)','size_gib',32,true)+'<p>磁盘初始为空，在 Linux 中首次使用前需要分区、格式化。</p>',op('volume_create'),'创建');
 case 'grow':return dialog('扩容 · '+n,input('新容量 (GiB)','size_gib',v.size_gib+8,true)+'<p>当前 '+v.size_gib+' GiB。仅支持关机后扩容，不会自动修改客户机分区。</p>',op('volume_grow',{volume:n}),'扩容');
 case 'details':{
    const plan=await rpc('instance_plan',{name:n});
    return dialog(n,`<p>${i.avd?'Android · '+esc(i.avd):'Linux · '+esc(keys(i.disks).join(' / '))}</p><p>${plan.missing.length?'缺少 '+esc(plan.missing.join('、')):'启动依赖已检测到'}</p>${!i.avd&&!i.run?media(i.iso):''}<details><summary>启动参数</summary><code>${esc(JSON.stringify(plan.args,null,2))}</code></details>${!i.run?'<div class="row">'+button('removeInstance','移除实例',n,'danger')+'</div>':''}`,!i.avd&&!i.run?op('instance_media',{name:n}):null,'保存介质');
 }
 case 'links':{
   const opts=entries(state.instances).filter(([name,x])=>!x.avd&&!x.run&&!Object.hasOwn(v.attachments,name)).map(([name])=>[name,name]);
   const used=entries(v.attachments),can=opts.length&&(!used.length||v.kind==='shared'&&used.every(([,m])=>m==='ro'));
   return dialog('挂载管理 · '+n,used.map(([name,m])=>`<div class="row"><span>${esc(name)} · ${m}</span>${button('detach','卸载',n+':'+name)}</div>`).join('')+(can?select('挂载到已停止的 Linux 实例','name',opts)+select('权限','mode',v.kind==='shared'?[['ro','只读'],...(!used.length?[['rw','独占读写']]:[])]:[['rw','读写'],['ro','只读']]):'<p>当前没有可挂载的目标。</p>')+(!used.length?button('removeVolume','删除磁盘',n,'danger'):''),can?op('volume_attach',{volume:n}):null,'挂载');
 }
 case 'detach':{const [volume,name]=n.split(':');await rpc('volume_detach',{name,volume});$('modal').close();break}
 case 'removeInstance':case 'removeVolume':{
    const vm=k==='removeInstance';
    return dialog('确认移除 · '+n,`<p>${vm?'Linux 系统盘将被永久删除。独立磁盘和 Android AVD 将保留。':'将永久删除此磁盘及全部数据。'}此操作无法撤销。</p>`+input('输入 '+esc(n)+' 确认','confirm'),vm?op('instance_remove',{name:n}):op('volume_remove',{volume:n}),'确认移除');
 }
 case 'probe':{const r=await rpc('host_probe');toast('虚拟 CPU 自检通过 · AX = '+r.ax+' · '+r.exit);break}
 case 'start':case 'stop':await rpc('instance_'+k,{name:n});toast(k==='start'?'引擎进程已启动，系统仍在引导中':'已请求关机');break;
 }
 await refresh()
}
document.addEventListener('click',async e=>{
 const b=e.target.closest('[data-action]');if(!b||busy)return;
 try{busy=true;await action(b.dataset.action,b.dataset.name)}catch(e){if($('modal').open)$('problem').textContent=e.message;else toast(e.message)}finally{busy=false}
});
$('form').onsubmit=async e=>{
 e.preventDefault();if(!submit||busy)return;busy=true;
 const a=Object.fromEntries(new FormData(e.target));for(const el of e.target.querySelectorAll('input[type=number]'))a[el.name]=Number(el.value);
 try{$('submit').disabled=true;await submit(a);$('modal').close();await refresh()}catch(e){$('problem').textContent=e.message}finally{$('submit').disabled=false;busy=false}
};
const ready=refresh().catch(e=>{$('content').textContent=e.message;throw e});
setInterval(()=>{if(state&&!document.hidden&&!$('modal').open&&!busy&&Object.values(state.instances).some(i=>i.run))refresh().catch(e=>toast(e.message))},4000);
