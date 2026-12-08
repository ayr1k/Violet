ready.then(async()=>{
  for(let i=0;i<4;i++){
    page=i;render();
    if(!$('content').innerText.trim()||$('content').scrollWidth>$('content').clientWidth+1)throw Error('layout '+i)
  }
  create();
  if(!$('estimate').innerText.includes('12 GiB'))throw Error('size');
  let k=$('form').elements.kind;k.value='android';k.onchange();
  if(!$('form').elements.avd)throw Error('avd');
  $('modal').close();await action('volume');
  if(!$('form').elements.size_gib)throw Error('volume');
  return {ok:true,views:4,forms:3,instances:keys(state.instances).length,volumes:keys(state.volumes).length};
}).catch(e=>({error:e.message})).then(args=>window.ipc.postMessage(JSON.stringify({op:'ui_check',args})));
