import itertools, math, sys
rows=[]
for l in open(sys.argv[1]):
    a,b,c,e=l.split(); rows.append((int(a),float(b),float(c),float(e)))
rows=rows[:800]
def octa(u,v):
    z=1-abs(u)-abs(v)
    x,y=u,v
    if z<0:
        x=(1-abs(v))*(1 if u>=0 else -1); y=(1-abs(u))*(1 if v>=0 else -1)
    l=math.sqrt(x*x+y*y+z*z) or 1
    return (x/l,y/l,z/l)
res=[]
for nb in (8,10,11,12,14,15,16):
  for off in range(0,33-2*nb):
    m=(1<<nb)-1
    for signed in (0,1):
      def get(u):
        a=(u>>off)&m; b=(u>>(off+nb))&m
        if signed:
            h=1<<(nb-1); a=(a-(1<<nb) if a>=h else a)/(h-1); b=(b-(1<<nb) if b>=h else b)/(h-1)
        else: a=a/m*2-1; b=b/m*2-1
        return a,b
      for perm in itertools.permutations(range(3)):
        s=0
        for u,x,y,z in rows:
            a,b=get(u); n=octa(a,b); v=(n[perm[0]],n[perm[1]],n[perm[2]])
            s+=abs(v[0]*x+v[1]*y+v[2]*z)
        res.append((s/len(rows),nb,off,signed,perm))
res.sort(reverse=True)
for r in res[:6]: print(r)
