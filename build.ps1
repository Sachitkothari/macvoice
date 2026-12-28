# Builds MacVoice.exe with the C# compiler that ships inside Windows. Nothing to install.
param([string]$Out = (Join-Path $PSScriptRoot 'MacVoice.exe'))
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$obj = Join-Path $env:TEMP 'macvoice-build'
New-Item -ItemType Directory -Force $obj | Out-Null
$interop = Join-Path $obj 'Interop.UIA.dll'

if (-not (Test-Path $interop)) {
  # Generate typed wrappers for Windows' UI Automation; they get embedded in the exe.
  Add-Type -TypeDefinition @"
using System; using System.Reflection; using System.Reflection.Emit; using System.Runtime.InteropServices; using System.Runtime.InteropServices.ComTypes;
public class TlbGen : ITypeLibImporterNotifySink {
  [DllImport("oleaut32.dll", CharSet=CharSet.Unicode, PreserveSig=false)] static extern void LoadTypeLibEx(string f, int k, out ITypeLib t);
  public void ReportEvent(ImporterEventKind k, int c, string m) {}
  public Assembly ResolveRef(object o) { return null; }
  public static void Go(string dir) {
    ITypeLib t; LoadTypeLibEx(Environment.SystemDirectory + "\\UIAutomationCore.dll", 2, out t);
    Environment.CurrentDirectory = dir;
    AssemblyBuilder b = new TypeLibConverter().ConvertTypeLibToAssembly(t, "Interop.UIA.dll", TypeLibImporterFlags.None, new TlbGen(), null, null, "UIA", null);
    b.Save("Interop.UIA.dll");
  }
}
"@
  [TlbGen]::Go($obj)
}

$speech = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Speech" -Recurse -Filter System.Speech.dll | Select-Object -First 1).FullName
& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warn:3 "/out:$out" "/win32manifest:$root\src\app.manifest" `
  "/link:$interop" "/r:$speech" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.CSharp.dll "$root\src\*.cs"
if ($LASTEXITCODE) { throw 'Build failed' }
"Built $out ($([math]::Round((Get-Item $out).Length/1KB)) KB)"
