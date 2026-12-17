import glob,os,random,struct,subprocess,sys,hashlib
P=r'E:/Games/SteamLibary/steamapps/common/Apex Legends/paks/Win64'
T=os.environ['TEMP'] if 'TEMP' in os.environ else 'C:/Users/Luigi/AppData/Local/Temp'
files=[f for f in glob.glob(P+'/*.rpak') if open(f,'rb').read(8)[7]&2]
random.seed(int(sys.argv[2]) if len(sys.argv)>2 else 1)
sized=sorted(files,key=os.path.getsize)
pick=random.sample([f for f in sized if os.path.getsize(f)<40_000_000],int(sys.argv[1]))
bad=0
for f in pick:
    d=open(f,'rb').read(); cs,=struct.unpack_from('<Q',d,0x18); ds,=struct.unpack_from('<Q',d,0x30)
    open(T+'/c.oodle','wb').write(d[0x80:cs])
    r=subprocess.run([r'D:/AI/apex-mount/tools/oracle2.exe',T+'/c.oodle',T+'/c.bin',str(ds-0x80)],capture_output=True,text=True)
    if 'result -1' in r.stdout: print('oracle failed',os.path.basename(f)); continue
    r2=subprocess.run([r'D:/AI/apex-mount/tests/OodleTest/bin/Release/net9.0/OodleTest.exe','--cmp',f,T+'/c.bin'],capture_output=True,text=True)
    ok='MATCH' in r2.stdout
    if not ok: bad+=1; print('FAIL',os.path.basename(f),r2.stdout.strip().replace('\n',' | '),r2.stderr[:200])
print('tested',len(pick),'failures',bad)
