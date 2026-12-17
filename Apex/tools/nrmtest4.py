import itertools, sys, numpy as np
d=np.loadtxt(sys.argv[1]); u=d[:3000,0].astype(np.uint64); N=d[:3000,1:4]
res=[]
for la in range(7,13):
 for lb in range(7,13):
  for lc in range(0,13):
   if la+lb+lc>32: continue
   for oa in range(0,33-la-lb-lc):
    for gap in (0,):
     ob=oa+la; oc=ob+lb
     comps=[]
     for (o,l) in ((oa,la),(ob,lb),(oc,lc)):
        if l==0: comps.append(np.zeros(len(u))); continue
        m=(1<<l)-1; comps.append(((u>>np.uint64(o))&np.uint64(m)).astype(float)/m*2-1)
     for perm in itertools.permutations(range(3)):
        V=np.stack([comps[p] for p in perm],1)
        # allow z reconstruction not needed; score normalized
        nn=np.linalg.norm(V,axis=1); nn[nn==0]=1
        s=np.abs((V/nn[:,None]*N).sum(1)).mean()
        res.append((s,la,lb,lc,oa,perm))
res.sort(reverse=True)
for r in res[:8]: print(r)
