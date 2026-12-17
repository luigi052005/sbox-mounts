import itertools, math, sys
rows=[]
for l in open(sys.argv[1]):
    a,b,c,e=l.split(); rows.append((int(a),float(b),float(c),float(e)))
rows=rows[:3000]
def rot(q,v):  # q=(x,y,z,w)
    x,y,z,w=q; vx,vy,vz=v
    tx=2*(y*vz-z*vy); ty=2*(z*vx-x*vz); tz=2*(x*vy-y*vx)
    return (vx+w*tx+(y*tz-z*ty), vy+w*ty+(z*tx-x*tz), vz+w*tz+(x*ty-y*tx))
def quat(u,order,bits):
    mask=(1<<bits)-1
    idx=u>>30 if bits==10 else (u>>(32-2))
    comps=[((u>>(bits*i))&mask)/mask*2-1 for i in range(3)]
    comps=[c*math.sqrt(0.5) for c in comps]
    w=math.sqrt(max(0,1-sum(c*c for c in comps)))
    q=[0,0,0,0]; k=0
    for i in range(4):
        if i==idx: q[i]=w
        else: q[i]=comps[k]; k+=1
    return q
best=[]
for axis in [(1,0,0),(0,1,0),(0,0,1)]:
  for perm in itertools.permutations(range(3)):
    for qperm in itertools.permutations(range(4)):
      s=0
      for u,x,y,z in rows[:600]:
        q0=quat(u,0,10); q=[q0[i] for i in qperm]
        v=rot(q,axis); v=[v[perm[0]],v[perm[1]],v[perm[2]]]
        s+=abs(v[0]*x+v[1]*y+v[2]*z)
      best.append((s/600,axis,perm,qperm))
best.sort(reverse=True)
for b in best[:5]: print(b)
