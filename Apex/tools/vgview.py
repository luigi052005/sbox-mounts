import struct,sys,math
from PIL import Image, ImageDraw
def dec(q):
    a=((q&0x1FFFFF)-1048576)/1024; b=(((q>>21)&0x1FFFFF)-1048576)/1024; c=((q>>42)-2097152)/1024
    return (c,a,b)
def load(f):
    d=open(f,'rb').read()
    h=struct.unpack_from('<16I',d,0); nv=h[6]; ntri=(h[9]&0xFFFF)//3
    vs=(0x40+ntri*6+15)&~15
    V=[dec(struct.unpack_from('<Q',d,vs+i*28)[0]) for i in range(nv)]
    I=struct.unpack_from('<%dH'%(ntri*3),d,0x40)
    T=[I[i:i+3] for i in range(0,ntri*3,3)]
    return V,T,0
def render(V,T,W=300):
    out=Image.new('RGB',(W*3,W),(25,25,25))
    U=sorted({i for t in T for i in t}); mn=[min(V[i][k] for i in U) for k in range(3)]; mx=[max(V[i][k] for i in U) for k in range(3)]
    c=[(mn[k]+mx[k])/2 for k in range(3)]; r=max(mx[k]-mn[k] for k in range(3))/2*1.05
    for vi,(ax,ay,az,sg) in enumerate([(0,2,1,1),(1,2,0,1),(0,1,2,-1)]):
        im=Image.new('RGB',(W,W),(25,25,25)); dr=ImageDraw.Draw(im)
        tris=[]
        for t in T:
            P=[V[i] for i in t]
            u=[P[1][k]-P[0][k] for k in range(3)]; w=[P[2][k]-P[0][k] for k in range(3)]
            n=[u[1]*w[2]-u[2]*w[1],u[2]*w[0]-u[0]*w[2],u[0]*w[1]-u[1]*w[0]]
            l=math.sqrt(sum(x*x for x in n)) or 1
            dep=sum(p[az] for p in P)/3*sg
            tris.append((dep,P,abs(n[az]*sg)/l))
        tris.sort(key=lambda x:x[0])
        for dep,P,sh in tris:
            g=int(60+170*sh)
            dr.polygon([((p[ax]-c[ax])/r*W/2+W/2,W/2-(p[ay]-c[ay])/r*W/2) for p in P],fill=(g,g,g))
        out.paste(im,(vi*W,0))
    return out
if __name__=='__main__':
    ims=[]
    for f in sys.argv[2:]:
        V,T,o=load(f); print(f,'posoff',o,'verts',len(V),'tris',len(T)); ims.append(render(V,T))
    sh=Image.new('RGB',(900,300*len(ims)))
    for i,im in enumerate(ims): sh.paste(im,(0,300*i))
    sh.save(sys.argv[1])
