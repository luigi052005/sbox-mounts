import sys
sys.path.insert(0,'tools'); import vgview
from PIL import Image
def load(path):
    M=[];cur=None;V=[]
    for l in open(path):
        t=l.split()
        if not t: continue
        if t[0]=='o': cur=[]; M.append(cur)
        elif t[0]=='v': V.append(tuple(map(float,t[1:])))
        elif t[0]=='f': cur.append(tuple(int(x.split('/')[0])-1 for x in t[1:]))
    return V,M
if __name__=='__main__':
    V,M=load(sys.argv[1]); rows=[M[i] for i in range(len(M))]+[sum(M,[])]
    sh=Image.new('RGB',(900,300*len(rows)))
    for i,T in enumerate(rows): sh.paste(vgview.render(V,T),(0,300*i))
    sh.save(sys.argv[2])
