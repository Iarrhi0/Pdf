# Site de test : épisodes en boutons (VF / VOSTFR), lecteur en iframe, pub HLS courte, morceaux cachés derrière une fausse image PNG
import os, sys
root = sys.argv[1]; os.makedirs(root, exist_ok=True)
def seg(n):
    pkt = bytearray(os.urandom(188)); pkt[0] = 0x47
    data = bytearray()
    for _ in range(n): p = bytearray(os.urandom(188)); p[0] = 0x47; data += p
    return bytes(b'\x89PNG\r\n\x1a\n' + os.urandom(120)) + bytes(data)   # fausse image devant le flux
def playlist(folder, count, dur, packets):
    os.makedirs(os.path.join(root, folder), exist_ok=True)
    lines = ['#EXTM3U', '#EXT-X-TARGETDURATION:4', '#EXT-X-MEDIA-SEQUENCE:0']
    for i in range(count):
        open(os.path.join(root, folder, f's{i}.png'), 'wb').write(seg(packets)); lines += [f'#EXTINF:{dur},', f's{i}.png']
    lines.append('#EXT-X-ENDLIST'); open(os.path.join(root, folder, 'index.m3u8'), 'w').write('\n'.join(lines))
playlist('ad', 1, 2.0, 1)                       # pub : 2 s, minuscule
for ep in range(1, 5): 
    playlist(f'ep{ep}', 15, 4.0, 400)           # vrais épisodes : 60 s
    open(os.path.join(root, f'ep{ep}', 'master.m3u8'), 'w').write('#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900000,RESOLUTION=640x360\nindex.m3u8\n')
open(os.path.join(root, 'player.html'), 'w', encoding='utf-8').write('''<!doctype html><html><body style="background:#000;color:#fff">lecteur
<script>var ep=new URLSearchParams(location.search).get('ep')||'1';fetch('/ad/index.m3u8');
document.addEventListener('click',function(){});setTimeout(function(){fetch('/ep'+ep+'/master.m3u8').then(r=>r.text()).then(t=>fetch('/ep'+ep+'/index.m3u8'));},800);</script></body></html>''')
btns = lambda: ''.join(f'<div class="row"><span class="ic">▶</span><div class="name">Episode {i}</div></div>' for i in range(1, 5))
open(os.path.join(root, 'index.html'), 'w', encoding='utf-8').write(f'''<!doctype html><html><head><meta charset="utf-8"><title>Les Testons - Saison 1 en Streaming VF et VOSTFR</title></head>
<body style="font-family:sans-serif;background:#111;color:#eee"><h1>Les Testons - Saison 1</h1><div id="pl" style="width:640px;height:360px;background:#000"></div>
<div style="display:flex;gap:20px"><div><div class="hd">VF</div><div class="list">{btns()}</div></div><div><div class="hd">VOSTFR</div><div class="list">{btns()}</div></div></div>
<script>fetch('/ad/index.m3u8');document.querySelectorAll('.row').forEach(function(r,idx){{r.style.cursor='pointer';r.addEventListener('click',function(){{var n=r.querySelector('.name').textContent.replace(/\\D/g,'');
document.getElementById('pl').innerHTML='<iframe src="/player.html?ep='+n+'" width=640 height=360></iframe>';}});}});</script></body></html>''')
print('ok')
