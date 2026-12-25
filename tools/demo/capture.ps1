$ErrorActionPreference = 'Stop'
$quick = $true
$out = Join-Path $PWD 'out'; New-Item -ItemType Directory -Force $out | Out-Null
$app = Join-Path $PWD 'app\HoverConvert.exe'
$ff = (Get-Command ffmpeg).Source
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, System.Windows.Forms, System.Drawing
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices; using System.Threading; using System.Diagnostics;
public static class W {
  [DllImport("user32.dll")] static extern void mouse_event(uint f, int x, int y, uint d, UIntPtr e);
  [DllImport("user32.dll")] static extern void keybd_event(byte k, byte s, uint f, UIntPtr e);
  [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int t, bool r);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool SystemParametersInfo(uint a, uint b, string c, uint d);
  [DllImport("user32.dll")] static extern bool SetSysColors(int n, int[] i, int[] c);
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct DEVMODE {
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string n; public short a,b,size,extra; public int fields,x,y,o,fo; public short c,d,e,f,g;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string form; public short lp; public int bpp,w,h,fl,fr,i1,i2,i3,i4,i5,i6,i7,i8; }
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool EnumDisplaySettings(string d, int m, ref DEVMODE v);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int ChangeDisplaySettings(ref DEVMODE v, int f);
  public static int Res(int w, int h) { var v = new DEVMODE(); v.size=(short)Marshal.SizeOf(typeof(DEVMODE)); EnumDisplaySettings(null,-1,ref v); v.w=w; v.h=h; v.fields=0x180000; return ChangeDisplaySettings(ref v, 0); }
  public static void Desk(int bgr) { SystemParametersInfo(20,0,"",3); SetSysColors(1,new[]{1},new[]{bgr}); }
  static double cx=100, cy=100;
  static void At(double x, double y) { cx=x; cy=y; int w=GetSystemMetrics(0), h=GetSystemMetrics(1);
    mouse_event(0x8001,(int)Math.Ceiling(x*65536/w),(int)Math.Ceiling(y*65536/h),0,UIntPtr.Zero); }
  public static void Move(double x, double y, int ms) { double sx=cx, sy=cy; var s=Stopwatch.StartNew();
    while (s.ElapsedMilliseconds<ms) { double t=s.ElapsedMilliseconds/(double)ms; t=t*t*(3-2*t); At(sx+(x-sx)*t, sy+(y-sy)*t); Thread.Sleep(8); } At(x,y); }
  public static void Ctrl(bool d) { keybd_event(0x11,0x1D,d?0u:2u,UIntPtr.Zero); }
  public static void Key(byte k) { keybd_event(k,0,0,UIntPtr.Zero); Thread.Sleep(40); keybd_event(k,0,2,UIntPtr.Zero); }
  [DllImport("user32.dll")] static extern short GetAsyncKeyState(int k);
  [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(long p);
  [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint f);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder b, int n);
  public static string Diag(int x, int y) { var r=""; for (int i=1;i<255;i++) if ((GetAsyncKeyState(i)&0x8000)!=0) r+=i.ToString("X2")+" ";
    var h=WindowFromPoint(((long)y<<32)|(uint)x); var b=new System.Text.StringBuilder(99); GetClassName(h,b,99); r+="| "+b; b.Clear(); GetClassName(GetAncestor(h,2),b,99); return r+" / "+b; }
  delegate IntPtr LL(int n, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, LL p, IntPtr m, uint t);
  [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern int GetMessage(byte[] m, IntPtr h, uint a, uint b);
  static LL km, mm; public static string Seen=""; public static int Moves;
  public static void Probe() { var t=new Thread(()=>{ km=(n,w,l)=>{ Seen+=w.ToInt32().ToString("X")+":"+Marshal.ReadInt32(l).ToString("X")+" "; return CallNextHookEx(IntPtr.Zero,n,w,l); }; mm=(n,w,l)=>{ Moves++; return CallNextHookEx(IntPtr.Zero,n,w,l); };
    Seen+=(SetWindowsHookEx(13,km,IntPtr.Zero,0)!=IntPtr.Zero)+" "+(SetWindowsHookEx(14,mm,IntPtr.Zero,0)!=IntPtr.Zero)+" "; var b=new byte[64]; while(GetMessage(b,IntPtr.Zero,0,0)>0){} }); t.IsBackground=true; t.Start(); }
  public static void Click() { mouse_event(2,0,0,0,UIntPtr.Zero); Thread.Sleep(60); mouse_event(4,0,0,0,UIntPtr.Zero); }
}
'@
[void][W]::SetProcessDPIAware()
"Resolution change: $([W]::Res(1280,800))"
Start-Sleep 2
$sw = [W]::GetSystemMetrics(0); $sh = [W]::GetSystemMetrics(1); "Screen: $sw x $sh"
[W]::Desk(0x6B4A2F)
$cfg = "$env:LOCALAPPDATA\HoverConvert"; New-Item -ItemType Directory -Force $cfg | Out-Null
'{"WelcomeShown":true}' | Set-Content "$cfg\settings.json"
$adv = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
Set-ItemProperty $adv HideFileExt 0; Set-ItemProperty $adv IconsOnly 0
$shell = New-Object -ComObject Shell.Application

function Theme($light) {
  $k = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
  if (!(Test-Path $k)) { New-Item $k -Force | Out-Null }
  Set-ItemProperty $k AppsUseLightTheme $light -Type DWord; Set-ItemProperty $k SystemUsesLightTheme $light -Type DWord
  Stop-Process -Name explorer -Force; Start-Sleep 5
  if (!(Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer; Start-Sleep 5 }
}
function OpenDemo {
  foreach ($w in @($shell.Windows())) { try { $w.Quit() } catch {} }
  Start-Process explorer 'C:\Demo'
  for ($i = 0; $i -lt 30; $i++) { Start-Sleep 1; $w = @($shell.Windows()) | Where-Object { $_.LocationURL -like '*Demo*' } | Select-Object -First 1; if ($w) { break } }
  $script:win = $w; $h = [IntPtr]$w.HWND
  [void][W]::ShowWindow($h, 9); [void][W]::MoveWindow($h, 40, 24, $sw - 80, $sh - 110, $true); [void][W]::SetForegroundWindow($h)
  $w.Document.CurrentViewMode = 1; $w.Document.IconSize = 128
  Start-Sleep 5
}
function Pos($name) {
  $root = [Windows.Automation.AutomationElement]::FromHandle([IntPtr]$win.HWND)
  $c = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)
  foreach ($e in $root.FindAll('Descendants', $c)) { if ($e.Current.ControlType.ProgrammaticName -match 'ListItem|DataItem') { $r = $e.Current.BoundingRectangle; return @(($r.X + $r.Width/2), ($r.Y + $r.Height/2)) } }
  throw "No item $name"
}
function Rec($name) {
  $i = New-Object Diagnostics.ProcessStartInfo $ff, "-y -loglevel error -f gdigrab -framerate 30 -draw_mouse 1 -i desktop -c:v libx264rgb -preset ultrafast -crf 0 `"$out\$name.mkv`""
  $i.UseShellExecute = $false; $i.RedirectStandardInput = $true
  $script:rec = [Diagnostics.Process]::Start($i); $script:t0 = Get-Date; Start-Sleep 2; $script:nm = $name
}
function Mark($m) { "$nm $([math]::Round(((Get-Date)-$t0).TotalSeconds,2)) $m" | Tee-Object "$out\marks.txt" -Append }
function Stop-Rec { $rec.StandardInput.Write('q'); [void]$rec.WaitForExit(15000) }
function Menu($p) { [W]::Move($p[0]-14, $p[1]+34, 900); Start-Sleep -m 400; Mark 'ctrl-down'; [W]::Ctrl($true); Start-Sleep -m 250; [W]::Move($p[0], $p[1]+6, 350); Start-Sleep -m 900
  if ($quick) { "probe: $([W]::Seen) moves $([W]::Moves)"; "timeout: $((Get-ItemProperty 'HKCU:\Control Panel\Desktop').LowLevelHooksTimeout)"
    & "$env:USERPROFILE\.dotnet\tools\dotnet-stack.exe" report -p $proc.Id | Out-File "$out\stack.txt" -Encoding utf8
    "keys/window: $([W]::Diag([int]$p[0], [int]$p[1]+6))"
    $e = [Windows.Automation.AutomationElement]::FromPoint((New-Object Windows.Point $p[0], ($p[1]+6))); $wk = [Windows.Automation.TreeWalker]::ControlViewWalker
    for ($i=0; $e -and $i -lt 12; $i++) { "  $($e.Current.ControlType.ProgrammaticName) '$($e.Current.Name)' $($e.Current.ClassName) $($e.Current.BoundingRectangle)"; $e = $wk.GetParent($e) } }
  [W]::Ctrl($false); Mark 'ctrl-up' }
function Aim($p, $i, $n, $ms) { $a = (-90 + $i*360/$n)*[math]::PI/180; [W]::Move($p[0]+100*[math]::Cos($a), $p[1]+100*[math]::Sin($a), $ms); Start-Sleep -m 700; Mark "aim $i/$n" }

function Run($theme) {
  OpenDemo; [W]::Move($sw*0.75, $sh*0.75, 200)
  $p = Pos 'Mountains.png'
  if ($quick) { [W]::Probe(); Start-Sleep 1 }
  Rec "single-$theme"; Menu $p; Aim $p 3 8 500; Aim $p 1 8 600; [W]::Click(); Mark 'click'
  Start-Sleep -m 500; [W]::Move($sw*0.6, $sh*0.72, 700); Start-Sleep 4; Mark 'end'; Stop-Rec; Start-Sleep 5
  if ($quick) { Start-Process $app; Start-Sleep 3; Rec 'second'; Start-Sleep 1; Stop-Rec; return }
  $p = Pos 'Report.pdf'
  Rec "pdf-$theme"; Menu $p; Aim $p 4 5 400; Aim $p 0 5 500; [W]::Click(); Mark 'click'
  Start-Sleep -m 500; [W]::Move($sw*0.6, $sh*0.72, 700); Start-Sleep 5; Mark 'end'; Stop-Rec; Start-Sleep 5
  foreach ($f in 'Desert.png','Forest.png','Lake.png','Mountains.png') {
    $flag = if ($f -eq 'Desert.png') { 5 } else { 1 }
    $win.Document.SelectItem($win.Document.Folder.ParseName($f), $flag) }
  Start-Sleep 1; $p = Pos 'Forest.png'
  Rec "batch-$theme"; Menu $p; Aim $p 2 8 500; [W]::Click(); Mark 'click'
  Start-Sleep -m 300; [W]::Move($sw*0.6, $sh*0.72, 700); Start-Sleep 5; Mark 'end'; Stop-Rec; Start-Sleep 5
  $p = Pos 'Packing list.docx'
  Rec "tool-$theme"; Menu $p; Aim $p 0 4 500; [W]::Click(); Mark 'click'
  Start-Sleep -m 300; [W]::Move($sw*0.6, $sh*0.72, 700); Start-Sleep 3; Mark 'end'; Stop-Rec
  Get-ChildItem C:\Demo | Select-Object Name, Length | Format-Table | Out-String
}
try {
  foreach ($t in $(if ($quick) {'light'} else {'light','dark'})) {
    Theme ([int]($t -eq 'light'))
    Get-ChildItem C:\Demo | Where-Object { $_.Name -notin 'Mountains.png','Forest.png','Desert.png','Lake.png','Report.pdf','Packing list.docx','Notes.md' } | Remove-Item -Recurse
    $proc = Start-Process $app -PassThru; Start-Sleep 8
    Run $t
    Stop-Process $proc -Force; Start-Sleep 2
  }
} finally {
  $b = New-Object Drawing.Bitmap $sw, $sh; [Drawing.Graphics]::FromImage($b).CopyFromScreen(0,0,0,0,$b.Size); $b.Save("$out\final.png")
  Copy-Item "$cfg\HoverConvert.log" $out -ErrorAction SilentlyContinue
}
