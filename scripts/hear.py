"""Transcribes synthesised lines with Whisper and reports character error rate: an objective intelligibility check."""
import sys,subprocess,glob,os,re,unicodedata,json
import os; root=os.path.dirname(os.path.dirname(os.path.abspath(__file__))); d=sys.argv[1]; lines={}
for l in open(root+r'\tests\data\voice-lines.txt',encoding='utf-8'):
    p=l.strip().split('|')
    if len(p)==4: lines[p[3]]=(p[0],p[2])
def norm(s): return ''.join(c for c in unicodedata.normalize('NFC',s.lower()) if unicodedata.category(c)[0] in 'LMN')
def dist(a,b):
    r=list(range(len(b)+1))
    for i,x in enumerate(a,1):
        q=[i]
        for j,y in enumerate(b,1): q.append(min(r[j]+1,q[-1]+1,r[j-1]+(x!=y)))
        r=q
    return r[-1]
exe=root+r'\models\bin\whisper\Release\whisper-cli.exe'
for f in sorted(glob.glob(d+r'\*.wav')):
    if f.endswith('.16k.wav'): continue
    n=os.path.basename(f)[:-4]; lang,text=lines.get(n.split('-')[0],('en','')); w=f[:-4]+'.16k.wav'
    subprocess.run(['ffmpeg','-y','-loglevel','error','-i',f,'-ar','16000','-ac','1',w],check=True)
    o=subprocess.run([exe,'-m',root+r'\models\asr\ggml-large-v3-turbo-q5_0.bin','-f',w,'-l','en' if lang=='en' else 'hi','-nt','-np'],capture_output=True).stdout.decode('utf-8','replace').strip(); os.remove(w)
    a,b=norm(text),norm(o); print(f"{n:10} {'cer %.0f%%'%(100*dist(a,b)/max(1,len(a))) if lang!='hinglish' else 'read   '}  {' '.join(o.split())}")
