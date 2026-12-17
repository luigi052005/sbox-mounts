import sys, glob, numpy as np
from PIL import Image
exec(open('tools/texrender.py').read().split("tex=dds_bc1")[0])
pre=sys.argv[1]; W=400
parts=[]
k=0
while True:
    try: open(f'{pre}_{k}.mesh')
    except: break
    V=[];T=[]
    for l in open(f'{pre}_{k}.mesh'):
        p=l.split()
        (V if p[0]=='v' else T).append(list(map(float,p[1:])) if p[0]=='v' else list(map(int,p[1:])))
    try: tex=dds_bc1(f'{pre}_{k}.dds',512,512)
    except: tex=np.full((512,512,3),128,np.uint8)
    parts.append((np.array(V),np.array(T),tex)); k+=1
allv=np.concatenate([p[0][:,:3] for p in parts]); ctr=(allv.min(0)+allv.max(0))/2; ext=(allv.max(0)-allv.min(0)).max()
out=Image.new('RGB',(3*W,W))
for vi,(ax,ay,az) in enumerate([(0,2,1),(1,2,0),(0,1,2)]):
    zb=np.full((W,W),-1e9); im=np.zeros((W,W,3),np.uint8)
    for V,T,tex in parts:
        P=(V[:,:3]-ctr)/ext*0.9*W+W/2
        for t in T:
            a,b,c=[P[i] for i in t]; ua,ub,uc=[V[i,3:5] for i in t]
            xs=[a[ax],b[ax],c[ax]]; ys=[W-p[ay] for p in (a,b,c)]
            x0,x1=int(max(0,min(xs))),int(min(W-1,max(xs))); y0,y1=int(max(0,min(ys))),int(min(W-1,max(ys)))
            den=(ys[1]-ys[2])*(xs[0]-xs[2])+(xs[2]-xs[1])*(ys[0]-ys[2])
            if abs(den)<1e-9 or x1<x0 or y1<y0: continue
            gx,gy=np.meshgrid(np.arange(x0,x1+1),np.arange(y0,y1+1))
            l1=((ys[1]-ys[2])*(gx-xs[2])+(xs[2]-xs[1])*(gy-ys[2]))/den; l2=((ys[2]-ys[0])*(gx-xs[2])+(xs[0]-xs[2])*(gy-ys[2]))/den; l3=1-l1-l2
            m=(l1>=0)&(l2>=0)&(l3>=0)
            if not m.any(): continue
            z=l1*a[az]+l2*b[az]+l3*c[az]; u=l1*ua[0]+l2*ub[0]+l3*uc[0]; v=l1*ua[1]+l2*ub[1]+l3*uc[1]
            tx=np.clip((u*512).astype(int),0,511); ty=np.clip((v*512).astype(int),0,511)
            sub=zb[y0:y1+1,x0:x1+1]; upd=m&(z>sub); sub[upd]=z[upd]; im[y0:y1+1,x0:x1+1][upd]=tex[ty,tx][upd]
    out.paste(Image.fromarray(im),(vi*W,0))
out.save(pre+'_all.png')
