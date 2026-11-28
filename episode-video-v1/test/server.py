import http.server, os, re, sys
class H(http.server.SimpleHTTPRequestHandler):
    def log_message(self,*a): pass
    def do_GET(self):
        path=self.translate_path(self.path)
        if not os.path.isfile(path): return super().do_GET()
        size=os.path.getsize(path); r=self.headers.get('Range')
        ctype='video/mp4' if path.endswith('.mp4') else 'application/vnd.apple.mpegurl' if path.endswith('.m3u8') else 'text/html; charset=utf-8' if path.endswith('.html') else 'image/png' if path.endswith('.png') else 'application/octet-stream'
        if r:
            m=re.match(r'bytes=(\d+)-(\d*)',r); s=int(m.group(1)); e=int(m.group(2)) if m.group(2) else size-1; e=min(e,size-1)
            self.send_response(206); self.send_header('Content-Range',f'bytes {s}-{e}/{size}'); self.send_header('Content-Length',str(e-s+1)); self.send_header('Content-Type',ctype); self.send_header('Accept-Ranges','bytes'); self.send_header('Access-Control-Allow-Origin','*'); self.end_headers()
            with open(path,'rb') as f:
                f.seek(s); left=e-s+1
                try:
                    while left>0:
                        b=f.read(min(65536,left)); self.wfile.write(b); left-=len(b)
                except Exception: pass
        else:
            self.send_response(200); self.send_header('Content-Length',str(size)); self.send_header('Content-Type',ctype); self.send_header('Access-Control-Allow-Origin','*'); self.end_headers()
            with open(path,'rb') as f:
                try: self.wfile.write(f.read())
                except Exception: pass
os.chdir(sys.argv[1]); port=int(sys.argv[2]) if len(sys.argv)>2 else 8765; http.server.ThreadingHTTPServer(('127.0.0.1',port),H).serve_forever()
