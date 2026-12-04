# Site de test réaliste : épisodes en boutons (VF / VOSTFR), lecteur sur un autre domaine (port 8766)
# qui exige un VRAI clic, pub HLS courte, morceaux cachés derrière une fausse image PNG, vraie vidéo H.264/AAC si ffmpeg fourni.
import os, sys, subprocess, shutil
root = sys.argv[1]; ffmpeg = sys.argv[2] if len(sys.argv) > 2 else ''
os.makedirs(root, exist_ok=True)
PNG = b'\x89PNG\r\n\x1a\n' + bytes(120)
def fake(folder, count, dur, packets):
    os.makedirs(os.path.join(root, folder), exist_ok=True)
    lines = ['#EXTM3U', '#EXT-X-TARGETDURATION:4', '#EXT-X-MEDIA-SEQUENCE:0']
    for i in range(count):
        data = bytearray()
        for _ in range(packets): p = bytearray(os.urandom(188)); p[0] = 0x47; data += p
        open(os.path.join(root, folder, f's{i}.png'), 'wb').write(PNG + bytes(data)); lines += [f'#EXTINF:{dur},', f's{i}.png']
    lines.append('#EXT-X-ENDLIST'); open(os.path.join(root, folder, 'index.m3u8'), 'w').write('\n'.join(lines))
def real(folder, seconds):
    d = os.path.join(root, folder); os.makedirs(d, exist_ok=True)
    subprocess.run([ffmpeg, '-y', '-loglevel', 'error', '-f', 'lavfi', '-i', f'testsrc=size=640x360:rate=25:duration={seconds}', '-f', 'lavfi', '-i', f'sine=frequency=440:duration={seconds}',
                    '-c:v', 'libx264', '-preset', 'ultrafast', '-c:a', 'aac', '-f', 'hls', '-hls_time', '4', '-hls_playlist_type', 'vod', '-hls_segment_filename', os.path.join(d, 'r%d.ts'), os.path.join(d, 'index.m3u8')], check=True)
    txt = open(os.path.join(d, 'index.m3u8')).read()
    for f in os.listdir(d):
        if f.endswith('.ts'):
            data = open(os.path.join(d, f), 'rb').read(); os.remove(os.path.join(d, f))
            open(os.path.join(d, f[:-3] + '.png'), 'wb').write(PNG + data)
    open(os.path.join(d, 'index.m3u8'), 'w').write(txt.replace('.ts', '.png'))
fake('ad', 1, 2.0, 1)
if ffmpeg:  # pub pré-roll en MP4 direct de 10 s (> 2 Mo), comme sur Uqload
    subprocess.run([ffmpeg, '-y', '-loglevel', 'error', '-f', 'lavfi', '-i', 'mandelbrot=size=640x360:rate=25', '-f', 'lavfi', '-i', 'sine=frequency=880',
                    '-t', '10', '-c:v', 'libx264', '-preset', 'ultrafast', '-b:v', '2400k', '-c:a', 'aac', os.path.join(root, 'ad', 'pub.mp4')], check=True)
for ep in range(1, 4):
    if ffmpeg: real(f'ep{ep}', 85 + 5 * ep)  # durées différentes : 90 / 95 / 100 s → détecte tout mélange entre épisodes
    else: fake(f'ep{ep}', 15, 4.0, 400)
    open(os.path.join(root, f'ep{ep}', 'master.m3u8'), 'w').write('#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900000,RESOLUTION=640x360\nindex.m3u8\n')
