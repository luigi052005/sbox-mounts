// Local test oracle only (not shipped): decompress a raw Oodle stream with ooz.
#include <sys/stat.h>
#include <sys/types.h>
#define main ooz_main
#include "kraken.cpp"
#undef main
#include <cstdio>
int main(int argc,char**argv){ // oracle in out decompressed_size [skip]
  int sz=0; byte*in=load_file(argv[1],&sz); long skip=argc>4?atol(argv[4]):0;
  size_t n=atol(argv[3]); byte*out=(byte*)malloc(n+SAFE_SPACE);
  int r=Kraken_Decompress(in+skip,sz-skip,out,n); printf("result %d\n",r);
  if(r>0){FILE*f=fopen(argv[2],"wb");fwrite(out,1,r,f);fclose(f);} return r<0; }
