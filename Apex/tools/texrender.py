import struct, sys, numpy as np
from PIL import Image
def dds_bc1(path,w,h):
    d=open(path,'rb').read(); off=148 if d[84:88]==b'DX10' else 128
    raw=np.frombuffer(d[off:off+w*h//2],dtype=np.uint8).reshape(-1,8)
    c0=raw[:,0].astype(np.uint32)|raw[:,1].astype(np.uint32)<<8; c1=raw[:,2].astype(np.uint32)|raw[:,3].astype(np.uint32)<<8
    bits=raw[:,4].astype(np.uint32)|raw[:,5].astype(np.uint32)<<8|raw[:,6].astype(np.uint32)<<16|raw[:,7].astype(np.uint32)<<24
    def rgb(c): return np.stack([((c>>11)&31)*255//31,((c>>5)&63)*255//63,(c&31)*255//31],1).astype(np.int32)
    a,b=rgb(c0),rgb(c1)
    pal=np.stack([a,b,np.where((c0>c1)[:,None],(2*a+b)//3,(a+b)//2),np.where((c0>c1)[:,None],(a+2*b)//3,0)],1)
    img=np.zeros((h,w,3),np.uint8)
    for p in range(16):
        idx=(bits>>(2*p))&3; col=pal[np.arange(len(idx)),idx]
        bx=np.arange(len(idx))%(w//4); by=np.arange(len(idx))//(w//4)
        img[by*4+p//4,bx*4+(p&3)]=col
    return img
tex=dds_bc1(sys.argv[1],int(sys.argv[3]),int(sys.argv[3])); Image.fromarray(tex).save(sys.argv[2]+'_tex.png')
V=[];T=[]
for l in open(sys.argv[1].replace('.dds','_uv.txt.mesh')):
    p=l.split()
    if p[0]=='v': V.append(list(map(float,p[1:])))
    else: T.append(list(map(int,p[1:])))
V=np.array(V);T=np.array(T); S=int(sys.argv[3])
out=Image.new('RGB',(3*400,400))
ctr=(V[:,:3].min(0)+V[:,:3].max(0))/2; ext=(V[:,:3].max(0)-V[:,:3].min(0)).max()
for vi,(ax,ay,az,sg) in enumerate([(0,2,1,1),(1,2,0,1),(0,1,2,1)]):
    W=400; zb=np.full((W,W),-1e9); im=np.zeros((W,W,3),np.uint8)
    P=(V[:,:3]-ctr)/ext*0.9*W+W/2
    for t in T:
        a,b,c=[P[i] for i in t]; ua,ub,uc=[V[i,3:5] for i in t]
        xs=[a[ax],b[ax],c[ax]]; ys=[W-a[ay] if False else W-p[ay] for p in (a,b,c)]
        x0,x1=int(max(0,min(xs))),int(min(W-1,max(xs))); y0,y1=int(max(0,min(ys))),int(min(W-1,max(ys)))
        den=(ys[1]-ys[2])*(xs[0]-xs[2])+(xs[2]-xs[1])*(ys[0]-ys[2])
        if abs(den)<1e-9: continue
        gx,gy=np.meshgrid(np.arange(x0,x1+1),np.arange(y0,y1+1))
        l1=((ys[1]-ys[2])*(gx-xs[2])+(xs[2]-xs[1])*(gy-ys[2]))/den; l2=((ys[2]-ys[0])*(gx-xs[2])+(xs[0]-xs[2])*(gy-ys[2]))/den; l3=1-l1-l2
        m=(l1>=0)&(l2>=0)&(l3>=0)
        if not m.any(): continue
        z=l1*a[az]+l2*b[az]+l3*c[az]
        u=(l1*ua[0]+l2*ub[0]+l3*uc[0]); v=(l1*ua[1]+l2*ub[1]+l3*uc[1])
        tx=np.clip((u*S).astype(int),0,S-1); ty=np.clip((v*S).astype(int),0,S-1)
        sub=zb[y0:y1+1,x0:x1+1]; upd=m&(z>sub)
        sub[upd]=z[upd]; im[y0:y1+1,x0:x1+1][upd]=tex[ty,tx][upd]
    out.paste(Image.fromarray(im),(vi*400,0))
out.save(sys.argv[2]+'_view.png')
