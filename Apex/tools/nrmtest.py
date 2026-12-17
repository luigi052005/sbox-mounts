import itertools, math, sys
rows=[]
for l in open(sys.argv[1]):
    a,b,c,e=l.split(); rows.append((int(a),float(b),float(c),float(e)))
rows=rows[:3000]
def sgn(v,b): return v-(1<<b) if v>=1<<(b-1) else v
def score(dec):
    s=0;n=0
    for u,x,y,z in rows:
        v=dec(u); l=math.sqrt(sum(t*t for t in v)) or 1
        s+=(v[0]*x+v[1]*y+v[2]*z)/l; n+=1
    return s/n
cands={}
for perm in itertools.permutations(range(3)):
  for mode in ('u','s'):
    for sh in (0,2):
      def dec(u,perm=perm,mode=mode,sh=sh):
        c=[(u>>(sh+10*i))&1023 for i in range(3)]
        v=[(t/511.5-1) if mode=='u' else sgn(t,10)/511 for t in c]
        return [v[perm[0]],v[perm[1]],v[perm[2]]]
      cands[f'10x3 {perm} {mode} sh{sh}']=dec
  for sh in (0,8):
    def dec(u,perm=perm,sh=sh):
      c=[((u>>(sh+8*i))&255)/127.5-1 for i in range(3)]
      return [c[perm[0]],c[perm[1]],c[perm[2]]]
    cands[f'8x3 {perm} sh{sh}']=dec
for r in sorted(((score(f),n) for n,f in cands.items()),reverse=True)[:6]: print(r)
