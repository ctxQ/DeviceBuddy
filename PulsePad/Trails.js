'use strict';
// Independent, time-based light traces. A released stroke is retired, so the
// device can reuse its contact ID immediately without joining the two lines.
class LightPad {
  // Sage, mist blue, lilac, dusty rose and oat. The finger indicators use the same palette.
  static colors=['#a1bcad','#91acc4','#b4a6bf','#cd9f9b','#d1ba94'];
  constructor(canvas, onChange) {
    this.canvas=canvas;
    this.ctx=canvas.getContext('2d',{alpha:true});
    this.onChange=onChange;
    this.live=new Map();
    this.paths=[];
    this.waves=[];
    this.life=1400;
    this.frame=0;
    this.click=false;
    this.width=1;
    this.height=1;
    this.lastLabel='';
    this.lastReal=-Infinity;
    this.lastDown=-Infinity;
    this.pointers=new Map();
    this.canvas.addEventListener('pointerdown',e=>{
      if(e.button!==0 || performance.now()-this.lastReal<260 || this.live.size && this.source==='pad')return;
      if(this.source!=='mouse')this.clear();
      this.canvas.setPointerCapture(e.pointerId);
      this.pointer(e,false);
    });
    this.canvas.addEventListener('pointermove',e=>{
      if(this.pointers.has(e.pointerId))this.pointer(e,false);
    });
    for(const kind of ['pointerup','lostpointercapture','pointercancel']){
      this.canvas.addEventListener(kind,e=>{
        if(this.pointers.has(e.pointerId))this.pointer(e,true);
      });
    }
  }
  pointer(e,end){
    const bounds=this.canvas.getBoundingClientRect();
    if(end)this.pointers.delete(e.pointerId);
    else this.pointers.set(e.pointerId,{id:e.pointerId,x:(e.clientX-bounds.left)/bounds.width,y:(e.clientY-bounds.top)/bounds.height});
    this.feed([...this.pointers.values()],false,'mouse');
  }
  resize(){
    const {width,height}=this.canvas.getBoundingClientRect();
    if(!width||!height)return;
    const pixelRatio=Math.min(devicePixelRatio||1,2,2100/width);
    this.width=width;this.height=height;
    this.scale=Math.min(1.55,Math.max(.67,width/790));
    this.canvas.width=Math.round(width*pixelRatio);
    this.canvas.height=Math.round(height*pixelRatio);
    this.ctx.setTransform(this.canvas.width/width,0,0,this.canvas.height/height,0,0);
    this.wake();
  }
  wake(){
    if(!this.frame)this.frame=requestAnimationFrame(t=>this.draw(t));
  }
  clear(){
    if(this.frame)cancelAnimationFrame(this.frame);
    this.frame=0;
    this.demo=null;this.live.clear();this.pointers.clear();
    this.paths=[];this.waves=[];this.click=false;this.source=null;
    this.lastDown=-Infinity;this.flash=null;
    this.canvas.parentElement.classList.remove('pressed');
    this.ctx.clearRect(0,0,this.width,this.height);
    this.report(performance.now());
  }
  wave(point,slot,now,kind) {
    this.waves.push({x:point.x,y:point.y,slot,t:now,kind});
    if(this.waves.length>42)this.waves.shift();
  }
  feed(tips,click=false,source='pad',now=performance.now()){
    if(source==='pad'){
      if(!tips.length&&!click && this.source!=='pad')return;
      this.lastReal=now;
    }
    if(this.source&&this.source!==source)this.clear();
    this.source=source;
    const next=new Set(tips.map(t=>t.id));
    for(const [id,path] of this.live){
      if(next.has(id))continue;
      path.end=now;
      if(path.travel<6 && now-path.born<380) {
        this.wave(path.head,path.slot,now,'tap');
        this.flash={name:this.click?'按下':'轻点',end:now+530};
      }
      this.live.delete(id);
    }
    for(const tip of tips){
      if(!Number.isFinite(tip.x)||!Number.isFinite(tip.y))continue;
      let path=this.live.get(tip.id);
      const x=Math.max(0,Math.min(1,tip.x)), y=Math.max(0,Math.min(1,tip.y));
      const p={x,y,t:now};
      if(!path){
        const used=new Set([...this.live.values()].map(a=>a.slot));
        let slot=0;while(used.has(slot))slot++;
        slot%=LightPad.colors.length;
        path={id:tip.id,slot,born:now,end:null,head:p,points:[p],travel:0,lastMotion:now};
        this.live.set(tip.id,path);
        this.paths.push(path);
        this.wave(p,slot,now,'down');
        this.lastDown=now;
      }else{
        const last=path.points.at(-1);
        const dist=Math.hypot((x-last.x)*this.width,(y-last.y)*this.height);
        if(dist>.5*this.scale){
          // Never bridge a long pause or a dropped lift report to the next stroke.
          if(now-path.lastMotion>190 || dist>this.width*.39){
            if(path.points.length>1)this.paths.push({...path,end:now});
            path.points=[{...path.head,t:now-12}];
            if(dist>this.width*.39)path.points=[];
          }
          path.travel+=dist;path.lastMotion=now;
          path.points.push(p);
        }
        path.head=p;
      }
      path.pressure=tip.p;
    }
    if(click&&!this.click){
      const path=this.live.values().next().value || this.paths.at(-1);
      if(path&&now-path.head.t<200)this.wave(path.head,path.slot,now,'click');
      this.flash={name:'按下',end:now+500};
    }
    this.click=click;
    this.canvas.parentElement.classList.toggle('pressed',click);
    this.report(now);this.wake();
  }
  report(now){
    const paths=[...this.live.values()];
    const slots=paths.map(p=>p.slot);
    let label=this.click?'按下':paths.length?(paths.some(p=>p.travel>6 && now-p.lastMotion<140)?'滑动':now-this.lastDown>440?'停留':'触碰'):(this.flash?.end>now?this.flash.name:'');
    if(this.demo)label='演示';
    else if(this.source==='mouse' && (paths.length||label))label='鼠标';
    const state=[slots.join(','),label,!!this.demo].join('|');
    if(this.lastLabel!==state){
      this.lastLabel=state;
      this.onChange(slots,label,!!this.demo);
    }
  }
  sampleDemo(ms,now){
    // Synthetic coordinates are only delivered to the painter, never the native controls.
    const tips=[];
    const middle=ms>=2120 && ms<3500;
    for(let i=0;i<5;i++){
      const j=i-2;
      if(middle){
        const z=ms-2170-i*136;
        if(z>=0&&z<133)tips.push({id:i,x:.21+i*.145,y:.45+.18*Math.sin(i*1.26+.9)});
      }else{
        const u=(ms-(ms<2120?0:3550)-Math.abs(j)*65)/1560;
        if(u<0||u>1)continue;
        const v=(1-Math.cos(u*Math.PI))/2;
        let x=.068+.855*v-.014*j*j*v+.011*Math.sin(v*7+i);
        let y=.49+.115*j+.162*Math.sin(5.9*v+j*.84+.3)+.035*Math.cos(8*v-j*.42);
        if(ms>=3500){
          x=1-x;y=.50-.12*j+.14*Math.sin(6.2*v+j*.72+1.8);
        }
        tips.push({id:i,x,y});
      }
    }
    this.feed(tips,middle&&ms>2450&&ms<2550,'demo',now);
  }
  play(once=false) {
    this.clear();
    this.demo={start:performance.now(),once};this.source='demo';
    this.wake();
  }
  ring(x,y,r,width,color,alpha){
    if(alpha<=.001||r<=0)return;
    const c=this.ctx;
    c.globalAlpha=Math.min(1,alpha);c.strokeStyle=color;c.lineWidth=width;
    c.beginPath();c.arc(x,y,r,0,Math.PI*2);c.stroke();
  }
  bead(x,y,r,color,alpha){
    if(alpha<=.001||r<=0)return;
    const c=this.ctx;
    c.fillStyle=color;c.globalAlpha=Math.min(1,alpha);
    c.beginPath();c.arc(x,y,r,0,Math.PI*2);c.fill();
  }
  pulse(wave,now){
    const s=this.scale,color=LightPad.colors[wave.slot],x=wave.x*this.width,y=wave.y*this.height;
    const hard=wave.kind==='click',tap=wave.kind==='tap';
    const t=Math.max(0,(now-wave.t)/(hard?640:tap?510:350));
    if(t>=1)return;
    const radius=(7+(hard?42:tap?28:13)*(1-(1-t)**2))*s;
    this.ring(x,y,radius,s*(1.6-.8*t),color,.58*(1-t)**1.6);
    if(hard)this.ring(x,y,radius*.67,1.1*s,color,.38*(1-t)**1.6);
  }
  // Subdivide the sampled centerline into smooth quadratic segments.
  // Timestamps stay attached to the geometry, so fading is frame-rate independent.
  curve(path,now){
    const a=path.points,w=this.width,h=this.height,s=this.scale;
    if(a.length<2 || now-a.at(-1).t>=this.life)return [];
    const line=[];
    let prev={x:a[0].x*w,y:a[0].y*h,t:a[0].t};
    line.push(prev);
    for(let i=1;i<a.length;i++){
      const p=a[i],q=a[i+1]||p;
      const x=p.x*w,y=p.y*h;
      const target={x:(x+q.x*w)/2,y:(y+q.y*h)/2,t:(p.t+q.t)/2};
      const n=Math.min(60,Math.max(1,Math.ceil(Math.hypot(target.x-prev.x,target.y-prev.y)/(4*s))));
      for(let j=1;j<=n;j++){
        const u=j/n,v=1-u;
        const px=prev.x*v*v+2*u*v*x+u*u*target.x;
        const py=prev.y*v*v+2*u*v*y+u*u*target.y;
        const t=prev.t*v*v+2*u*v*p.t+u*u*target.t;
        const age=Math.min(1,Math.max(0,(now-t)/this.life));
        line.push({x:px,y:py,t,fade:(1-age)**1.18});
      }
      prev=target;
    }
    return line;
  }
  trail(path,now){
    const line=this.curve(path,now),c=this.ctx,s=this.scale,color=LightPad.colors[path.slot];
    if(line.length<2)return;
    line[0].fade=Math.max(0,1-Math.max(0,now-line[0].t)/this.life)**1.18;
    // Build both edges of the taper once. A continuous fill avoids seams
    // between separately antialiased segments. Split loops at direction changes.
    for(let i=0;i<line.length;i++){
      const p=line[i],a=line[Math.max(0,i-1)],b=line[Math.min(i+1,line.length-1)];
      const k=s*(.25+1.85*p.fade)/(Math.hypot(b.x-a.x,b.y-a.y)||1);
      p.dx=(a.y-b.y)*k;
      p.dy=(b.x-a.x)*k;
    }
    const tint=p=>color+Math.round(222*p.fade).toString(16).padStart(2,'0');
    c.globalAlpha=1;
    let first=0;
    for(let i=1;i<line.length;i++){
      const a=line[first],b=line[i],next=line[i+1];
      if(next && (b.x-a.x)*(next.x-b.x)+(b.y-a.y)*(next.y-b.y)>=0)continue;
      if(b.fade>.004 && Math.hypot(a.x-b.x,a.y-b.y)>.01){
        const g=c.createLinearGradient(a.x,a.y,b.x,b.y);
        g.addColorStop(0,tint(a));
        g.addColorStop(1,tint(b));
        c.fillStyle=g;
        c.beginPath();
        for(let j=first;j<=i;j++){const p=line[j];c.lineTo(p.x+p.dx,p.y+p.dy)}
        for(let j=i;j>=first;j--){const p=line[j];c.lineTo(p.x-p.dx,p.y-p.dy)}
        c.closePath();c.fill();
      }
      first=i;
    }
  }
  head(path,now){
    const s=this.scale,t=path.head,color=LightPad.colors[path.slot];
    const fade=path.end===null?1:Math.max(0,1-(now-path.end)/300)**2;
    if(!fade)return;
    const x=t.x*this.width,y=t.y*this.height;
    const down=path.end===null&&this.click;
    const r=s*(down?8:5.7)*Math.sqrt(fade);
    const glow=this.ctx.createRadialGradient(x,y,0,x,y,r*4.5);
    glow.addColorStop(0,color+'50');
    glow.addColorStop(1,color+'00');
    this.bead(x,y,r*4.5,glow,fade);
    this.ring(x,y,r*2.2,s,color,.52*fade);
    this.bead(x,y,r,color,fade);
  }
  draw(ts){
    this.frame=0;
    const now=performance.now();
    if(this.demo){
      const elapsed=now-this.demo.start;
      if(elapsed>=(this.demo.once?1920:5640)){
        if(this.demo.once){this.demo=null;this.feed([],false,'demo',now)}
        else this.demo.start=now;
      }
      if(this.demo)this.sampleDemo(now-this.demo.start,now);
    }
    const c=this.ctx;
    c.clearRect(0,0,this.width,this.height);
    c.globalCompositeOperation='source-over';
    this.paths=this.paths.filter(p=>p.end===null || now-p.end<=this.life+20);
    this.waves=this.waves.filter(w=>now-w.t<900);
    for(const p of this.paths) {
      while(p.points.length>2 && p.points[1].t<now-this.life)p.points.shift();
      this.trail(p,now);
    }
    for(const w of this.waves)this.pulse(w,now);
    for(const p of this.paths)this.head(p,now);
    c.globalAlpha=1;
    this.report(now);
    if(this.demo || this.paths.length || this.waves.length)this.wake();
  }
}