# lecteur (autre origine) : ne démarre que sur un clic réel (isTrusted)
open(os.path.join(root, 'player.html'), 'w', encoding='utf-8').write('''<!doctype html><html><body style="margin:0;background:#000;color:#fff;height:100vh">
<div id="ov" style="position:absolute;top:0;left:0;right:0;bottom:0;display:flex;align-items:center;justify-content:center;font-size:60px;cursor:pointer">&#9654;</div>
<script>var q=new URLSearchParams(location.search);var ep=q.get('ep')||'1';var B='http://127.0.0.1:8765';fetch(B+'/ad/index.m3u8');
if(q.get('srv')==='a'){document.getElementById('ov').textContent='media could not be loaded';}
else document.getElementById('ov').addEventListener('click',function(e){if(!e.isTrusted)return;this.remove();fetch(B+'/ad/index.m3u8');fetch(B+'/ad/pub.mp4');
// pub avant la vidéo : « Skip in 3… » puis bouton « Skip » à cliquer pour de vrai (comme hentai-fap)
var sk=document.createElement('button');sk.style.cssText='position:absolute;right:20px;top:20px;padding:10px 18px;font-size:18px';document.body.appendChild(sk);var n=3;sk.textContent='Skip in '+n+'...';
var it=setInterval(function(){n--;if(n>0){sk.textContent='Skip in '+n+'...';}else{clearInterval(it);sk.textContent='Skip';}},1000);
sk.addEventListener('click',function(ev){if(!ev.isTrusted||n>0)return;sk.remove();
// épisode 3 : la vraie vidéo n'est que dans une 2e fenêtre ouverte par le clic (comme hentai-fap)
if(ep==='3'){window.open(B+'/popvid.html?ep='+ep);return;}
fetch(B+'/ep'+ep+'/master.m3u8').then(function(){return fetch(B+'/ep'+ep+'/index.m3u8');});});});</script></body></html>''')
open(os.path.join(root, 'popvid.html'), 'w', encoding='utf-8').write('''<!doctype html><html><body><script>var ep=new URLSearchParams(location.search).get('ep');fetch('/ep'+ep+'/master.m3u8').then(function(){return fetch('/ep'+ep+'/index.m3u8');});</script></body></html>''')
rows = lambda: ''.join(f'<div class="row"><span>&#9654;</span><div class="name">Episode {i}</div></div>' for i in range(1, 4))
open(os.path.join(root, 'index.html'), 'w', encoding='utf-8').write(f'''<!doctype html><html><head><meta charset="utf-8"><title>Les Testons - Saison 1 en Streaming VF et VOSTFR</title></head>
<body style="font-family:sans-serif;background:#111;color:#eee"><form action="/recherche.html" method="get"><input type="search" name="story" placeholder="Rechercher un film, une série..."></form><h1>Les Testons</h1>
<ul style="display:flex;gap:16px;list-style:none;padding:0"><li data-x="a" style="cursor:pointer;padding:6px">Lecteur 1</li><li data-x="b" style="cursor:pointer;padding:6px">Lecteur 2</li></ul>
<div id="pl" style="width:640px;height:360px;background:#000"></div>
<div style="display:flex;gap:20px"><div><div>VF</div><div class="list">{rows()}</div></div><div><div>VOSTFR</div><div class="list">{rows()}</div></div></div>
<script>var cur=null,srv='a';function load(){{if(!cur)return;document.getElementById('pl').innerHTML='<iframe src="http://127.0.0.1:8766/player.html?srv='+srv+'&ep='+cur+'" width=640 height=360></iframe>';}}
document.querySelectorAll('li[data-x]').forEach(function(t){{t.addEventListener('click',function(e){{if(!e.isTrusted)return;srv=t.dataset.x;load();}});}});
fetch('/ad/index.m3u8');var popped=false;document.addEventListener('click',function(e){{if(!popped){{popped=true;window.open('http://pub-popup.test/');e.stopPropagation();e.preventDefault();}}}},true);
document.querySelectorAll('.row').forEach(function(r){{r.addEventListener('click',function(e){{if(!e.isTrusted)return;var n=r.querySelector('.name').textContent.replace(/\\D/g,'');
cur=n;load();}});}});</script></body></html>''')
print('ok')

open(os.path.join(root, 'recherche.html'), 'w', encoding='utf-8').write('''<!doctype html><html><head><meta charset="utf-8"><title>Recherche</title></head><body>
<nav><a href="/index.html">Accueil</a> <a href="/genre/action/">Action</a></nav>
<div class="short"><a href="/index.html"><img src="/ad/s0.png" alt="Les Testons - Saison 1"></a><div class="title"><a href="/index.html">Les Testons - Saison 1</a></div></div>
<div class="short"><a href="/testons-saison-2.html"><img src="/ad/s0.png" alt="Les Testons - Saison 2"></a></div>
<div class="short"><a href="/autre-serie.html"><img src="/ad/s0.png" alt="Une autre serie"></a></div></body></html>''')
