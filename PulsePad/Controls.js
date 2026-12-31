'use strict';
const $=id=>document.getElementById(id);
const bridge=window.chrome?.webview;
const send=(action,value=0)=>bridge?.postMessage({action,value});
const put=(id,value)=>{if($(id).textContent!==String(value))$(id).textContent=value};
function symbol(id,icon){
  const use=$(id).querySelector('use');
  if(use.getAttribute('href')!=='#'+icon)use.setAttribute('href','#'+icon);
}
const tracks=[['日落海岸',214],['深蓝时刻',261],['岛屿来信',188]];
const preview={volume:42,muted:false,playing:false,time:72,index:0};
let state={ready:false,system:false,remote:false,maximum:5,ratio:126.9/82,gain:30};
let toastTimer,previewOffset=null,dragging=false;
const clamp=(n,lo,hi)=>Math.max(lo,Math.min(n,hi));
const stamp=n=>Math.floor(n/60)+':'+String(Math.floor(n%60)).padStart(2,'0');
const pad=new LightPad($('light'),(slots,label,demo)=>{
  $('indicators').querySelectorAll('i').forEach((dot,i)=>dot.classList.toggle('on',slots.includes(i)));
  const limit=demo?5:state.maximum;
  put('touches',limit?slots.length+' / '+limit+' 指':slots.length+' 指');
  put('pp-status',label);
  $('demo').setAttribute('aria-pressed',String(demo));
  $('demo').querySelector('span').textContent=demo?'结束演示':'五指演示';
  symbol('demo',demo?'stop':'play');
});
function dimensions(){
  const region=document.querySelector('.stage');
  const width=region.clientWidth,height=region.clientHeight;
  const ratio=state.ratio||126.9/82;
  const fit=Math.min(width,height*ratio);
  $('surface').style.width=fit+'px';
  $('surface').style.height=fit/ratio+'px';
  document.documentElement.style.setProperty('--controls-width',Math.min(width,Math.max(640,fit))+'px');
  pad.resize();
}
function meter(){
  const marks=$('indicators');
  marks.replaceChildren();
  for(let i=0;i<Math.min(10,state.maximum||5);i++){
    const dot=document.createElement('i');
    dot.style.setProperty('--spot',LightPad.colors[i%5]);
    marks.append(dot);
  }
  pad.lastLabel='';pad.report(performance.now());
}
function toast(text,ms=1500){
  clearTimeout(toastTimer);
  const n=$('notice');
  if(!text){n.classList.remove('show');return}
  n.textContent=text;
  n.classList.add('show');
  toastTimer=setTimeout(()=>n.classList.remove('show'),ms);
}
function title(id,text){
  $(id).title=text;$(id).setAttribute('aria-label',text);
}
function fill(input){
  const t=(input.valueAsNumber-Number(input.min))/Math.max(.01,Number(input.max)-Number(input.min));
  input.style.setProperty('--fill',100*t+'%');
}
function timeline(){
  const live=state.system;
  const duration=live?state.duration:tracks[preview.index][1];
  const slider=$('seek');
  const seconds=clamp((live?state.time:preview.time)+(previewOffset||0),0,duration||0);
  if(!dragging){
    slider.max=duration||1;slider.value=seconds;
    slider.disabled=live&&!state.canSeek;
    fill(slider);
  }
  put('time',duration?stamp(slider.valueAsNumber)+' / '+stamp(duration):'');
}
function controls(){
  const live=state.system;
  if(state.hosted){
    const brand=document.querySelector('.brand');
    if(!brand.classList.contains('hosted')){
      brand.classList.add('hosted');
      brand.querySelector('h1').textContent='触摸板';
      brand.querySelector('span').textContent='DeviceBuddy';
    }
  }
  const data=live?state:preview;
  const reason=!state.ready?'未检测到触摸板':state.reason;
  const enter=live?'停止遥控':'开启后台遥控';
  const trial=live?'收至托盘':state.remote?'结束试触':'独立试触';
  $('remote').querySelector('span').textContent=enter;
  $('remote').setAttribute('aria-pressed',String(live));
  $('remote').disabled=$('trial').disabled=!!reason && !state.remote;
  $('remote').title=reason || (live?(state.shortcut?'Ctrl+Alt+F10 停止并恢复触摸板':'停止并恢复触摸板'):'使用「手势设置」中的操作控制电脑');
  $('trial').querySelector('span').textContent=trial;
  $('trial').title=reason || (live?'收至托盘并保持遥控':'空格 · 分离触摸板与鼠标，只调整模拟音量');
  symbol('trial',live?'tray':'pad');
  put('size',state.widthMm&&state.heightMm?Number(state.widthMm.toFixed(1))+' × '+Number(state.heightMm.toFixed(1))+' mm':'触摸板');
  $('size').title=state.description||'';
  $('meter').title=state.device||'';
  put('pp-value',data.volume??'–');
  symbol('sound',data.muted?'mute':'volume');
  $('sound').setAttribute('aria-pressed',String(!!data.muted));
  title('sound',(data.muted?'取消静音':'静音')+' · '+(live?'系统音量':'模拟音量'));
  symbol('toggle',data.playing?'pause':'play');
  const name=live?state.title||'等待媒体':tracks[preview.index][0];
  title('toggle',(data.playing?'暂停':'播放')+' · '+name);
  put('pp-title',name);
  put('artist',live?state.artist||'Windows 媒体会话':'演示曲目 '+String(preview.index+1).padStart(2,'0'));
  put('mode',live?'真实控制':state.remote?'独立试触':'模拟预览');
  put('capture-state',live?'后台遥控中':state.remote?'仅模拟操作':'后台遥控时生效');
  put('availability',reason || (live?(state.shortcut?'Ctrl+Alt+F10 停止遥控':'可从托盘菜单停止遥控'):'预览不会改变系统音量。按 F 切换纯净视图。'));
  timeline();
}
function change(action,value=0,notify=true){
  if(state.system){send(action,value);return}
  let label='';
  switch(action){
    case 'toggle':preview.playing=!preview.playing;label=preview.playing?'模拟播放':'已暂停';break;
    case 'previous':case 'next':
      preview.index=(preview.index+(action==='next'?1:2))%tracks.length;
      preview.time=0;label=tracks[preview.index][0];break;
    case 'mute':preview.muted=!preview.muted;label=preview.muted?'已静音':'已取消静音';break;
    case 'rotate':preview.volume=clamp(preview.volume+value,0,100);break;
    case 'seek':preview.time=clamp(value,0,tracks[preview.index][1]);break;
  }
  if(notify&&label)toast(label,900);
  controls();
}
function toggleFocus(){
  document.body.classList.toggle('focus');
  const on=document.body.classList.contains('focus');
  symbol('focus-view',on?'unfocus':'focus');
  title('focus-view',on?'退出纯净视图 · F':'纯净视图 · F');
  dimensions();
}
$('focus-view').onclick=toggleFocus;
$('settings').onclick=()=>{controls();$('options').showModal()};
$('close').onclick=()=>$('options').close();
$('options').onclick=e=>{
  if(e.target!==$('options'))return;
  const r=e.target.getBoundingClientRect();
  if(e.clientX<r.left||e.clientY<r.top||e.clientX>r.right||e.clientY>r.bottom)e.target.close();
};
$('demo').onclick=()=>{
  if(pad.demo)pad.clear();
  else {toast('');pad.play();}
};
$('trial').onclick=()=>send(state.system?'tray':'space');
$('remote').onclick=()=>send('capture');
$('prev').onclick=()=>change('previous');
$('next-btn').onclick=()=>change('next');
$('toggle').onclick=()=>change('toggle');
$('sound').onclick=()=>change('mute');
$('duration').oninput=()=>{
  pad.life=$('duration').valueAsNumber*1000;
  put('life',$('duration').valueAsNumber.toFixed(1)+' 秒');fill($('duration'));
};
$('seek').oninput=()=>{dragging=true;fill($('seek'));timeline()};
$('seek').onchange=()=>{dragging=false;change('seek',$('seek').valueAsNumber)};
$('seek').onpointercancel=()=>{dragging=false;timeline()};
document.addEventListener('keydown',e=>{
  if($('options').open||$('bindings').open||e.altKey||e.ctrlKey||e.metaKey)return;
  if(e.key===' '||e.key==='Escape'||e.key.toLowerCase()==='f'){
    e.preventDefault();if(e.repeat)return;
    if(e.key.toLowerCase()==='f')toggleFocus();
    else if(e.key==='Escape'&&document.body.classList.contains('focus'))toggleFocus();
    else if(e.key==='Escape'&&pad.demo)pad.clear();
    else send(e.key===' '?'space':'escape');
  }
},true);
document.addEventListener('visibilitychange',()=>{if(document.hidden)pad.clear()});
window.addEventListener('resize',dimensions);
new ResizeObserver(dimensions).observe(document.querySelector('.stage'));
let clock=performance.now();
setInterval(()=>{
  const now=performance.now(),dt=(now-clock)*.001;
  clock=now;
  if(state.system||!preview.playing||document.hidden||dragging)return;
  preview.time+=Math.min(1,dt);
  if(preview.time>=tracks[preview.index][1])change('next',0,false);
  else if($('options').open)timeline();
},400);
function receive(data){
  switch(data.type){
    case 'state': {
      const prev=state;
      state=data;
      if(state.system!==prev.system){previewOffset=null;dragging=false;}
      if(prev.maximum!==state.maximum)meter();
      if(prev.ratio!==state.ratio)dimensions();
      controls();
      break;
    }
    case 'profile':
      catalog=data;
      $('gestures').disabled=false;
      break;
    case 'saved':
      saving=false;
      $('bind-save').disabled=false;
      if(data.ok){
        $('bindings').close();
        toast(data.temporary?'已应用到本次预览':'手势设置已保存');
      }else put('bind-message','无法保存，请检查设置目录的写入权限后重试。');
      break;
    case 'dismiss':$('bindings').close();break;
    case 'intro':
      if(!matchMedia('(prefers-reduced-motion:reduce)').matches && pad.lastReal<0 && !pad.live.size)pad.play(true);
      break;
    case 'contacts':
      pad.feed(data.tips,data.click);
      break;
    case 'clear':
      pad.clear();break;
    case 'focus':
      if(!$('options').open)toggleFocus();break;
    case 'action':
      if(!state.system)change(data.action,data.value);
      if(data.action==='rotate'){
        const level=state.system?state.volume:preview.volume;
        toast('音量  '+level+'%',640);
      }
      break;
    case 'feedback':
      if(data.clear){previewOffset=null;timeline();}
      if(data.text)toast(data.text);
      break;
    case 'seek':
      previewOffset=data.done?null:data.seconds;
      if(data.done&&!state.system)change('seek',preview.time+data.seconds);
      if(!data.done)toast('定位 '+(data.seconds>=0?'+':'')+data.seconds+' 秒',900);
      timeline();break;
  }
}
let catalog,draft,saving=false,currentGroup=1;
const popup=$('bindings');
const ranges=[
  ['volume-step','VolumeStep','volume-label',' 格'],
  ['seek-step','SeekStep','seek-label',' 秒'],
  ['gain','Gain','step',' 格 / 圈']
];
function syncRanges(){
  for(const [id,key,label,unit] of ranges){
    const control=$(id);
    control.value=draft[key];
    control.oninput=()=>{
      draft[key]=control.valueAsNumber;
      put(label,draft[key]+unit);
      fill(control);
    };
    control.oninput();
  }
}
function actionName(action){
  const id=action.id;
  if(id==='VolumeUp'||id==='VolumeDown')return action.name+' '+draft.VolumeStep+' 格';
  if(id==='Forward'||id==='Rewind')return action.name+' '+draft.SeekStep+' 秒';
  return action.name;
}
function showBindings(count){
  currentGroup=count;
  const list=$('bind-list');
  list.replaceChildren();
  for(const tab of $('finger-tabs').children){
    tab.setAttribute('aria-pressed',String(+tab.dataset.group===count));
  }
  $('tuning').hidden=count!==6;
  const rows=catalog.gestures.filter(g=>g.count===count);
  for(const g of rows){
    const row=document.createElement('label');
    const mark=document.createElement('span');
    mark.className='motion';
    mark.textContent=g.id.endsWith('Left')?'←':g.id.endsWith('Right')?'→':g.id.endsWith('Up')?'↑':
      g.id.endsWith('Down')?'↓':g.id.includes('Tap')?'◎':g.id==='HoldSlide'?'↔':
      g.continuous?'↻':g.id==='Spread'?'↗':g.id==='PinchHold'?'◷':'↙';
    mark.setAttribute('aria-hidden','true');
    const name=document.createElement('span');
    name.textContent=g.name;
    const select=document.createElement('select');
    select.id='map-'+g.id;
    select.setAttribute('aria-label',['','单指','双指','三指','四指','五指'][count]+g.name);
    let group;
    for(const a of catalog.actions){
      if(a.id!=='Off' && g.continuous!==a.continuous)continue;
      if(!group||group.label!==a.group){
        group=document.createElement('optgroup');group.label=a.group;select.append(group);
      }
      group.append(new Option(actionName(a),a.id));
    }
    select.value=draft.Bindings[g.id];
    const reflect=()=>{
      row.classList.toggle('off',select.value==='Off');
      row.classList.toggle('modified',select.value!==g.initial);
    };
    select.onchange=()=>{draft.Bindings[g.id]=select.value;reflect();put('bind-message','')};
    reflect();
    row.append(mark,name,select);
    list.append(row);
  }
  const hints=['','顺时针或向右增加，逆时针或向左减少。调整进度时，抬手确认。',
    '滑动时两指同向移动，捏合或张开时两指相向或背向移动。',
    '滑动后全部抬手生效。捏合时向中央收拢，避免同时移动整只手。',
    '四指同向滑动后一起抬手。浏览操作作用于当前应用。',
    '捏合后立即抬手与保持不动只能触发其中一项。重新张开可取消。',
    '连续调节时，横滑 5 厘米相当于旋转一圈。调整进度时每圈为 30 秒。'];
  put('bind-hint',count<6 && state.maximum && state.maximum<count ?
    '当前触摸板最多识别 '+state.maximum+' 指，可先保存此配置。':hints[count]);
  $('bind-scroll').scrollTop=0;
}
function editBindings(){
  if(!catalog || popup.open)return;
  $('options').close();
  draft=structuredClone(catalog.profile);
  send('editor',1);
  put('bind-info',state.remote?'编辑时已暂停手势，关闭后恢复。':'后台遥控时执行，独立试触只模拟操作。');
  put('bind-message',catalog.damaged?'配置文件无法读取，已使用默认操作。':'');
  syncRanges();
  showBindings(currentGroup);
  popup.showModal();
  $('finger-tabs').children[currentGroup-1].focus();
}
$('gestures').onclick=$('open-bindings').onclick=editBindings;
for(const tab of $('finger-tabs').children)tab.onclick=()=>showBindings(+tab.dataset.group);
$('bind-defaults').onclick=()=>{
  draft={Bindings:Object.fromEntries(catalog.gestures.map(g=>[g.id,g.initial])),VolumeStep:5,SeekStep:10,Gain:30};
  syncRanges();showBindings(currentGroup);
  put('bind-message','已恢复全部默认值，点击保存后生效。');
};
$('bind-close').onclick=$('bind-cancel').onclick=()=>{if(!saving)popup.close()};
popup.oncancel=e=>{if(saving)e.preventDefault()};
popup.onclose=()=>send('editor',0);
$('bind-save').onclick=()=>{
  if(saving)return;
  $('bind-save').disabled=saving=true;
  bridge.postMessage({action:'saveProfile',profile:draft});
};
meter();dimensions();fill($('duration'));controls();
bridge?.addEventListener('message',e=>receive(e.data));
send('ready');
