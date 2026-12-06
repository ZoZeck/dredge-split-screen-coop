param([string]$pat)
Add-Type -Path "C:\Program Files (x86)\Steam\steamapps\common\DREDGE\Mono.Cecil.dll"
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("C:\Program Files (x86)\Steam\steamapps\common\DREDGE\DREDGE_Data\Managed\Assembly-CSharp.dll")
function All($ts) { foreach ($x in $ts) { $x; if ($x.HasNestedTypes) { All $x.NestedTypes } } }
foreach ($t in (All $asm.MainModule.Types)) {
  if ($t.Name -match $pat) { "T $($t.FullName) : $($t.BaseType)" }
  foreach ($f in $t.Fields) { if ($f.Name -match $pat) { "F $($t.FullName).$($f.Name) : $($f.FieldType)" } }
}
