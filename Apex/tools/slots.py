import sys, glob, re, numpy as np
from PIL import Image, ImageDraw
def bc1(raw,w,h):
    r=np.frombuffer(raw,dtype=np.uint8).reshape(-1,8)
    c0=r[:,0].astype(np.uint32)|r[:,1].astype(np.uint32)<<8; c1=r[:,2].astype(np.uint32)|r[:,3].astype(np.uint32)<<8
    bits=r[:,4].astype(np.uint32)|r[:,5].astype(np.uint32)<<8|r[:,6].astype(np.uint32)<<16|r[:,7].astype(np.uint32)<<24
    def rgb(c): return np.stack([((c>>11)&31)*255//31,((c>>5)&63)*255//63,(c&31)*255//31],1).astype(np.int32)
    a,b=rgb(c0),rgb(c1); g=(c0>c1)[:,None]
    pal=np.stack([a,b,np.where(g,(2*a+b)//3,(a+b)//2),np.where(g,(a+2*b)//3,0)],1)
    img=np.zeros((h,w,3),np.uint8); n=np.arange(len(r)); bw=w//4
    for p in range(16):
        img[(n//bw)*4+p//4,(n%bw)*4+(p&3)]=pal[n,(bits>>(2*p))&3]
    return img
def bc4plane(raw,w,h):
    r=np.frombuffer(raw,dtype=np.uint8).reshape(-1,8); e0=r[:,0].astype(np.float32); e1=r[:,1].astype(np.float32)
    bits=np.zeros(len(r),np.uint64)
    for i in range(6): bits|=r[:,2+i].astype(np.uint64)<<np.uint64(8*i)
    pal=np.zeros((len(r),8),np.float32); pal[:,0]=e0; pal[:,1]=e1
    big=(e0>e1)
    for i in range(1,7):
        pal[:,i+1]=np.where(big,((7-i)*e0+i*e1)/7,np.where(i<=4,((5-i)*e0+i*e1)/5,0))
    pal[:,6]=np.where(big,pal[:,6],0); pal[:,7]=np.where(big,pal[:,7],255)
    img=np.zeros((h,w),np.float32); n=np.arange(len(r)); bw=w//4
    for p in range(16):
        idx=((bits>>np.uint64(3*p))&np.uint64(7)).astype(int); img[(n//bw)*4+p//4,(n%bw)*4+(p&3)]=pal[n,idx]
    return img.astype(np.uint8)
def bc5(raw,w,h):
    r=np.frombuffer(raw,dtype=np.uint8).reshape(-1,16)
    return bc4plane(r[:,:8].tobytes(),w,h),bc4plane(r[:,8:].tobytes(),w,h)
tiles=[]
for f in sorted(glob.glob(sys.argv[1]+'_s*.raw')):
    m=re.search(r'_s(\d+)_f(\d+)_(\d+)',f); s,fmt,w=int(m[1]),int(m[2]),int(m[3]); raw=open(f,'rb').read()
    if fmt in (0,1): im=bc1(raw,w,w)
    elif fmt in (6,7): im=np.stack([bc4plane(raw,w,w)]*3,2)
    elif fmt in (8,9):
        x,y=bc5(raw,w,w); im=np.stack([x,y,np.full_like(x,128)],2)
    else: continue
    t=Image.fromarray(im).resize((256,256)); ImageDraw.Draw(t).text((4,4),f'slot {s} fmt {fmt}',fill=(255,255,0)); tiles.append(t)
sheet=Image.new('RGB',(256*4,256*((len(tiles)+3)//4)))
for i,t in enumerate(tiles): sheet.paste(t,((i%4)*256,(i//4)*256))
sheet.save(sys.argv[1]+'_sheet.png')
