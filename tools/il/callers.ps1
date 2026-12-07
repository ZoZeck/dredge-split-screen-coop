param([string[]]$needles)
if (-not $env:DREDGE_DIR) { throw "DREDGE_DIR is not set: path to the DREDGE game folder" }
Add-Type -Path "$env:DREDGE_DIR\Mono.Cecil.dll"
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$env:DREDGE_DIR\DREDGE_Data\Managed\Assembly-CSharp.dll")
function All($ts) { foreach ($x in $ts) { $x; if ($x.HasNestedTypes) { All $x.NestedTypes } } }
foreach ($t in (All $asm.MainModule.Types)) { foreach ($m in $t.Methods) { if (-not $m.HasBody) { continue }
  foreach ($i in $m.Body.Instructions) { if ($i.Operand -ne $null) { $s = "$($i.Operand)"; foreach ($n in $needles) { if ($s.Contains($n)) { "$($m.FullName) @$($i.Offset) -> $s" } } } } } }
