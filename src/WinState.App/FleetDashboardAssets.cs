namespace WinState.App;

internal static class FleetDashboardAssets
{
    internal const string Html = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>WinState Fleet Dashboard</title><link rel="stylesheet" href="/dashboard.css"><script defer src="/dashboard.js"></script></head>
        <body><header><div><span class="eyebrow">WINSTATE / FLEET</span><h1>Infrastructure overview</h1>
        <p>Local read-only operator workspace</p></div><button id="refresh" type="button">Refresh snapshot</button></header>
        <main><p id="notice" role="status">Connecting to local dashboard…</p>
        <section id="summary" class="cards" aria-label="Fleet statistics"></section>
        <section class="panel"><div class="section-head"><div><h2>Devices</h2><p id="snapshot"></p></div></div>
        <div class="filters"><label>Search <input id="search" type="search" placeholder="Device ID"></label>
        <label>Contact <select id="contact"><option value="all">All</option><option>recent</option><option>stale</option><option>unknown</option><option>revoked</option></select></label>
        <label>Assessment <select id="assessment"><option value="all">All</option><option>compliant</option><option>violation</option><option>incomplete</option><option>invalid</option><option>unknown</option></select></label></div>
        <p id="device-count"></p><div class="scroll"><table><thead><tr><th>Device</th><th>Contact</th><th>Assessment</th><th>Revision</th><th>Heartbeat</th><th>Last report</th></tr></thead><tbody id="devices"></tbody></table></div></section>
        <section class="panel" id="detail" hidden><div class="section-head"><div><h2 id="detail-title">Report history</h2><p>Newest 100 matching receipts. UTC.</p></div><button id="close" type="button">Close</button></div>
        <div class="filters"><label>Journal <select id="scope"><option>active</option><option>archived</option></select></label>
        <label>Status <select id="report-status"><option>all</option><option>compliant</option><option>violation</option><option>incomplete</option><option>invalid</option></select></label>
        <button id="history-refresh" type="button">Load reports</button></div><p id="history-notice" role="status"></p>
        <div class="scroll"><table><thead><tr><th>Received</th><th>Status</th><th>Revision</th><th>Matched</th><th>Drift</th><th>Blocked</th><th>Unknown</th></tr></thead><tbody id="reports"></tbody></table></div></section>
        <footer>Contact freshness is not proof of connectivity. Assessment is not attestation. No changes are applied here.</footer></main></body></html>
        """;

    internal const string Css = """
        :root{color-scheme:dark;--bg:#0e1420;--panel:#172131;--line:#2c3a4e;--text:#e5edf8;--muted:#a4b3c9;--accent:#80b9ff;font:15px/1.5 system-ui,sans-serif}
        *{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text)}header,main{max-width:1280px;margin:auto;padding:24px}
        header{display:flex;justify-content:space-between;align-items:center;gap:16px;border-bottom:1px solid var(--line)}h1,h2,p{margin:0}h1{font-size:clamp(23px,4vw,36px)}h2{font-size:20px}.eyebrow{letter-spacing:.15em;font-size:12px;color:var(--accent);font-weight:700}
        p,footer{color:var(--muted)}button,input,select{font:inherit;color:var(--text);background:#111c2c;border:1px solid var(--line);border-radius:8px;padding:8px 12px}button{cursor:pointer}button:hover,button:focus-visible{border-color:var(--accent)}button:disabled{opacity:.5;cursor:default}
        #notice{margin-bottom:16px}.cards{display:grid;grid-template-columns:repeat(auto-fit,minmax(145px,1fr));gap:12px;margin-bottom:20px}.card,.panel{background:var(--panel);border:1px solid var(--line);border-radius:12px;padding:18px}.card strong{display:block;font-size:30px;font-variant-numeric:tabular-nums}.card span{color:var(--muted)}.panel{margin-bottom:20px}.section-head,.filters{display:flex;align-items:center;flex-wrap:wrap;gap:12px;justify-content:space-between}.filters{justify-content:flex-start;margin:16px 0}.filters label{display:flex;flex-direction:column;gap:4px;color:var(--muted)}.scroll{overflow-x:auto}table{width:100%;border-collapse:collapse;white-space:nowrap}th,td{text-align:left;padding:10px;border-bottom:1px solid var(--line)}th{color:var(--muted);font-size:12px;text-transform:uppercase}td button{color:var(--accent);padding:4px 8px}.pill{display:inline-block;border:1px solid var(--line);border-radius:20px;padding:2px 9px}.recent,.compliant{color:#7ee2ad}.stale,.incomplete{color:#f5ce79}.violation,.revoked,.invalid{color:#ffa0a0}.unknown{color:#acb7ca}footer{font-size:13px;padding:10px 0}#detail[hidden]{display:none}
        @media(max-width:600px){header,main{padding:16px}header{align-items:flex-start;flex-direction:column}.panel{padding:12px}.filters input{max-width:100%}}
        """;

    internal const string Script = """
        'use strict';
        const $ = id => document.getElementById(id);
        const token = location.hash.slice(1);
        history.replaceState(null, '', '/');
        let snapshot = null, selected = null, historyGeneration = 0, overviewGeneration = 0;
        function text(tag, value, cls) { const el = document.createElement(tag); el.textContent = String(value); if(cls)el.className=cls; return el; }
        function date(value){return value ? new Date(value).toISOString().replace('T',' ').replace('Z',' UTC') : '—';}
        function pill(value){return text('span',value,'pill '+value);}
        function cell(row,value){const td=document.createElement('td');td.append(value instanceof Node?value:document.createTextNode(String(value)));row.append(td);}
        async function api(path){
          const res=await fetch(path,{headers:{Authorization:'Bearer '+token},cache:'no-store',redirect:'error'});
          if(!res.ok)throw new Error('Request failed ('+res.status+').');
          return res.json();
        }
        function render(){
          if(!snapshot)return;
          const s=snapshot;
          $('summary').replaceChildren(...[['Devices',s.devices],['Recent contact',s.recent],['Stale contact',s.stale],['Unknown contact',s.unknownContact],['Compliant',s.compliant],['Violations',s.violation],['Unknown assessment',s.unknownAssessment],['Revoked',s.revoked]].map(([label,n])=>{
            const card=text('div','','card');card.append(text('span',label),text('strong',n));return card;
          }));
          $('snapshot').textContent='Snapshot '+date(s.generatedAt)+' · freshness '+s.freshnessSeconds+' seconds';
          const rows=s.observations.filter(d=>d.deviceId.includes($('search').value.toLowerCase())&&($('contact').value==='all'||d.contact===$('contact').value)&&($('assessment').value==='all'||d.assessment===$('assessment').value));
          $('device-count').textContent=rows.length+' of '+s.devices+' devices';
          $('devices').replaceChildren(...rows.map(d=>{
            const row=document.createElement('tr');const btn=text('button',d.deviceId);btn.type='button';btn.addEventListener('click',()=>openDetail(d.deviceId));
            cell(row,btn);cell(row,pill(d.contact));cell(row,pill(d.assessment));cell(row,d.revision);cell(row,date(d.lastHeartbeatAt));cell(row,date(d.lastReportAt));return row;
          }));
        }
        async function refresh(){
          const generation=++overviewGeneration;
          $('refresh').disabled=true;$('notice').textContent='Loading snapshot…';
          try{const data=await api('/api/overview');if(generation!==overviewGeneration)return;snapshot=data;render();$('notice').textContent='Snapshot loaded.';}
          catch(e){if(generation===overviewGeneration){$('notice').textContent=e.message+' Previous data, if present, is not current.';}}
          finally{if(generation===overviewGeneration)$('refresh').disabled=false;}
        }
        async function loadHistory(){
          if(!selected)return;
          const generation=++historyGeneration;
          $('reports').replaceChildren();$('history-notice').textContent='Loading receipts…';
          const params=new URLSearchParams({device:selected,scope:$('scope').value,status:$('report-status').value});
          try{
            const data=await api('/api/reports?'+params);
            if(generation!==historyGeneration)return;
            $('reports').replaceChildren(...data.map(e=>{const r=document.createElement('tr'),s=e.submission;cell(r,date(e.receipt.receivedAt));cell(r,pill(s.status));cell(r,s.revision);cell(r,s.matched);cell(r,s.drift);cell(r,s.blocked);cell(r,s.unknown);return r;}));
            $('history-notice').textContent=data.length+' matching receipts';
          }catch(e){if(generation===historyGeneration)$('history-notice').textContent=e.message;}
        }
        function openDetail(id){selected=id;$('detail').hidden=false;$('detail-title').textContent='Reports / '+id;loadHistory();}
        $('close').addEventListener('click',()=>{selected=null;++historyGeneration;$('detail').hidden=true;$('reports').replaceChildren();});
        $('refresh').addEventListener('click',refresh);
        $('history-refresh').addEventListener('click',loadHistory);
        for(const id of ['search','contact','assessment'])$(id).addEventListener('input',render);
        for(const id of ['scope','report-status'])$(id).addEventListener('change',loadHistory);
        if(/^[0-9a-f]{64}$/i.test(token))refresh();else{$('notice').textContent='Open the full session URL printed by WinState. Reloading requires that URL.';$('refresh').disabled=true;}
        """;
}
