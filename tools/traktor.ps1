# Plays the bridge's part against the running Traktor, then saves a picture of its window.
# THIS DRIVES YOUR RUNNING TRAKTOR: it can make sound and move tracks.
#   traktor.ps1 -Shot a.png                                  picture only
#   traktor.ps1 -Notes 1,1 -Shot a.png                       tap browser notes (channel 13)
#   traktor.ps1 -Notes "+17 w60 -17" -Channel 10 -Shot a.png press, wait ms, release (10 = deck B)
# Note numbers: the order of the actions in PadDeck.cs (decks and global count separately).
param([string[]]$Notes, [string]$Shot, [int]$Channel = 13)
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;
using System.Collections.Generic;
public static class W {
  public delegate bool Cb(IntPtr h, IntPtr l);
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L,T,Rt,B; }
  [DllImport("user32.dll")] public static extern bool EnumWindows(Cb cb, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public static List<IntPtr> Of(uint pid) {
    var l = new List<IntPtr>();
    EnumWindows(delegate(IntPtr h, IntPtr p) { uint q; GetWindowThreadProcessId(h, out q); if (q == pid && IsWindowVisible(h)) l.Add(h); return true; }, IntPtr.Zero);
    return l;
  }
}
public static class M {
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct C { public ushort mid, pid; public uint ver; [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string name; public ushort tech, voices, notes, mask; public uint support; }
  [DllImport("winmm.dll")] static extern uint midiOutGetNumDevs();
  [DllImport("winmm.dll", CharSet=CharSet.Unicode)] static extern uint midiOutGetDevCapsW(UIntPtr id, out C c, int size);
  [DllImport("winmm.dll")] static extern uint midiOutOpen(out IntPtr h, uint id, IntPtr a, IntPtr b, uint f);
  [DllImport("winmm.dll")] static extern uint midiOutShortMsg(IntPtr h, uint m);
  [DllImport("winmm.dll")] static extern uint midiOutClose(IntPtr h);
  // Tokens: "+n" note on, "-n" note off, "wN" wait N ms, "n" tap.
  public static string Play(string[] tokens, int ch) {
    for (uint i = 0; i < midiOutGetNumDevs(); i++) {
      C c; midiOutGetDevCapsW((UIntPtr)i, out c, Marshal.SizeOf(typeof(C)));
      if (c.name != "PadDeck") continue;
      IntPtr h; if (midiOutOpen(out h, i, IntPtr.Zero, IntPtr.Zero, 0) != 0) return "could not open port";
      foreach (string t in tokens) {
        char k = t[0];
        int n = int.Parse(char.IsDigit(k) ? t : t.Substring(1));
        uint on = (uint)(0x90 | (ch - 1) | (n << 8) | (127 << 16)), off = (uint)(0x80 | (ch - 1) | (n << 8));
        if (k == 'w') Thread.Sleep(n);
        else if (k == '+') midiOutShortMsg(h, on);
        else if (k == '-') midiOutShortMsg(h, off);
        else { midiOutShortMsg(h, on); Thread.Sleep(30); midiOutShortMsg(h, off); Thread.Sleep(150); }
      }
      midiOutClose(h); return "sent " + string.Join(" ", tokens) + " on channel " + ch;
    }
    return "PadDeck port not found (is loopMIDI running?)";
  }
}
'@
[void][W]::SetProcessDPIAware()
if ($Notes) { [M]::Play([string[]](($Notes -join ' ') -split '[ ,]+' | Where-Object { $_ }), $Channel) }
if (-not $Shot) { return }
Start-Sleep -Milliseconds 500
$tp = Get-Process | Where-Object ProcessName -eq 'Traktor Pro 4' | Select-Object -First 1
if (-not $tp) { 'Traktor is not running'; return }
foreach ($h in [W]::Of([uint32]$tp.Id)) {
    $r = New-Object W+R; [void][W]::GetWindowRect($h, [ref]$r)
    $w = $r.Rt - $r.L; $ht = $r.B - $r.T
    if ($w -lt 1000) { continue }
    $bmp = New-Object Drawing.Bitmap $w, $ht
    $g = [Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc(); [void][W]::PrintWindow($h, $dc, 2); $g.ReleaseHdc($dc); $g.Dispose()
    $small = New-Object Drawing.Bitmap $bmp, ([int]($w * 0.66)), ([int]($ht * 0.66))
    $full = if ([IO.Path]::IsPathRooted($Shot)) { $Shot } else { Join-Path (Get-Location) $Shot }
    $small.Save($full, [Drawing.Imaging.ImageFormat]::Png); $small.Dispose(); $bmp.Dispose()
    "captured $full"
}
