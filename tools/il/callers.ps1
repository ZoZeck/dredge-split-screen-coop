param([string[]]$needles)
Add-Type -Path "C:\Program Files (x86)\Steam\steamapps\common\DREDGE\Mono.Cecil.dll"
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("C:\Program Files (x86)\Steam\steamapps\common\DREDGE\DREDGE_Data\Managed\Assembly-CSharp.dll")
function All($ts) { foreach ($x in $ts) { $x; if ($x.HasNestedTypes) { All $x.NestedTypes } } }
foreach ($t in (All $asm.MainModule.Types)) { foreach ($m in $t.Methods) { if (-not $m.HasBody) { continue }
  foreach ($i in $m.Body.Instructions) { if ($i.Operand -ne $null) { $s = "$($i.Operand)"; foreach ($n in $needles) { if ($s.Contains($n)) { "$($m.FullName) @$($i.Offset) -> $s" } } } } } }
