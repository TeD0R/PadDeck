# Decodes a Traktor .tsi independently of the generator: devices, ports and every mapping.
# Default: the settings file of the newest installed Traktor (saved when Preferences closes).
param([string]$Tsi)
if (-not $Tsi) {
    $root = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Native Instruments'
    $Tsi = Get-ChildItem -LiteralPath $root -Directory -Filter 'Traktor *' | Sort-Object LastWriteTime -Descending |
        ForEach-Object { Join-Path $_.FullName 'Traktor Settings.tsi' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Collections.Generic;
public static class Tsi {
  static int I(byte[] b, ref int p){ int v=(b[p]<<24)|(b[p+1]<<16)|(b[p+2]<<8)|b[p+3]; p+=4; return v; }
  static string Id(byte[] b, ref int p){ var s=Encoding.ASCII.GetString(b,p,4); p+=4; return s; }
  static string S(byte[] b, ref int p){ int n=I(b,ref p); var s=Encoding.BigEndianUnicode.GetString(b,p,n*2); p+=n*2; return s; }
  public static List<string> Dump(byte[] b){
    var o=new List<string>(); int p=0;
    Id(b,ref p); I(b,ref p);                       // DIOM
    Id(b,ref p); int n=I(b,ref p); p+=n;           // DIOI
    Id(b,ref p); I(b,ref p); int nd=I(b,ref p);    // DEVS
    for(int d=0; d<nd; d++){
      Id(b,ref p); int len=I(b,ref p); int end=p+len;
      o.Add("=== DEVICE " + S(b,ref p));
      Id(b,ref p); I(b,ref p);                     // DDAT
      var cmds=new List<string[]>(); var names=new Dictionary<int,string>();
      while(p<end){
        string id=Id(b,ref p); int l=I(b,ref p); int next=p+l; int q=p;
        if(id=="DDPT") o.Add("ports in='"+S(b,ref q)+"' out='"+S(b,ref q)+"'");
        else if(id=="DDIC") o.Add("comment="+S(b,ref q));
        else if(id=="DDIF") o.Add("target="+I(b,ref q));
        else if(id=="DDCB"){
          while(q<next){
            string c=Id(b,ref q); int cl=I(b,ref q); int cn=q+cl;
            if(c=="CMAS"){ int count=I(b,ref q);
              for(int k=0;k<count;k++){
                Id(b,ref q); int ml=I(b,ref q); int mn=q+ml;
                int bind=I(b,ref q), type=I(b,ref q), cmd=I(b,ref q);
                Id(b,ref q); I(b,ref q);           // CMAD
                I(b,ref q); int ctl=I(b,ref q), mode=I(b,ref q), deck=I(b,ref q);
                cmds.Add(new string[]{bind.ToString(), (type==0?"IN ":"OUT"), cmd.ToString(), "ctl="+ctl+" mode="+mode+" deck="+deck});
                q=mn;
              }
            } else if(c=="DCBM"){ int count=I(b,ref q);
              for(int k=0;k<count;k++){
                Id(b,ref q); int ml=I(b,ref q); int mn=q+ml;
                int bind=I(b,ref q); names[bind]=S(b,ref q); q=mn;
              }
            }
            q=cn;
          }
        }
        p=next;
      }
      foreach(var c in cmds){ string nm; names.TryGetValue(int.Parse(c[0]), out nm); o.Add(c[1]+" cmd="+c[2]+" "+c[3]+" <- "+nm); }
      p=end;
    }
    return o;
  }
}
'@
"file: $Tsi"
[xml]$x = Get-Content -LiteralPath $Tsi -Raw -Encoding UTF8
foreach ($name in 'DeviceIO.Config.Controller', 'DeviceIO.Config.Keyboard') {
    $node = $x.SelectSingleNode("//Entry[@Name='$name']")
    if ($node -and $node.Value) { "######## $name"; [Tsi]::Dump([Convert]::FromBase64String($node.Value)) }
}
