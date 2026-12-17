// Local test oracle: decode as independent 16 MiB blocks (hypothesis for Apex RPaks).
#include <sys/stat.h>
#include <sys/types.h>
#define main ooz_main
#include "kraken.cpp"
#undef main
int main(int argc,char**argv){
  int sz=0; byte*in=load_file(argv[1],&sz); size_t n=atol(argv[3]);
  byte*out=(byte*)malloc(n+SAFE_SPACE+64);
  const size_t BLOCK=0x1000000;
  KrakenDecoder*dec=Kraken_Create();
  const byte*src=in; size_t srcLeft=sz; size_t done=0;
  while(done<n){
    size_t base=done; size_t blockLen=n-base<BLOCK?n-base:BLOCK; size_t rel=0;
    while(rel<blockLen){
      if(!Kraken_DecodeStep(dec,out+base,(int)rel,blockLen-rel,src,srcLeft)||dec->src_used==0){printf("fail at %zu\n",base+rel);return 1;}
      src+=dec->src_used; srcLeft-=dec->src_used; rel+=dec->dst_used;
    }
    done+=blockLen;
  }
  printf("result %zu, src left %zu\n",done,srcLeft);
  FILE*f=fopen(argv[2],"wb");fwrite(out,1,n,f);fclose(f);return srcLeft!=0;
}
